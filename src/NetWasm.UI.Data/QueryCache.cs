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

    /// <summary>Creates a policy that neither serves values without a request nor keeps them; set the times with <c>init</c>.</summary>
    public QueryCache()
    {
        // Only apps that create a policy link the cache: entries reach QueryCacheState through this factory alone.
        QueryEntryCache.Create ??= QueryCacheState.New;
    }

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

// What a query entry knows of its cache. The implementation, QueryCacheState, is created only through Create, which
// QueryCache's constructor sets: an app that never creates a QueryCache doesn't link the timers, the clock or the policy.
internal abstract class QueryEntryCache
{
    // Null until a QueryCache exists; returns null in a server render, whose client lives for one request.
    internal static Func<bool, bool, QueryEntryCache?>? Create;

    // Set by invalidation and failed loads: the next reader that comes back loads again.
    internal bool Stale;

    // A reader joined (policy is null for one without a cache); true when the entry was kept and must load again.
    internal abstract bool Join(QueryCache? policy);

    // A load ended; a failed one leaves the entry stale.
    internal abstract void Settled(bool loaded);

    // The last reader left; true when the entry is kept.
    internal abstract bool Keep(QueryEntryBase entry);
}

// The cache bookkeeping of one entry, allocated only when a reader with a QueryCache joins (never in a server render).
internal sealed class QueryCacheState : QueryEntryCache
{
    // Milliseconds of a monotonic clock, and a one-shot timer. Tests swap in a fake clock.
    internal static Func<long> Now = static () => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
    internal static Action<int, Action> Schedule = static (milliseconds, callback) => _ = Wait(milliseconds, callback);

    // The shortest StaleTime and the longest CacheTime of the readers that joined while the entry lives.
    private long staleTime;
    private long cacheTime;
    private long updatedAt;
    private long expiresAt;
    private bool hasValue;
    private bool parked;
    private bool timerPending;
    private QueryEntryBase? entry;
    private Action? expire;

    private QueryCacheState(bool shared, bool ready)
    {
        // Readers already here read without a cache: they count as StaleTime 0.
        staleTime = shared ? 0 : long.MaxValue;
        if (ready)
        {
            Settled(true);
        }
    }

    internal static QueryEntryCache? New(bool shared, bool ready) => HydrationData.IsServerRendering ? null : new QueryCacheState(shared, ready);

    internal override bool Join(QueryCache? policy)
    {
        var stale = policy?.StaleMilliseconds ?? 0;
        var keep = policy?.CacheMilliseconds ?? 0;
        if (stale < staleTime)
        {
            staleTime = stale;
        }

        if (keep > cacheTime)
        {
            cacheTime = keep;
        }

        // Back to a kept entry: a fresh value is served as is; a stale one is shown while one shared load runs.
        if (!parked)
        {
            return false;
        }

        parked = false;
        return Stale || !hasValue || Now() - updatedAt >= staleTime;
    }

    internal override void Settled(bool loaded)
    {
        if (!loaded)
        {
            Stale = true;
            return;
        }

        hasValue = true;
        Stale = false;
        updatedAt = Now();
    }

    internal override bool Keep(QueryEntryBase entry)
    {
        if (cacheTime == 0)
        {
            return false;
        }

        // Nobody waits for a running load: it is cancelled and the previous value kept, stale.
        if (entry.StopLoad())
        {
            Stale = true;
        }

        if (!hasValue)
        {
            return false;
        }

        parked = true;
        expiresAt = Now() + cacheTime;
        if (!timerPending)
        {
            timerPending = true;
            this.entry = entry;
            Schedule(Delay(cacheTime), expire ??= Expire);
        }

        return true;
    }

    internal static void Reset()
    {
        Now = static () => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
        Schedule = static (milliseconds, callback) => _ = Wait(milliseconds, callback);
    }

    // One timer per entry: a reader that came back and left again moved expiresAt, so it waits for the rest.
    private void Expire()
    {
        timerPending = false;
        if (!parked)
        {
            return;
        }

        var left = expiresAt - Now();
        if (left > 0)
        {
            timerPending = true;
            Schedule(Delay(left), expire!);
            return;
        }

        parked = false;
        entry!.Drop();
    }

    private static int Delay(long milliseconds) => milliseconds > int.MaxValue ? int.MaxValue : (int)milliseconds;

    private static async Task Wait(int milliseconds, Action callback)
    {
        await Task.Delay(milliseconds < 1 ? 1 : milliseconds);
        callback();
    }
}