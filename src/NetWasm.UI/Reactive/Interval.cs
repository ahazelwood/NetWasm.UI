using System;

namespace NetWasm.UI.Reactive;

/// <summary>A repeating timer owned by a component scope or effect run. Created by <c>Html.SetInterval</c>.</summary>
internal sealed class Interval : IDisposable
{
    private readonly Action tick;
    private readonly Action elapsed;
    private readonly int milliseconds;
    private readonly Scope? owner;
    private bool stopped;

    private Interval(Action tick, int milliseconds, Scope? owner)
    {
        this.tick = tick;
        this.milliseconds = milliseconds;
        this.owner = owner;
        elapsed = Elapsed;
    }

    internal static Interval Start(Action tick, int milliseconds)
    {
        if (tick is null)
        {
            throw new ArgumentNullException(nameof(tick));
        }

        if (milliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds), "The interval must be positive.");
        }

        var interval = new Interval(tick, milliseconds, Tracker.CurrentOwner);
        Lifecycle.OnCleanup(interval.Dispose);
        Timers.Schedule(milliseconds, interval.elapsed);
        return interval;
    }

    public void Dispose() => stopped = true;

    private bool IsStopped => stopped || owner is { IsDisposed: true };

    private void Elapsed()
    {
        if (IsStopped)
        {
            return;
        }

        Timers.Fire(tick, owner);
        if (!IsStopped)
        {
            Timers.Schedule(milliseconds, elapsed);
        }
    }
}
