using System;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.ServerFunctions;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Maps server function endpoints.</summary>
public static class ServerFunctionsEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps an endpoint for every operation (GET for queries; POST, PUT, PATCH or DELETE for commands) of every contract registered with
    /// <see cref="ServerServiceCollectionExtensions.AddServerService{TService, TImplementation}"/>, and nothing else.
    /// </summary>
    /// <returns>The group of endpoints, to add conventions such as rate limiting or CORS.</returns>
    /// <exception cref="InvalidOperationException">No contract is registered, or the endpoints are already mapped.</exception>
    public static RouteGroupBuilder MapServerFunctions(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var registry = endpoints.ServiceProvider.GetService<ServerFunctionRegistry>()
            ?? throw new InvalidOperationException("No server contract is registered: call builder.Services.AddServerService<TService, TImplementation>(...) first.");
        lock (registry)
        {
            if (registry.Mapped)
            {
                throw new InvalidOperationException("MapServerFunctions() has already been called.");
            }

            registry.Mapped = true;
        }

        var group = endpoints.MapGroup("");
        foreach (var registration in registry.Registrations)
        {
            foreach (var endpoint in registration.Endpoints)
            {
                group.MapMethods(endpoint.Operation.Route, [ServerHttp.MethodName(endpoint.Operation.Method)], HttpExchange.Handler(endpoint))
                    .WithDisplayName("Server function " + endpoint.Operation.Id);
            }
        }

        return group;
    }
}
