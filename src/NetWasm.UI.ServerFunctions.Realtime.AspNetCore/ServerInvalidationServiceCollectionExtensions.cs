using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NetWasm.UI.Realtime;
using NetWasm.UI.ServerFunctions;
using NetWasm.UI.ServerFunctions.Realtime;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers server-pushed query invalidation on ASP.NET Core: <c>services.AddServerInvalidation()</c>.</summary>
public static class ServerInvalidationServiceCollectionExtensions
{
    /// <summary>
    /// Makes every server function command that succeeds push its <c>[Invalidates]</c> queries to the other browser apps
    /// in the caller's partition (<see cref="ServerInvalidated"/>, over the NwUi.Realtime connection), so their views
    /// load the changed data; <c>[BroadcastInvalidations]</c> narrows the audience per command. Also registers
    /// <see cref="IServerInvalidator"/>, to push from background jobs and webhooks. Call it after <c>AddRealtime</c>.
    /// <code>
    /// builder.Services.AddRealtime(o =&gt; o.PartitionBy(ctx =&gt; ctx.User.FindFirstValue("tenant")));
    /// builder.Services.AddServerInvalidation();
    /// </code>
    /// </summary>
    /// <remarks>
    /// Only the operation IDs are pushed, never arguments or data; every app refetches through its own call, with its own
    /// authorization. The calling app is skipped: it invalidates the queries itself when the command returns.
    /// </remarks>
    /// <exception cref="InvalidOperationException"><c>AddRealtime</c> was not called before.</exception>
    public static IServiceCollection AddServerInvalidation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(static d => d.ServiceType == typeof(IRealtimePublisher)))
        {
            throw new InvalidOperationException(
                "AddServerInvalidation() pushes invalidations over the realtime connection: call services.AddRealtime() before it, and app.MapRealtime().");
        }

        if (Broadcasts(services).Added)
        {
            return services;
        }

        Broadcasts(services).Added = true;
        services.TryAddSingleton<IServerInvalidator>(static sp => new ServerInvalidator(sp.GetRequiredService<IRealtimePublisher>()));
        return services.AddServerFunctionFilter(new InvalidationFilter(Broadcasts(services)));
    }

    /// <summary>Records the <c>[BroadcastInvalidations]</c> audience of a command. Called by generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IServiceCollection SetBroadcast(IServiceCollection services, string operation, InvalidationAudience audience)
    {
        ArgumentNullException.ThrowIfNull(services);
        Broadcasts(services).Audiences[operation] = audience;
        return services;
    }

    private static InvalidationBroadcasts Broadcasts(IServiceCollection services)
    {
        foreach (var d in services)
        {
            if (d.ServiceType == typeof(InvalidationBroadcasts) && d.ImplementationInstance is InvalidationBroadcasts found)
            {
                return found;
            }
        }

        var broadcasts = new InvalidationBroadcasts();
        services.AddSingleton(broadcasts);
        return broadcasts;
    }
}

// The commands whose invalidations don't go to the whole partition, written by the generated registrations.
internal sealed class InvalidationBroadcasts
{
    public Dictionary<string, InvalidationAudience> Audiences { get; } = new(StringComparer.Ordinal);

    public bool Added { get; set; }
}

internal sealed class InvalidationFilter(InvalidationBroadcasts broadcasts) : IServerFunctionFilter
{
    public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
    {
        await next(context).ConfigureAwait(false);
        var operation = context.Operation;
        var invalidates = operation.Invalidates;
        if (invalidates.Count == 0 || operation.IsQuery || operation.IsStream || context.Services is not { } services)
        {
            return;
        }

        var audience = broadcasts.Audiences.TryGetValue(operation.Id, out var a) ? a : InvalidationAudience.All;
        if (audience == InvalidationAudience.None)
        {
            return;
        }

        var to = Audience.All;
        if (audience == InvalidationAudience.User)
        {
            var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
            if (http is null || services.GetRequiredService<RealtimeHub>().UserIdOf(http) is not { } user)
            {
                return;
            }

            to = Audience.User(user);
        }

        var publisher = services.GetRequiredService<IRealtimePublisher>();
        try
        {
            foreach (var id in invalidates)
            {
                // Not the call's token: the data changed, so the other apps must hear it even when this caller left.
                await publisher.PublishAsync(new ServerInvalidated(id, null), to, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            // The command succeeded: a failed push must not fail it. Other apps catch up on their next load or reconnect.
            services.GetService<ILoggerFactory>()?.CreateLogger("NetWasm.UI.ServerFunctions.Realtime")
                .LogWarning(e, "The invalidations of {Operation} could not be pushed.", operation.Id);
        }
    }
}
