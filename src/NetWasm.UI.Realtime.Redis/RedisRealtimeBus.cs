using System;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Redis;
using StackExchange.Redis;

namespace NetWasm.UI.Realtime;

/// <summary>Options of <see cref="RedisRealtimeBus"/>.</summary>
public sealed class RedisRealtimeOptions
{
    private string channelPrefix = "nwui:";

    /// <summary>
    /// Starts the name of the Redis channel: <c>nwui:</c> by default. Apps that share a Redis server need different
    /// prefixes, also when they use different databases: Redis channels ignore the database number.
    /// </summary>
    public string ChannelPrefix
    {
        get => channelPrefix;
        set => channelPrefix = value ?? throw new ArgumentNullException(nameof(value));
    }
}

/// <summary>
/// An <see cref="IRealtimeBus"/> over Redis pub/sub: every node publishes to and subscribes to one channel. Register it
/// with <c>o.UseRedis()</c>.
/// </summary>
/// <remarks>
/// Redis does not keep messages for a node that has lost its connection. When the connection is back, the node closes its
/// browser connections, and the apps reconnect and refetch.
/// </remarks>
public sealed class RedisRealtimeBus : IRealtimeBus, IAsyncDisposable, IDisposable
{
    private readonly RedisConnection connection;
    private readonly RedisChannel channel;

    /// <summary>Creates a bus on <paramref name="connection"/>, which stays the caller's to dispose.</summary>
    /// <param name="connection">The Redis connection.</param>
    /// <param name="options">The options; the defaults when <c>null</c>.</param>
    public RedisRealtimeBus(IConnectionMultiplexer connection, RedisRealtimeOptions? options = null)
        : this(new RedisConnection(connection), options ?? new RedisRealtimeOptions())
    {
    }

    internal RedisRealtimeBus(RedisConnection connection, RedisRealtimeOptions options)
    {
        this.connection = connection;
        channel = RedisChannel.Literal(options.ChannelPrefix + "realtime");
    }

    /// <inheritdoc/>
    public async ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        var redis = await connection.GetAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await redis.GetSubscriber().PublishAsync(channel, message.ToBytes()).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<IAsyncDisposable> SubscribeAsync(Action<RealtimeMessage> handler, Action missed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(missed);
        var redis = await connection.GetAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!redis.IsConnected)
        {
            // At once, instead of after a timeout for each app that tries to connect.
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Not connected to Redis.");
        }

        var subscriber = redis.GetSubscriber();
        var queue = await subscriber.SubscribeAsync(channel).ConfigureAwait(false);

        // Watches the connection before checking it, so no interruption falls in between.
        var subscription = new Subscription(redis, subscriber, channel, queue, missed);
        if (!subscriber.IsConnected(channel))
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Lost the connection to Redis while subscribing.");
        }

        // The queue calls back with one message at a time, in the order Redis sent them.
        queue.OnMessage(m =>
        {
            if (RealtimeMessage.TryParse((byte[]?)m.Message, out var message))
            {
                handler(message);
            }
        });
        return subscription;
    }

    /// <summary>Closes the connection, if the bus opened it.</summary>
    public void Dispose() => connection.Dispose();

    /// <summary>Closes the connection, if the bus opened it.</summary>
    public ValueTask DisposeAsync() => connection.DisposeAsync();

    // StackExchange.Redis subscribes again by itself after an interruption, but what was published meanwhile is lost.
    private sealed class Subscription : IAsyncDisposable
    {
        private readonly IConnectionMultiplexer redis;
        private readonly ISubscriber subscriber;
        private readonly RedisChannel channel;
        private readonly ChannelMessageQueue queue;
        private readonly Action missed;
        private readonly CancellationTokenSource disposed = new();
        private int waiting;

        public Subscription(IConnectionMultiplexer redis, ISubscriber subscriber, RedisChannel channel, ChannelMessageQueue queue, Action missed)
        {
            this.redis = redis;
            this.subscriber = subscriber;
            this.channel = channel;
            this.queue = queue;
            this.missed = missed;
            redis.ConnectionFailed += OnConnectionFailed;
        }

        public async ValueTask DisposeAsync()
        {
            redis.ConnectionFailed -= OnConnectionFailed;
            await disposed.CancelAsync().ConfigureAwait(false);
            await queue.UnsubscribeAsync(CommandFlags.FireAndForget).ConfigureAwait(false);
        }

        // Any connection: which one carries the subscription depends on the protocol and, in a cluster, on the moment.
        // One refetch too many is better than stale data.
        private void OnConnectionFailed(object? sender, ConnectionFailedEventArgs e)
        {
            if (Interlocked.Exchange(ref waiting, 1) == 0)
            {
                _ = WaitUntilBackAsync();
            }
        }

        private async Task WaitUntilBackAsync()
        {
            try
            {
                do
                {
                    await Task.Delay(100, disposed.Token).ConfigureAwait(false);
                }
                while (!subscriber.IsConnected(channel));
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            Volatile.Write(ref waiting, 0);
            missed();
        }
    }
}
