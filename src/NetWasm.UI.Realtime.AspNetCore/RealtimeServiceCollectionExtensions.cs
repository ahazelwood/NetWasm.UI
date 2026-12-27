using System;
using System.ComponentModel;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetWasm.UI.Reactive;
using NetWasm.UI.Realtime;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the server side of NwUi.Realtime.</summary>
public static class RealtimeServiceCollectionExtensions
{
    /// <summary>
    /// Registers realtime events on the server: <see cref="IRealtimePublisher"/>, <see cref="IRealtimeGroups"/>,
    /// <see cref="IRealtimeContext"/> and the codecs of every <see cref="IRealtimeEvent"/> type the project sees. Map the
    /// endpoint with <see cref="Microsoft.AspNetCore.Builder.RealtimeEndpointRouteBuilderExtensions.MapRealtime"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="configure"/> must choose who may connect: <see cref="RealtimeServerOptions.RequireAuthorization"/>
    /// or <see cref="RealtimeServerOptions.AllowAnonymous"/>. It runs once, at registration. The NwUi source generator
    /// rewrites the call at compile time to pass the event types; there is no reflection.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures the endpoint, authorization, partitions, groups and client publishes.</param>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static IServiceCollection AddRealtime(this IServiceCollection services, Action<RealtimeServerOptions> configure) => throw new InvalidOperationException(
        "AddRealtime() is rewritten at compile time by the NwUi source generator, which did not run for this call. " +
        "Reference the NwUi.Realtime.AspNetCore package and include NetWasm.UI.Generated in InterceptorsNamespaces.");

    /// <summary>Registers the realtime services with the event <paramref name="types"/>. Called by generated code.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">The app's options.</param>
    /// <param name="types">The event types, with both codecs.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IServiceCollection Register(IServiceCollection services, Action<RealtimeServerOptions> configure, RealtimeEventType[] types)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(types);
        var options = new RealtimeServerOptions();
        configure(options);
        services.AddHttpContextAccessor();
        services.TryAddSingleton(options);
        options.AddBus?.Invoke(services);
        services.TryAddSingleton(sp => new RealtimeHub(options, types, options.Bus?.Invoke(sp) ?? new InMemoryRealtimeBus(), sp.GetService<IHttpContextAccessor>()));
        services.AddHostedService<RealtimeBusListener>();
        services.TryAddSingleton<IRealtimeGroups>(sp => sp.GetRequiredService<RealtimeHub>());
        services.TryAddSingleton<IRealtimeContext>(sp => sp.GetRequiredService<RealtimeHub>());
        services.TryAddSingleton<IRealtimePublisher>(sp => new RealtimePublisher(sp.GetRequiredService<RealtimeHub>(), sp.GetService<IHttpContextAccessor>()));

        // Server-rendered components inject the same channels as in the browser: per request, and never fed by the server.
        services.TryAddScoped(typeof(EventChannel<>));
        services.TryAddScoped(_ => RealtimeClient.Inert());
        return services;
    }
}
