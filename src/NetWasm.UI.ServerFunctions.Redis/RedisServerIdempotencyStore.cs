using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Redis;
using StackExchange.Redis;

namespace NetWasm.UI.ServerFunctions;

/// <summary>Options of <see cref="RedisServerIdempotencyStore"/>.</summary>
public sealed class RedisServerIdempotencyOptions
{
    private string keyPrefix = "nwui:";
    private TimeSpan timeToLive = TimeSpan.FromMinutes(10);

    /// <summary>Starts every Redis key: <c>nwui:</c> by default. Give apps that share a Redis server different prefixes.</summary>
    public string KeyPrefix
    {
        get => keyPrefix;
        set => keyPrefix = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// How long a response is kept for repeats, and how long a running command holds its key: 10 minutes by default. Must
    /// be longer than the slowest command, or a retry can start it again while it runs.
    /// </summary>
    public TimeSpan TimeToLive
    {
        get => timeToLive;
        set => timeToLive = value >= TimeSpan.FromMilliseconds(1)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "The time to live must be at least a millisecond.");
    }
}

/// <summary>
/// An <see cref="IServerIdempotencyStore"/> in Redis, shared by all server instances. Register it with
/// <c>services.AddRedisIdempotencyStore()</c>.
/// </summary>
/// <remarks>
/// Each idempotency key is one Redis hash that expires by itself. The user and the client's key are hashed, so neither is
/// readable in Redis; the responses are stored as they are sent. When Redis does not answer, a command that needs
/// deduplication fails before it runs.
/// </remarks>
public sealed class RedisServerIdempotencyStore : IServerIdempotencyStore, IAsyncDisposable, IDisposable
{
    // Fields: t = the claim's token, f = fingerprint, s = status, c = content type, b = body. No s: still running.
    private const string BeginScript = """
        if redis.call('EXISTS', KEYS[1]) == 1 then
          return redis.call('HMGET', KEYS[1], 'f', 's', 'c', 'b')
        end
        redis.call('HSET', KEYS[1], 't', ARGV[1], 'f', ARGV[2])
        redis.call('PEXPIRE', KEYS[1], ARGV[3])
        return false
        """;

    private const string CompleteScript = """
        if redis.call('HGET', KEYS[1], 't') == ARGV[1] then
          redis.call('HSET', KEYS[1], 's', ARGV[2], 'c', ARGV[3], 'b', ARGV[4])
          redis.call('PEXPIRE', KEYS[1], ARGV[5])
        end
        return false
        """;

    private const string ReleaseScript = """
        if redis.call('HGET', KEYS[1], 't') == ARGV[1] then
          redis.call('DEL', KEYS[1])
        end
        return false
        """;

    private readonly RedisConnection connection;
    private readonly string prefix;
    private readonly long timeToLive;

    /// <summary>Creates a store on <paramref name="connection"/>, which stays the caller's to dispose.</summary>
    /// <param name="connection">The Redis connection.</param>
    /// <param name="options">The options; the defaults when <c>null</c>.</param>
    public RedisServerIdempotencyStore(IConnectionMultiplexer connection, RedisServerIdempotencyOptions? options = null)
        : this(new RedisConnection(connection), options ?? new RedisServerIdempotencyOptions())
    {
    }

    internal RedisServerIdempotencyStore(RedisConnection connection, RedisServerIdempotencyOptions options)
    {
        this.connection = connection;
        prefix = options.KeyPrefix + "idempotency:";
        timeToLive = (long)options.TimeToLive.TotalMilliseconds;
    }

    /// <inheritdoc/>
    public async ValueTask<ServerIdempotencyClaim> TryBeginAsync(ServerIdempotencyKey key, long fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var token = Guid.NewGuid().ToString("N");
        RedisKey[] keys = [RedisKeyOf(key)];
        var database = await DatabaseAsync().ConfigureAwait(false);
        RedisResult result;
        try
        {
            // Not canceled from here on: a claim made for a request that stopped waiting would block its retries.
            result = await database.ScriptEvaluateAsync(BeginScript, keys, [token, fingerprint, timeToLive]).ConfigureAwait(false);
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            // Redis may have made the claim before the answer was lost.
            _ = database.ScriptEvaluateAsync(ReleaseScript, keys, [token], CommandFlags.FireAndForget);
            throw;
        }

        if (result.IsNull)
        {
            return ServerIdempotencyClaim.Claimed(token);
        }

        var fields = (RedisValue[])result!;
        var response = fields[1].IsNull
            ? null
            : new ServerStoredResponse((int)fields[1], fields[2].IsNullOrEmpty ? null : (string?)fields[2], (byte[]?)fields[3] ?? []);
        return ServerIdempotencyClaim.Existing(new ServerIdempotencyEntry((long)fields[0], response));
    }

    /// <inheritdoc/>
    public async ValueTask CompleteAsync(ServerIdempotencyKey key, string token, ServerStoredResponse response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        var database = await DatabaseAsync().ConfigureAwait(false);
        await database.ScriptEvaluateAsync(
            CompleteScript,
            [RedisKeyOf(key)],
            [token, response.StatusCode, response.ContentType ?? string.Empty, response.Body, timeToLive]).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask ReleaseAsync(ServerIdempotencyKey key, string token, CancellationToken cancellationToken)
    {
        var database = await DatabaseAsync().ConfigureAwait(false);
        await database.ScriptEvaluateAsync(ReleaseScript, [RedisKeyOf(key)], [token]).ConfigureAwait(false);
    }

    /// <summary>Closes the connection, if the store opened it.</summary>
    public void Dispose() => connection.Dispose();

    /// <summary>Closes the connection, if the store opened it.</summary>
    public ValueTask DisposeAsync() => connection.DisposeAsync();

    private async ValueTask<IDatabase> DatabaseAsync() => (await connection.GetAsync().ConfigureAwait(false)).GetDatabase();

    // The parts are length-prefixed before hashing, so no two keys collide. The operation stays readable, for diagnostics.
    private RedisKey RedisKeyOf(ServerIdempotencyKey key)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        foreach (var part in new[] { key.User, key.Operation, key.Key })
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }

        return prefix + key.Operation + ":" + Convert.ToHexString(hash.GetHashAndReset());
    }
}
