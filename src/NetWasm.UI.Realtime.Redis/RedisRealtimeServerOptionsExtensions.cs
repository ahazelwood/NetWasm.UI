using System;
using NetWasm.UI.Redis;
using StackExchange.Redis;

namespace NetWasm.UI.Realtime;

/// <summary>Uses Redis as the backplane of realtime events.</summary>
public static class RedisRealtimeServerOptionsExtensions
{
    /// <summary>
    /// Carries events between server nodes over Redis pub/sub, with the <see cref="IConnectionMultiplexer"/> the app has
    /// registered.
    /// </summary>
    /// <param name="options">The realtime options.</param>
    /// <param name="configure">Sets the channel prefix.</param>
    public static RealtimeServerOptions UseRedis(this RealtimeServerOptions options, Action<RedisRealtimeOptions>? configure = null) =>
        Use(options, configure, static sp => RedisConnection.FromServices(sp, nameof(UseRedis)));

    /// <summary>Carries events between server nodes over Redis pub/sub, with a connection of its own.</summary>
    /// <param name="options">The realtime options.</param>
    /// <param name="configuration">
    /// A StackExchange.Redis configuration string, such as <c>localhost:6379</c>. The connection opens at the first use
    /// and keeps trying while Redis is down.
    /// </param>
    /// <param name="configure">Sets the channel prefix.</param>
    public static RealtimeServerOptions UseRedis(this RealtimeServerOptions options, string configuration, Action<RedisRealtimeOptions>? configure = null)
    {
        var parsed = RedisConnection.Parse(configuration);
        return Use(options, configure, _ => new RedisConnection(parsed));
    }

    private static RealtimeServerOptions Use(RealtimeServerOptions options, Action<RedisRealtimeOptions>? configure, Func<IServiceProvider, RedisConnection> connect)
    {
        ArgumentNullException.ThrowIfNull(options);
        var redis = new RedisRealtimeOptions();
        configure?.Invoke(redis);
        return options.UseBus(sp => new RedisRealtimeBus(connect(sp), redis));
    }
}
