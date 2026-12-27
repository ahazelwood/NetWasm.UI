using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Remembers the responses of idempotent commands by their idempotency key, so a command the browser sends again (a retry
/// after a lost response) runs once and the repeat gets the first response. The default is
/// <see cref="InMemoryServerIdempotencyStore"/>; implement this for a store shared by several server instances.
/// </summary>
/// <remarks>
/// Keys are scoped by user and operation (<see cref="ServerIdempotencyKey"/>), so one user cannot read another's response.
/// The pipeline calls <see cref="TryBeginAsync"/> once the caller is authorized, then exactly one of
/// <see cref="CompleteAsync"/> (a response below 500) and <see cref="ReleaseAsync"/> (a server error, an exception or an
/// aborted request: the next try runs the command again), with the token of its claim. A command can outlive its claim:
/// the claim expires, a repeat claims the key again, and the first command ends after that. A store must therefore
/// ignore a <see cref="CompleteAsync"/> or <see cref="ReleaseAsync"/> whose token is not the key's current one, comparing
/// and changing the key in one atomic step.
/// </remarks>
public interface IServerIdempotencyStore
{
    /// <summary>
    /// Claims <paramref name="key"/> for a request with <paramref name="fingerprint"/> (a hash of its arguments), or
    /// returns what the store holds for it: a running request (no <see cref="ServerIdempotencyEntry.Response"/>) or a
    /// finished one. Atomic: of several requests with a new key, one claims it.
    /// </summary>
    /// <param name="key">The scoped key.</param>
    /// <param name="fingerprint">A hash of the request's arguments.</param>
    /// <param name="cancellationToken">Canceled when the request is aborted.</param>
    /// <returns><see cref="ServerIdempotencyClaim.Claimed"/> when this request runs the command; <see cref="ServerIdempotencyClaim.Existing"/> otherwise.</returns>
    ValueTask<ServerIdempotencyClaim> TryBeginAsync(ServerIdempotencyKey key, long fingerprint, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the response of the request that claimed <paramref name="key"/>, to replay to its repeats. Does nothing
    /// when <paramref name="token"/> is not the key's current claim.
    /// </summary>
    /// <param name="key">The scoped key.</param>
    /// <param name="token">The <see cref="ServerIdempotencyClaim.Token"/> that <see cref="TryBeginAsync"/> gave this request.</param>
    /// <param name="response">The response.</param>
    /// <param name="cancellationToken">Not canceled by an aborted request.</param>
    ValueTask CompleteAsync(ServerIdempotencyKey key, string token, ServerStoredResponse response, CancellationToken cancellationToken);

    /// <summary>
    /// Forgets <paramref name="key"/>, whose request failed, so the next try runs the command. Does nothing when
    /// <paramref name="token"/> is not the key's current claim.
    /// </summary>
    /// <param name="key">The scoped key.</param>
    /// <param name="token">The <see cref="ServerIdempotencyClaim.Token"/> that <see cref="TryBeginAsync"/> gave this request.</param>
    /// <param name="cancellationToken">Not canceled by an aborted request.</param>
    ValueTask ReleaseAsync(ServerIdempotencyKey key, string token, CancellationToken cancellationToken);
}

/// <summary>
/// What <see cref="IServerIdempotencyStore.TryBeginAsync"/> found: this request claimed the key (<see cref="Token"/> is
/// set), or another one had (<see cref="Entry"/> is set).
/// </summary>
public readonly struct ServerIdempotencyClaim
{
    private ServerIdempotencyClaim(string? token, ServerIdempotencyEntry? entry)
    {
        Token = token;
        Entry = entry;
    }

    /// <summary>Identifies this claim among all claims of its key; <c>null</c> when another request holds the key.</summary>
    public string? Token { get; }

    /// <summary>What the store holds for the key; <c>null</c> when this request claimed it.</summary>
    public ServerIdempotencyEntry? Entry { get; }

    /// <summary>This request claimed the key and runs the command.</summary>
    /// <param name="token">A value no other claim of the key has, on any server instance.</param>
    public static ServerIdempotencyClaim Claimed(string token) => new(token ?? throw new ArgumentNullException(nameof(token)), null);

    /// <summary>Another request claimed the key: it runs, or has finished.</summary>
    /// <param name="entry">What the store holds.</param>
    public static ServerIdempotencyClaim Existing(ServerIdempotencyEntry entry) => new(null, entry ?? throw new ArgumentNullException(nameof(entry)));
}

/// <summary>An idempotency key scoped to the user and operation it was sent for.</summary>
public readonly struct ServerIdempotencyKey : IEquatable<ServerIdempotencyKey>
{
    /// <summary>Creates a scoped key.</summary>
    /// <param name="user">The user: the name identifier claim, else the name of an authenticated user, else empty.</param>
    /// <param name="operation">The operation ID.</param>
    /// <param name="key">The key the client sent in <see cref="ServerOperation.IdempotencyKeyHeader"/>.</param>
    public ServerIdempotencyKey(string user, string operation, string key)
    {
        User = user ?? throw new ArgumentNullException(nameof(user));
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
        Key = key ?? throw new ArgumentNullException(nameof(key));
    }

    /// <summary>The user: the name identifier claim, else the name of an authenticated user, else empty (anonymous).</summary>
    public string User { get; }

    /// <summary>The operation ID.</summary>
    public string Operation { get; }

    /// <summary>The key the client sent.</summary>
    public string Key { get; }

    /// <inheritdoc/>
    public bool Equals(ServerIdempotencyKey other) =>
        string.Equals(Key, other.Key, StringComparison.Ordinal)
        && string.Equals(Operation, other.Operation, StringComparison.Ordinal)
        && string.Equals(User, other.User, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ServerIdempotencyKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Key, Operation, User);

    /// <inheritdoc/>
    public override string ToString() => User + "|" + Operation + "|" + Key;
}

/// <summary>What an <see cref="IServerIdempotencyStore"/> holds for a key: a running request, or a finished one's response.</summary>
public sealed class ServerIdempotencyEntry
{
    /// <summary>Creates an entry.</summary>
    /// <param name="fingerprint">The hash of the arguments of the request that claimed the key.</param>
    /// <param name="response">The response, or <c>null</c> while that request runs.</param>
    public ServerIdempotencyEntry(long fingerprint, ServerStoredResponse? response)
    {
        Fingerprint = fingerprint;
        Response = response;
    }

    /// <summary>The hash of the arguments of the request that claimed the key; a repeat with others is refused (400).</summary>
    public long Fingerprint { get; }

    /// <summary>The response to replay, or <c>null</c> while the first request runs (a repeat then gets 409 <c>InProgress</c>).</summary>
    public ServerStoredResponse? Response { get; }
}

/// <summary>A response an <see cref="IServerIdempotencyStore"/> keeps to replay.</summary>
public sealed class ServerStoredResponse
{
    /// <summary>Creates a stored response.</summary>
    /// <param name="statusCode">The HTTP status.</param>
    /// <param name="contentType">The content type, or <c>null</c> for an empty response.</param>
    /// <param name="body">The body.</param>
    public ServerStoredResponse(int statusCode, string? contentType, ReadOnlyMemory<byte> body)
    {
        StatusCode = statusCode;
        ContentType = contentType;
        Body = body;
    }

    /// <summary>The HTTP status.</summary>
    public int StatusCode { get; }

    /// <summary>The content type, or <c>null</c> for an empty response.</summary>
    public string? ContentType { get; }

    /// <summary>The body.</summary>
    public ReadOnlyMemory<byte> Body { get; }
}

/// <summary>
/// The default <see cref="IServerIdempotencyStore"/>: keys and responses in this process's memory, kept for
/// <c>timeToLive</c> (10 minutes by default) after the response. Right for one server instance; several instances behind
/// a load balancer, or <c>wasmtime serve</c>, which runs requests in separate instances, need a shared store.
/// </summary>
/// <remarks>
/// Expired entries are removed when a key is claimed, at most once per tenth of the time to live. When it holds
/// <c>maxEntries</c> keys it stops tracking new ones until some expire: those commands still run, but a repeat runs again.
/// </remarks>
public sealed class InMemoryServerIdempotencyStore : IServerIdempotencyStore
{
    private readonly Dictionary<ServerIdempotencyKey, Slot> slots = new();
    private readonly long timeToLive;
    private readonly int maxEntries;
    private long nextSweep;
    private long claims;

    /// <summary>Creates an empty store.</summary>
    /// <param name="timeToLive">How long a response is kept for repeats: 10 minutes when <c>null</c>.</param>
    /// <param name="maxEntries">The most keys the store holds: 10,000.</param>
    public InMemoryServerIdempotencyStore(TimeSpan? timeToLive = null, int maxEntries = 10_000)
    {
        var ttl = timeToLive ?? TimeSpan.FromMinutes(10);
        if (ttl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeToLive), "The time to live must be positive.");
        }

        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "The store must hold at least one key.");
        }

        this.timeToLive = (long)ttl.TotalMilliseconds;
        this.maxEntries = maxEntries;
    }

    /// <summary>The number of keys held, including expired ones not removed yet.</summary>
    public int Count
    {
        get
        {
            lock (slots)
            {
                return slots.Count;
            }
        }
    }

    // Test seam: milliseconds on a monotonic clock.
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <inheritdoc/>
    public ValueTask<ServerIdempotencyClaim> TryBeginAsync(ServerIdempotencyKey key, long fingerprint, CancellationToken cancellationToken)
    {
        var now = Clock();
        lock (slots)
        {
            if (slots.TryGetValue(key, out var slot))
            {
                if (slot.Expires > now)
                {
                    return new(ServerIdempotencyClaim.Existing(new ServerIdempotencyEntry(slot.Fingerprint, slot.Response)));
                }

                slots.Remove(key);
            }

            if (now >= nextSweep || slots.Count >= maxEntries)
            {
                Sweep(now);
            }

            var token = (++claims).ToString(CultureInfo.InvariantCulture);
            if (slots.Count < maxEntries)
            {
                // A running request holds its key until it ends (Complete or Release), or for the time to live if it runs longer.
                slots[key] = new Slot { Token = token, Fingerprint = fingerprint, Expires = now + timeToLive };
            }

            return new(ServerIdempotencyClaim.Claimed(token));
        }
    }

    /// <inheritdoc/>
    public ValueTask CompleteAsync(ServerIdempotencyKey key, string token, ServerStoredResponse response, CancellationToken cancellationToken)
    {
        if (response is null)
        {
            throw new ArgumentNullException(nameof(response));
        }

        var now = Clock();
        lock (slots)
        {
            if (slots.TryGetValue(key, out var slot) && slot.Token == token)
            {
                slot.Response = response;
                slot.Expires = now + timeToLive;
            }
        }

        return default;
    }

    /// <inheritdoc/>
    public ValueTask ReleaseAsync(ServerIdempotencyKey key, string token, CancellationToken cancellationToken)
    {
        lock (slots)
        {
            if (slots.TryGetValue(key, out var slot) && slot.Token == token)
            {
                slots.Remove(key);
            }
        }

        return default;
    }

    private void Sweep(long now)
    {
        nextSweep = now + Math.Max(1, timeToLive / 10);
        List<ServerIdempotencyKey>? expired = null;
        foreach (var pair in slots)
        {
            if (pair.Value.Expires <= now)
            {
                (expired ??= []).Add(pair.Key);
            }
        }

        if (expired is not null)
        {
            foreach (var key in expired)
            {
                slots.Remove(key);
            }
        }
    }

    private sealed class Slot
    {
        public required string Token;
        public long Fingerprint;
        public ServerStoredResponse? Response;
        public long Expires;
    }
}
