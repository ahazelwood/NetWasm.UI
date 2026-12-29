using System;
using System.Collections.Generic;

namespace NetWasm.UI.Reactive;

/// <summary>
/// A lazily evaluated derived value. A change upstream only marks it; it recomputes on the next read, or when
/// an observer that is about to re-run asks for it. Observers re-run only if the result differs from the previous one.
/// </summary>
public sealed class Computed<T> : Computation, IReadOnlySignal<T>
{
    private readonly Func<T> compute;
    private readonly Node observers;
    private readonly IEqualityComparer<T> comparer;
    private T value = default!;

    // The value is one that readers have seen: false before the first, and after a formula that threw.
    private bool initialized;

    // The formula threw, and the readers have not been told of a change since. State stays Dirty, so that the next read
    // tries again; without this, a change would look like one they already know.
    private bool failed;

    public Computed(Func<T> compute, IEqualityComparer<T>? comparer = null)
    {
        this.compute = compute;
        this.comparer = comparer ?? EqualityComparer<T>.Default;
        observers = new Node(this);
        State = Dirty;
        Tracker.CurrentOwner?.Register(this);
    }

    public T Value
    {
        get
        {
            if ((State | Tracker.PendingSettles) != 0)
            {
                CatchUpTracked();
            }

            // Tracked after updating, so the reader is not told about a change it is reading right now.
            observers.Track();
            return value;
        }
    }

    /// <summary>
    /// Reads the value without registering a dependency: brings it up to date if a source changed, as
    /// <see cref="Value"/> does, but the caller doesn't re-run when it changes.
    /// </summary>
    public T Peek()
    {
        if ((State | Tracker.PendingSettles) != 0)
        {
            CatchUp();
        }

        return value;
    }

    // A reader that gets an exception follows this too: it would otherwise never hear that the value is back. Here rather
    // than in the getter, which a try would keep from being inlined.
    private void CatchUpTracked()
    {
        try
        {
            CatchUp();
        }
        catch
        {
            observers.Track();
            throw;
        }
    }

    // The slow path of Value and Peek, kept out of them so the getter stays small enough to be inlined: one test of
    // State (Clean is 0) and of the pending selectors decides that a cached read needs nothing else.
    //
    // A selector whose source changed tells the readers of the old and new key only when it settles (see Selector).
    // Settle it first, so a value computed from Is() before the flush (say, in a handler) is not stale.
    private void CatchUp()
    {
        if (Tracker.PendingSettles != 0)
        {
            Scheduler.SettleFirst();
        }

        if (State != Clean)
        {
            Update();
        }
    }

    private void Update()
    {
        if (State == Check)
        {
            try
            {
                ResolveCheck();
            }
            catch (Exception)
            {
                // A value this one reads throws. The formula decides what that means, as it did the first time.
                State = Dirty;
            }

            if (State == Clean)
            {
                return;
            }
        }

        var previous = value;
        var first = !initialized;
        Recompute();
        initialized = true;
        if (first || !comparer.Equals(previous, value))
        {
            observers.NotifyChanged();
        }
    }

    private void Recompute()
    {
        ClearSources();
        var previous = Tracker.Current;
        Tracker.Current = this;
        try
        {
            value = compute();
        }
        catch
        {
            // Whoever saw the exception runs again when there is a value, also when it is the one from before.
            initialized = false;
            failed = true;
            throw;
        }
        finally
        {
            Tracker.Current = previous;
        }

        State = Clean;
    }

    internal override void MarkDirty()
    {
        if ((State == Dirty && !failed) || IsDisposed)
        {
            return;
        }

        var tell = State == Clean || failed;
        failed = false;
        State = Dirty;
        if (tell)
        {
            observers.NotifyCheck();
        }
    }

    internal override void MarkCheck()
    {
        if ((State != Clean && !failed) || IsDisposed)
        {
            return;
        }

        // After a formula that threw there is no value to keep: it stays Dirty.
        if (!failed)
        {
            State = Check;
        }

        failed = false;
        observers.NotifyCheck();
    }

    /// <summary>The current value, formatted with the invariant culture. Tracked, so <c>@doubled</c> in a template stays reactive.</summary>
    public override string ToString() => TemplateRuntime.Str(Value) ?? string.Empty;

    private sealed class Node : SourceNode
    {
        private readonly Computed<T> owner;

        public Node(Computed<T> owner) => this.owner = owner;

        internal override void Refresh()
        {
            if (owner.State != Clean)
            {
                owner.Update();
            }
        }
    }
}