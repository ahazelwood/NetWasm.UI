using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Runs a side effect immediately and again whenever a signal read during the previous run changes.
/// An exception from the first run propagates to the caller (so a failing build reaches the enclosing
/// <see cref="ErrorBoundary"/>); exceptions from later runs are reported to the owner scope's boundary.
/// </summary>
public class Effect : Computation
{
    // Wrapped by kept pages (see KeptStore), which so need no field of their own in every outlet.
    internal Action? action;
    private readonly Scope? owner;
    private List<Action>? cleanups;
    private bool scheduled;
    private bool started;

    // Whether a scope's content is this effect's to dispose (see Scope.DrivenBy).
    private bool drivesScope;

    // The per-effect cycle guard, packed in one int so it fits in the padding after the bools above and an effect (one
    // per bound attribute or text in a list row) allocates no more than before: the low 11 bits count runs in one
    // scheduler drain (the limit is 1,000), the rest hold the low bits of that drain's number. Two drains 2^21 apart
    // look alike, so a count can carry over from the earlier one; a carried-over count only makes the scheduler look
    // for a cycle sooner, and it restarts the count of an effect that is not on one (see ResetRuns).
    private int drainRuns;
    private const int RunBits = 11;
    private const int RunMask = (1 << RunBits) - 1;

    public Effect(Action action)
        : this()
    {
        this.action = action;
        Run();
    }

    /// <summary>For built-in bindings that override <see cref="Execute"/> instead of wrapping a closure. Call <see cref="Run"/> last in the constructor.</summary>
    private protected Effect()
        : this(register: true)
    {
    }

    /// <summary>As <see cref="Effect()"/>; without <paramref name="register"/> the effect sees the current owner (for
    /// context, errors and regions) but is not disposed by it: whoever created it disposes it.</summary>
    private protected Effect(bool register)
    {
        owner = Tracker.CurrentOwner;
        if (register)
        {
            owner?.Register(this);
        }
    }

    private protected virtual void Execute() => action!();

    internal Scope? Owner => owner;

    /// <summary>Queued, and not run since.</summary>
    internal bool IsScheduled => scheduled;

    /// <summary>As <see cref="IsScheduled"/>, but false once disposed: it never runs then, so nothing waits for it.</summary>
    internal bool IsWaiting => scheduled && !IsDisposed;

    /// <summary>Whether this effect has to wait for one that may dispose it (see <see cref="Scope.DrivenBy"/>).</summary>
    internal bool MustWait => !IsDisposed && owner is { IsStale: true };

    /// <summary>
    /// Called with the owner of every effect that runs again (not on its first run). Null until something needs it:
    /// slot fallback content sets it to learn which slots' content may have changed. A delegate, so apps without it
    /// don't compile that code.
    /// </summary>
#if NWUI_ISOLATED
    internal static Action<Scope?>? Reran
    {
        get => RenderState.Current.Reran;
        set => RenderState.Current.Reran = value;
    }
#else
    internal static Action<Scope?>? Reran;
#endif

    /// <summary>Counts a run in scheduler drain <paramref name="currentDrain"/> and returns the runs in that drain so far.</summary>
    internal int CountRun(int currentDrain)
    {
        var stamp = currentDrain << RunBits;
        if ((drainRuns & ~RunMask) != stamp)
        {
            drainRuns = stamp;
        }

        // Saturate below the mask: past the limit the count only needs to stay over it.
        if ((drainRuns & RunMask) < RunMask)
        {
            drainRuns++;
        }

        return drainRuns & RunMask;
    }

    /// <summary>Restarts the count of runs in the current drain (an effect that only follows a cycle keeps running).</summary>
    internal void ResetRuns() => drainRuns &= ~RunMask;

    internal void AddCleanup(Action cleanup) => (cleanups ??= new List<Action>()).Add(cleanup);

    // Runs every cleanup and returns the first error that escaped one (when its error handler, such as App.OnError,
    // rethrows). The caller throws it once it is done: thrown here, it would skip the other cleanups, which are no
    // longer in the list, and what the caller does after them.
    private ExceptionDispatchInfo? RunCleanups()
    {
        var list = cleanups;
        if (list is null)
        {
            return null;
        }

        ExceptionDispatchInfo? error = null;
        cleanups = null;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            // Untracked, and with no event handler's scope: the effect may be disposed from another component's
            // handler, and its cleanups must not look context or services up there. Errors go to the effect's own
            // boundary, as errors from its runs do (one being disposed with the effect passes them further out).
            try
            {
                Lifecycle.Invoke(list[i], null, owner);
            }
            catch (Exception ex)
            {
                error ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        return error;
    }

    public override void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        var error = RunCleanups();
        base.Dispose();
        error?.Throw();
    }

    internal void Run()
    {
        Unschedule();
        if (IsDisposed)
        {
            return;
        }

        // Only reached through a derived value: re-run only if one of them actually changed.
        if (started && State == Check)
        {
            ResolveGuarded();
            if (State == Clean)
            {
                return;
            }
        }

        State = Clean;
        var cleanupError = RunCleanups();
        if (IsDisposed)
        {
            // One of them disposed this effect.
            cleanupError?.Throw();
            return;
        }

        ClearSources();
        var previous = Tracker.Current;
        var previousOwner = Tracker.CurrentOwner;
        Tracker.Current = this;
        // Effects re-run from the scheduler; anything they create must pick its owner explicitly.
        Tracker.CurrentOwner = null;
        var first = !started;
        started = true;
        if (!first)
        {
            Reran?.Invoke(owner);
        }

        try
        {
            if (first)
            {
                Execute();
            }
            else
            {
                RunGuarded();
            }
        }
        finally
        {
            Tracker.Current = previous;
            Tracker.CurrentOwner = previousOwner;
            // Only now: the cleanups undid the last run, so without this one the effect would do nothing until its next
            // change. In the finally, so it also wins over an error of this run, which came later.
            cleanupError?.Throw();
        }
    }

    /// <summary>
    /// Runs as the first time: whatever the effect waited for, and with an exception going to the caller, which decides
    /// what becomes of the effect. An error from a cleanup of the last run is returned instead: it says nothing about
    /// this run.
    /// </summary>
    private protected ExceptionDispatchInfo? RunAfresh()
    {
        var error = RunCleanups();
        started = false;
        Run();
        return error;
    }

    private void RunGuarded()
    {
        try
        {
            Execute();
        }
        catch (Exception ex)
        {
            ErrorHandling.Report(ex, owner);
        }
    }

    // A throwing derived value makes the effect re-run, so the exception surfaces (and is reported) when it reads it.
    private void ResolveGuarded()
    {
        try
        {
            ResolveCheck();
        }
        catch (Exception)
        {
            State = Dirty;
        }
    }

    internal override void MarkDirty()
    {
        if (IsDisposed)
        {
            return;
        }

        State = Dirty;
        Schedule();
    }

    internal override void MarkCheck()
    {
        if (IsDisposed)
        {
            return;
        }

        if (State == Clean)
        {
            State = Check;
        }

        Schedule();
    }

    /// <summary>Marks this effect as one that decides whether a scope's content stays (see <see cref="Scope.DrivenBy"/>).</summary>
    internal void Drive()
    {
        if (drivesScope)
        {
            return;
        }

        drivesScope = true;

        // Its first run may have written what it reads, and so queued it already.
        if (scheduled)
        {
            Scheduler.WaitingDrivers++;
        }
    }

    /// <summary>The effect runs now or never will: nothing waits for it. Its place in the queue, if any, stays.</summary>
    internal void Unschedule()
    {
        if (!scheduled)
        {
            return;
        }

        scheduled = false;
        if (drivesScope)
        {
            Scheduler.WaitingDrivers--;
        }
    }

    /// <summary>Counts as waiting to run, without being in the queue, until <see cref="Unschedule"/>.</summary>
    private protected void StartWaiting()
    {
        if (!scheduled)
        {
            scheduled = true;
            Scheduler.WaitingDrivers++;
        }
    }

    private void Schedule()
    {
        if (scheduled)
        {
            return;
        }

        scheduled = true;
        if (drivesScope)
        {
            Scheduler.WaitingDrivers++;
        }

        Scheduler.Enqueue(this);
    }
}
