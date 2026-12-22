using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace NetWasm.UI.Data;

/// <summary>
/// How long a query's value is served without a request (<see cref="StaleTime"/>) and how long it is kept once nobody
/// reads it (<see cref="CacheTime"/>). Set it on a request (<see cref="QueryRequest{T}.Cache"/>); Server Functions set it
/// from <c>[Query(..., StaleTime = 30, CacheTime = 300)]</c>. Without one (the default), an entry lives while it has
/// readers and every new entry loads.
/// <code>
/// static readonly QueryCache Minute = new() { StaleTime = TimeSpan.FromMinutes(1), CacheTime = TimeSpan.FromMinutes(5) };
/// var items = Query.Create(new QueryRequest&lt;Item[]&gt;(key, api.GetItemsAsync) { Source = api, Cache = Minute });
/// </code>
/// Create one per operation and keep it in a static field. Server renders ignore it: each render has its own client.
/// </summary>
public sealed class QueryCache
{
    private TimeSpan staleTime;
    private TimeSpan cacheTime;

    /// <summary>
    /// How long a loaded value counts as fresh. A reader that joins a fresh value gets it without a request; one that joins
    /// a stale value sees it at once while one shared load runs in the background (stale-while-revalidate).
    /// <see cref="TimeSpan.Zero"/> (the default) means a value is stale as soon as it is loaded.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan StaleTime
    {
        get => staleTime;
        init => staleTime = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), "StaleTime cannot be negative.");
    }

    /// <summary>
    /// How long an entry nobody reads is kept, from when its last reader leaves; a reader that comes back within it gets
    /// the kept value at once. <see cref="TimeSpan.Zero"/> (the default) drops an entry when its last reader leaves.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan CacheTime
    {
        get => cacheTime;
        init => cacheTime = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), "CacheTime cannot be negative.");
    }

    internal long StaleMilliseconds => staleTime.Ticks / TimeSpan.TicksPerMillisecond;

    internal long CacheMilliseconds => cacheTime.Ticks / TimeSpan.TicksPerMillisecond;
}

// The cache bookkeeping of one entry, allocated only when a reader with a QueryCache joins (never in a server render).
internal sealed class QueryCacheState
{
    // Milliseconds of a monotonic clock, and a one-shot timer. Tests swap in a fake clock.
    internal static Func<long> Now = static () => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
    internal static Action<int, Action> Schedule = static (milliseconds, callback) => _ = Wait(milliseconds, callback);

    // The shortest StaleTime and the longest CacheTime of the readers.
    internal long StaleTime;
    internal long CacheTime;
    internal long UpdatedAt;
    internal long ExpiresAt;
    internal bool HasValue;
    internal bool Stale;
    internal bool Parked;
    internal bool TimerPending;

    internal bool IsStale => Stale || !HasValue || Now() - UpdatedAt >= StaleTime;

    internal void Loaded()
    {
        HasValue = true;
        Stale = false;
        UpdatedAt = Now();
    }

    internal static void Reset()
    {
        Now = static () => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
        Schedule = static (milliseconds, callback) => _ = Wait(milliseconds, callback);
    }

    private static async Task Wait(int milliseconds, Action callback)
    {
        await Task.Delay(milliseconds < 1 ? 1 : milliseconds);
        callback();
    }
}
