using System;
using NetWasm.UI.ServerFunctions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers server contract implementations.</summary>
public static class ServerServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TImplementation"/> (scoped) as the server side of <typeparamref name="TService"/>, a
    /// <see cref="IServerContract"/> interface, and its HTTP endpoints for
    /// <see cref="Microsoft.AspNetCore.Builder.ServerFunctionsEndpointRouteBuilderExtensions.MapServerFunctions"/>.
    /// </summary>
    /// <remarks>
    /// <para>Inject <typeparamref name="TService"/>, never <typeparamref name="TImplementation"/>: it resolves to a guard
    /// that checks the access <paramref name="configure"/> chooses and validates the arguments before every call, so a
    /// server-rendered component gets exactly what an HTTP client gets, with no loopback request. Exceptions other than a
    /// <see cref="ServerFunctionException"/> are logged and replaced by <see cref="ServerFunctionError.Failed"/>.</para>
    /// <para>The NwUi.ServerFunctions source generator rewrites each call at compile time; there is no reflection.</para>
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">
    /// Chooses who may call the contract: <see cref="ServerServiceOptions.AllowAnonymous"/>,
    /// <see cref="ServerServiceOptions.RequireAuthorization()"/> or <see cref="ServerServiceOptions.RequireAuthorization(string)"/>, and the format of
    /// transfer state: <see cref="ServerServiceOptions.UseMessagePack"/> or <see cref="ServerServiceOptions.UseJson(System.Text.Json.Serialization.JsonSerializerContext)"/>.
    /// </param>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static IServiceCollection AddServerService<TService, TImplementation>(this IServiceCollection services, Action<ServerServiceOptions> configure)
        where TService : class, IServerContract
        where TImplementation : class, TService => throw new InvalidOperationException(
            "AddServerService<TService, TImplementation>() is rewritten at compile time by the NwUi.ServerFunctions source generator, which did not run for this call. " +
            "Reference the NwUi.ServerFunctions.AspNetCore package and include NetWasm.UI.Generated in InterceptorsNamespaces.");

    /// <summary>
    /// Runs <paramref name="filter"/> around every call of every contract registered with
    /// <see cref="AddServerService{TService, TImplementation}"/>, outside the contracts' own filters
    /// (<see cref="ServerServiceOptions.AddFilter"/>). Filters run in the order they are added.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="filter">The filter. One instance serves every call, so it must be thread-safe; resolve scoped services from <see cref="ServerCallContext.Services"/>.</param>
    public static IServiceCollection AddServerFunctionFilter(this IServiceCollection services, IServerFunctionFilter filter)
    {
        ArgumentNullException.ThrowIfNull(services);
        ServerServices.Registry(services).AddFilter(filter);
        return services;
    }
}
