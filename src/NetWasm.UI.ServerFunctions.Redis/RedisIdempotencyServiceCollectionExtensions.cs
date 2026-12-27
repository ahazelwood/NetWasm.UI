using System;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetWasm.UI.Redis;
using NetWasm.UI.ServerFunctions;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers <see cref="RedisServerIdempotencyStore"/>.</summary>
public static class RedisIdempotencyServiceCollectionExtensions
{
    /// <summary>
    /// Keeps the idempotency keys of Server Functions in Redis, over the <see cref="IConnectionMultiplexer"/> the app has
    /// registered. Call it before or after <c>AddServerService</c>; it replaces any other store.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Sets the key prefix and how long keys are kept.</param>
    public static IServiceCollection AddRedisIdempotencyStore(this IServiceCollection services, Action<RedisServerIdempotencyOptions>? configure = null) =>
        Add(services, configure, static sp => RedisConnection.FromServices(sp, nameof(AddRedisIdempotencyStore)));

    /// <summary>
    /// Keeps the idempotency keys of Server Functions in Redis, over a connection of its own. Call it before or after
    /// <c>AddServerService</c>; it replaces any other store.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">
    /// A StackExchange.Redis configuration string, such as <c>localhost:6379</c>. The connection opens at the first use
    /// and keeps trying while Redis is down.
    /// </param>
    /// <param name="configure">Sets the key prefix and how long keys are kept.</param>
    public static IServiceCollection AddRedisIdempotencyStore(this IServiceCollection services, string configuration, Action<RedisServerIdempotencyOptions>? configure = null)
    {
        var parsed = RedisConnection.Parse(configuration);
        return Add(services, configure, _ => new RedisConnection(parsed));
    }

    private static IServiceCollection Add(IServiceCollection services, Action<RedisServerIdempotencyOptions>? configure, Func<IServiceProvider, RedisConnection> connect)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new RedisServerIdempotencyOptions();
        configure?.Invoke(options);
        services.RemoveAll<IServerIdempotencyStore>();
        services.AddSingleton<IServerIdempotencyStore>(sp => new RedisServerIdempotencyStore(connect(sp), options));
        return services;
    }
}
