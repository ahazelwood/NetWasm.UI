using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.RateLimiting;

namespace NetWasm.UI.AspNetCore;

/// <summary>
/// One app's limit on server renders (<see cref="NetWasmUIOptions"/>): a FIFO <see cref="ConcurrencyLimiter"/> whose
/// permit a request holds from before its root component is created until the last load of its render has finished.
/// Also reports the renders' metrics (meter <c>NetWasm.UI.AspNetCore</c>).
/// </summary>
internal sealed class RenderAdmission : IDisposable
{
    internal const string MeterName = "NetWasm.UI.AspNetCore";

    // The render outcomes counted by nwui.ssr.renders (tag "outcome").
    internal const string Full = "full";
    internal const string Partial = "partial";
    internal const string Rejected = "rejected";
    internal const string Aborted = "aborted";
    internal const string Failed = "failed";

    private readonly ConcurrencyLimiter limiter;
    private readonly Meter meter;
    private readonly bool ownsMeter;
    private readonly UpDownCounter<long> active;
    private readonly UpDownCounter<long> queued;
    private readonly Counter<long> renders;
    private readonly Counter<long> cleanupErrors;
    private readonly Histogram<double> queueDuration;

    public RenderAdmission(NetWasmUIOptions options, IMeterFactory? meters)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Validate() is { } error)
        {
            throw new InvalidOperationException(error);
        }

        QueueLimit = options.QueueLimit;
        QueueTimeout = options.QueueTimeout;

        // Every admitted render can reuse a cleared render state instead of allocating one.
        NetWasm.UI.Server.ServerRenderer.ReserveConcurrentRenders(options.PermitLimit);
        limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = options.PermitLimit,
            QueueLimit = options.QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });

        ownsMeter = meters is null;
        meter = meters?.Create(MeterName) ?? new Meter(MeterName);
        active = meter.CreateUpDownCounter<long>("nwui.ssr.active", "{render}", "Server renders that hold a permit: rendering, or finishing loads after their response.");
        queued = meter.CreateUpDownCounter<long>("nwui.ssr.queued", "{request}", "Requests waiting for a server render permit.");
        renders = meter.CreateCounter<long>("nwui.ssr.renders", "{request}", "Requests for a server-rendered page, by outcome: full, partial (resource timeout), rejected (shell: no permit in time), aborted, failed.");
        queueDuration = meter.CreateHistogram<double>("nwui.ssr.queue.duration", "s", "How long requests waited in the queue for a permit (those that waited).");
        cleanupErrors = meter.CreateCounter<long>("nwui.ssr.cleanup.errors", "{render}", "Server renders that failed after their result: their unmount (OnCleanup, disposed services) or a late callback threw. The response is not changed.");
    }

    /// <summary>The default for <c>ServerRenderOptions.QueueTimeout</c>.</summary>
    public TimeSpan QueueTimeout { get; }

    private int QueueLimit { get; }

    /// <summary>
    /// A permit for one render, waiting at most <paramref name="timeout"/> (in arrival order) when none is free; null
    /// when the queue is full or the wait expired (the request gets the client shell).
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="aborted"/> was canceled while waiting.</exception>
    public async ValueTask<RateLimitLease?> AcquireAsync(TimeSpan timeout, CancellationToken aborted)
    {
        if (!NetWasmUIOptions.IsQueueTimeout(timeout))
        {
            throw new InvalidOperationException($"ServerRenderOptions.QueueTimeout must not be negative (at most {int.MaxValue} ms) or Timeout.InfiniteTimeSpan (it is {timeout}).");
        }

        // The common case, a free permit (and nobody queued before this request), without a timer.
        var lease = limiter.AttemptAcquire();
        if (lease.IsAcquired)
        {
            active.Add(1);
            return lease;
        }

        lease.Dispose();
        if (QueueLimit == 0 || timeout == TimeSpan.Zero)
        {
            return null;
        }

        var start = Stopwatch.GetTimestamp();
        queued.Add(1);
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            wait.CancelAfter(timeout);
            lease = await limiter.AcquireAsync(1, wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!aborted.IsCancellationRequested)
        {
            // The wait expired.
            return null;
        }
        finally
        {
            queued.Add(-1);
            queueDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
        }

        if (!lease.IsAcquired)
        {
            // The queue was full.
            lease.Dispose();
            return null;
        }

        active.Add(1);
        return lease;
    }

    /// <summary>Gives back a permit from <see cref="AcquireAsync"/>.</summary>
    public void Release(RateLimitLease lease)
    {
        active.Add(-1);
        lease.Dispose();
    }

    /// <summary>Counts a request for a server-rendered page by its outcome.</summary>
    public void Count(string outcome) => renders.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>Counts a render that failed after its result (see <c>nwui.ssr.cleanup.errors</c>).</summary>
    public void CountCleanupError() => cleanupErrors.Add(1);

    public void Dispose()
    {
        limiter.Dispose();
        if (ownsMeter)
        {
            meter.Dispose();
        }
    }
}
