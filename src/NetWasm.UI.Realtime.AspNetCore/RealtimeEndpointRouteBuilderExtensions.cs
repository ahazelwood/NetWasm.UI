using System;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.Realtime;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Maps the NwUi.Realtime endpoint.</summary>
public static class RealtimeEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the realtime endpoint at <see cref="RealtimeServerOptions.Path"/> (<c>/_nwui/live</c> by default), with the
    /// authorization <c>AddRealtime</c> chose: browser apps connect to it for events and, if allowed, publish to it.
    /// </summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <returns>The route group, to add conventions (CORS, rate limiting, metadata).</returns>
    /// <exception cref="InvalidOperationException"><c>AddRealtime</c> was not called, or chose neither <c>RequireAuthorization</c> nor <c>AllowAnonymous</c>.</exception>
    public static RouteGroupBuilder MapRealtime(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var hub = endpoints.ServiceProvider.GetService<RealtimeHub>()
            ?? throw new InvalidOperationException("MapRealtime() needs builder.Services.AddRealtime(...).");
        var options = hub.Options;
        var group = endpoints.MapGroup(options.Path);
        if (options.Anonymous)
        {
            group.AllowAnonymous();
        }
        else if (options.Policies is { } policies)
        {
            group.RequireAuthorization(policies);
        }
        else
        {
            throw new InvalidOperationException(
                "Choose who may connect to realtime events in AddRealtime: o.RequireAuthorization(...) or o.AllowAnonymous().");
        }

        (options.Transport ?? SseRealtimeServerTransport.Instance).Map(group, hub);
        hub.EnsureSubscribed();
        return group;
    }
}
