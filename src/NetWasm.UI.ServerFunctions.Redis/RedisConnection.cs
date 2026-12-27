using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace NetWasm.UI.Redis;

// The app's connection (not disposed here), or one opened from a configuration string at first use (disposed here).
// Also compiled into NwUi.Realtime.Redis.
internal sealed class RedisConnection : IAsyncDisposable, IDisposable
{
    private readonly object gate = new();
    private readonly ConfigurationOptions? configuration;
    private Task<IConnectionMultiplexer>? connection;
    private bool disposed;

    public RedisConnection(IConnectionMultiplexer shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        connection = Task.FromResult(shared);
    }

    public RedisConnection(ConfigurationOptions configuration) => this.configuration = configuration;

    // Parses at registration, so a mistake in the string stops the app at startup.
    public static ConfigurationOptions Parse(string configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);
        var options = ConfigurationOptions.Parse(configuration);

        // Keeps trying in the background when Redis is down at the first use, instead of once per caller.
        options.AbortOnConnectFail = false;
        return options;
    }

    public static RedisConnection FromServices(IServiceProvider services, string method) =>
        new(services.GetService<IConnectionMultiplexer>() ?? throw new InvalidOperationException(
            $"{method}() without a configuration string uses the app's IConnectionMultiplexer, and none is registered. " +
            $"Register one, or pass a configuration string: {method}(\"localhost:6379\")."));

    public Task<IConnectionMultiplexer> GetAsync()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (connection is null or { IsFaulted: true })
            {
                connection = OpenAsync(configuration!);
            }

            return connection;
        }
    }

    public void Dispose() =>
        TakeOwned()?.ContinueWith(
            static t => t.Result.Dispose(),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    public async ValueTask DisposeAsync()
    {
        if (TakeOwned() is { } owned)
        {
            try
            {
                await (await owned.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
            }
            catch (RedisException)
            {
                // It never connected.
            }
        }
    }

    private static async Task<IConnectionMultiplexer> OpenAsync(ConfigurationOptions configuration) =>
        await ConnectionMultiplexer.ConnectAsync(configuration).ConfigureAwait(false);

    private Task<IConnectionMultiplexer>? TakeOwned()
    {
        lock (gate)
        {
            if (disposed)
            {
                return null;
            }

            disposed = true;
            return configuration is null ? null : connection;
        }
    }
}
