using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Single-threaded scheduler. Signal writes inside a <see cref="Batch"/> queue effects and
/// run them once when the outermost batch ends; writes outside a batch flush immediately.
/// <see cref="Flushed"/> fires after each flush so the DOM layer can send one interop batch.
/// </summary>
public static class Scheduler
{
#if NWUI_ISOLATED
    // Per server render (see RenderState); the fields below mirror the static fields of the other builds.
    internal sealed class State
    {
        internal readonly Queue<Effect> Queue = new();
        internal readonly Queue<Action> AfterFlush = new();
        internal readonly List<Action> Flushed = new();
        internal Computation?[] First = new Computation?[4];
        internal int Depth;
        internal int FlushDepth;
        internal bool Flushing;
        internal bool FlushRequested;
        internal bool DrainingAfterFlush;
        internal bool Settling;
    }

    private static Queue<Effect> queue => RenderState.Current.Scheduler.Queue;

    private static Queue<Action> afterFlush => RenderState.Current.Scheduler.AfterFlush;

    private static List<Action> flushed => RenderState.Current.Scheduler.Flushed;

    private static Computation?[] first
    {
        get => RenderState.Current.Scheduler.First;
        set => RenderState.Current.Scheduler.First = value;
    }

    private static int depth
    {
        get => RenderState.Current.Scheduler.Depth;
        set => RenderState.Current.Scheduler.Depth = value;
    }

    private static int flushDepth
    {
        get => RenderState.Current.Scheduler.FlushDepth;
        set => RenderState.Current.Scheduler.FlushDepth = value;
    }

    private static bool flushing
    {
        get => RenderState.Current.Scheduler.Flushing;
        set => RenderState.Current.Scheduler.Flushing = value;
    }

    private static bool flushRequested
    {
        get => RenderState.Current.Scheduler.FlushRequested;
        set => RenderState.Current.Scheduler.FlushRequested = value;
    }

    private static bool drainingAfterFlush
    {
        get => RenderState.Current.Scheduler.DrainingAfterFlush;
        set => RenderState.Current.Scheduler.DrainingAfterFlush = value;
    }

    private static bool settling
    {
        get => RenderState.Current.Scheduler.Settling;
        set => RenderState.Current.Scheduler.Settling = value;
    }
#else
    private static readonly Queue<Effect> queue = new();
    private static readonly Queue<Action> afterFlush = new();
    private static int depth;
    private static int flushDepth;
    private static bool flushing;
    private static bool flushRequested;

    // True while the outermost FlushCore runs OnMount callbacks. A flush started from inside a callback
    // (its own batch ending) leaves newly queued callbacks for that outer loop instead of draining them
    // itself, so mount -> write -> mount chains run as a loop rather than recursing until the stack
    // overflows, and the cycle guard below sees every callback.
    private static bool drainingAfterFlush;

    // A list instead of a field-like event: avoids pulling multicast delegate code into the Wasm module.
    private static readonly List<Action> flushed = new();

    // Computations (selectors) that settle before the next effect runs: they read their sources only once every
    // observer of those sources has been marked, and the effects they mark then join the queue.
    private static Computation?[] first = new Computation?[4];

    private static bool settling;
#endif

    /// <summary>Raised after queued effects ran. The DOM renderer uses this to push its op batch.</summary>
    public static event Action? Flushed
    {
        add => flushed.Add(value!);
        remove => flushed.Remove(value!);
    }

    public static bool InBatch => depth > 0;

    /// <summary>True in a batch or while a flush runs: work started now is part of that update.</summary>
    internal static bool Updating => depth > 0 || flushing;

    internal static void Enqueue(Effect effect) => queue.Enqueue(effect);

    internal static void EnqueueFirst(Computation computation)
    {
        if (Tracker.PendingSettles == first.Length)
        {
#if NWUI_ISOLATED
            var grown = first;
            Array.Resize(ref grown, Tracker.PendingSettles * 2);
            first = grown;
#else
            Array.Resize(ref first, Tracker.PendingSettles * 2);
#endif
        }

        first[Tracker.PendingSettles++] = computation;
    }

    /// <summary>Queues <paramref name="action"/> to run (in its own batch) after the next flush has reached the host.</summary>
    internal static void QueueAfterFlush(Action action) => afterFlush.Enqueue(action);

    /// <summary>
    /// Runs <paramref name="action"/>, in its own batch, once the update now under way has reached the host: for work
    /// that should happen once per update however many events asked for it (a component that reads its children's sizes
    /// as they report them, then lays them out once). Called outside an update, it runs now. Actions run first in, first
    /// out; one queued by an action runs after the actions already queued.
    /// </summary>
    public static void AfterFlush(Action action)
    {
        if (action is null)
        {
            throw new ArgumentNullException(nameof(action));
        }

        afterFlush.Enqueue(action);
        if (!Updating)
        {
            Flush();
        }
    }

    /// <summary>
    /// Settles the computations queued with <see cref="EnqueueFirst"/>. Called only once the write that queued them
    /// has marked all its observers: before an effect runs, and when a <see cref="Computed{T}"/> is read.
    /// </summary>
    internal static void SettleFirst()
    {
        // A selector's source may read another Computed while it settles; the loop below settles the rest.
        if (settling)
        {
            return;
        }

        settling = true;
        try
        {
            while (Tracker.PendingSettles > 0)
            {
                var computation = first[--Tracker.PendingSettles]!;
                first[Tracker.PendingSettles] = null;
                computation.Settle();
            }
        }
        finally
        {
            settling = false;
        }
    }

    public static void Batch(Action action)
    {
        BeginBatch();
        try
        {
            action();
        }
        finally
        {
            EndBatch();
        }
    }

    // Allocation-free form of Batch for hot paths (every signal write).
    internal static void BeginBatch() => depth++;

    /// <summary>
    /// Runs <paramref name="action"/> without dependency tracking: signals it reads do not make the running
    /// <see cref="Effect"/> or <see cref="Computed{T}"/> run again. For libraries that call user code (a fetcher) from an
    /// effect.
    /// </summary>
    public static void Untracked(Action action) => Tracker.Untracked(action);

    internal static void EndBatch()
    {
        depth--;
        if (depth == 0)
        {
            Flush();
        }
    }

    public static void Flush()
    {
        if (flushing)
        {
            // Re-entered from a Flushed handler (an event the host dispatched while applying a batch):
            // the running flush picks the new work up before it returns.
            flushRequested = true;
            return;
        }

        flushDepth++;
        try
        {
            FlushCore();
        }
        finally
        {
            flushDepth--;
        }

        if (flushDepth == 0 && depth == 0)
        {
            ErrorHandling.ThrowPending();
        }
    }

    private static void FlushCore()
    {
        flushing = true;

        // Effects re-run here, possibly while an event handler or timer callback is running (Timers.Fire flushes before
        // it restores its owner, and so does a Scheduler.Flush() in a handler). They must not look context or services
        // up from that handler's scope, only from their own owner. An effect's first run keeps it (see Scope.ForLookup).
        var handlerOwner = Tracker.HandlerOwner;
        Tracker.HandlerOwner = null;
        try
        {
            // Effects may enqueue further effects; drain until stable. A Flushed handler may re-enter
            // (see Flush), in which case effects and output are drained again.
            var guard = 0;
            do
            {
                flushRequested = false;
                while (queue.Count > 0 || (Tracker.PendingSettles > 0 && !settling))
                {
                    if (++guard > 100_000)
                    {
                        throw new InvalidOperationException("Reactive update cycle detected.");
                    }

                    // Inside a settle (a flush it started), the settle's own loop handles the rest.
                    if (Tracker.PendingSettles > 0 && !settling)
                    {
                        SettleFirst();
                    }
                    else
                    {
                        queue.Dequeue().Run();
                    }
                }

                foreach (var handler in flushed.ToArray())
                {
                    handler();
                }

                if (++guard > 100_000)
                {
                    throw new InvalidOperationException("Reactive update cycle detected.");
                }
            }
            while (flushRequested || queue.Count > 0 || (Tracker.PendingSettles > 0 && !settling));
        }
        finally
        {
            flushing = false;
            flushRequested = false;
            Tracker.HandlerOwner = handlerOwner;
        }

        // OnMount callbacks: the DOM is up to date now. Each runs in its own batch so its writes
        // flush before the next callback runs. Callbacks queued by those writes are picked up by this
        // loop (first in, first out), not by the nested flush; see drainingAfterFlush.
        if (drainingAfterFlush)
        {
            return;
        }

        drainingAfterFlush = true;
        try
        {
            // A callback's own exception is reported by OnMount; one that still escapes comes from an
            // error handler that rethrew (such as App.OnError). Keep draining so the callbacks
            // queued after it still run, then rethrow the first one. Errors from the flush that ends each
            // callback's batch (an update cycle) still stop the loop, since the next callback would only
            // restart that cycle.
            ExceptionDispatchInfo? firstError = null;
            var mountGuard = 0;
            while (afterFlush.Count > 0)
            {
                if (++mountGuard > 100_000)
                {
                    // Drop what is left: those callbacks are the loop. Keeping them would restart it
                    // on the next flush.
                    afterFlush.Clear();
                    throw new InvalidOperationException("OnMount cycle detected.");
                }

                var callback = afterFlush.Dequeue();
                BeginBatch();
                try
                {
                    callback();
                }
                catch (Exception ex)
                {
                    firstError ??= ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    EndBatch();
                }
            }

            firstError?.Throw();
        }
        finally
        {
            drainingAfterFlush = false;
        }
    }

    /// <summary>Clears all state. Intended for tests.</summary>
    internal static void Reset()
    {
        queue.Clear();
        Array.Clear(first, 0, first.Length);
        Tracker.PendingSettles = 0;
        settling = false;
        afterFlush.Clear();
        FallbackSlot.ResetChecks();
        depth = 0;
        flushDepth = 0;
        flushing = false;
        flushRequested = false;
        drainingAfterFlush = false;
        flushed.Clear();
        ErrorHandling.Reset();
    }
}
