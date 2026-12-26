using System;
using System.Collections.Generic;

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
        internal int Drain;
        internal int Guard;
        internal int WaitingDrivers;
        internal Effect? Running;
        internal Dictionary<object, object?>? Wakes;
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

    private static int drain
    {
        get => RenderState.Current.Scheduler.Drain;
        set => RenderState.Current.Scheduler.Drain = value;
    }

    private static int guard
    {
        get => RenderState.Current.Scheduler.Guard;
        set => RenderState.Current.Scheduler.Guard = value;
    }

    internal static int WaitingDrivers
    {
        get => RenderState.Current.Scheduler.WaitingDrivers;
        set => RenderState.Current.Scheduler.WaitingDrivers = value;
    }

    private static Effect? running
    {
        get => RenderState.Current.Scheduler.Running;
        set => RenderState.Current.Scheduler.Running = value;
    }

    private static Dictionary<object, object?>? wakes
    {
        get => RenderState.Current.Scheduler.Wakes;
        set => RenderState.Current.Scheduler.Wakes = value;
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

    // Numbers each run of FlushCore's drain loop, so an effect can count its own runs in one drain (see Effect.CountRun).
    private static int drain;

    // What the last flush has run so far (see MaxRunsPerFlush). Over the limit once it was stopped, because it did not
    // settle or because its output failed.
    private static int guard;

    // How many queued effects decide whether other effects stay (see Scope.DrivenBy). While it is 0, the drain loop
    // runs the queue as it is, so an update that changes no branch and no list pays one comparison per effect.
    internal static int WaitingDrivers;

    // The effect the drain loop ran last: the one that queued any effect queued meanwhile.
    private static Effect? running;

    // While a drain suspects a cycle: for each effect queued since, the effect that queued it (null for none). Null
    // otherwise, so an update without a cycle records nothing. Typed as Scope's context map is, so the Wasm module
    // gets no new generic instantiation for it.
    private static Dictionary<object, object?>? wakes;
#endif

    // How often one effect may run in one drain before it is taken for a cycle. An effect that reaches a fixed point
    // runs a few times; one that writes what it reads (or what another effect it feeds reads) never does. The
    // 100,000-run guard below counts runs of every effect together, so it has to allow one run of each of a page's
    // many effects; this one counts per effect and stops a cycle 50 to 100 times sooner, which matters when each run
    // is costly (a keyed list walking 10,000 rows took 5.5 s to reach the old guard).
    private const int MaxRunsPerEffect = 1_000;

    // Every turn of a flush counts towards this one, whatever ran in it, so the flush always ends.
    private const int MaxRunsPerFlush = 100_000;

    // Runs after the limit before the scheduler decides whether the effect is on the cycle: every effect of a cycle
    // runs once per turn of it, so a few turns record who queues whom all the way round.
    private const int RecordRuns = 8;

    // Developer-facing, like the framework's other exception messages: not localized.
    private const string CycleMessage =
        "Reactive update cycle detected: an effect ran more than 1,000 times in one update and was stopped. " +
        "Read a signal it also writes with Peek().";

    /// <summary>Raised after queued effects ran. The DOM renderer uses this to push its op batch.</summary>
    public static event Action? Flushed
    {
        add => flushed.Add(value!);
        remove => flushed.Remove(value!);
    }

    public static bool InBatch => depth > 0;

    /// <summary>True in a batch or while a flush runs: work started now is part of that update.</summary>
    internal static bool Updating => depth > 0 || flushing;

    internal static void Enqueue(Effect effect)
    {
        if (wakes is { } recording)
        {
            recording[effect] = running;
        }

        queue.Enqueue(effect);
    }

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
    /// as they report them, then lays them out once). Actions run first in, first out; one queued by an action runs
    /// after the actions already queued.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It runs in the scope it was asked for in, as a timer callback does: <c>Use</c> and <c>Inject</c> look from there,
    /// and an exception goes to that scope's error boundary, then to <c>App.OnError</c>. When that scope has gone by
    /// then, it still runs, in the nearest one around it.
    /// </para>
    /// <para>
    /// It runs after every effect of the update and every <see cref="Flushed"/> handler. Outside an update, the call is
    /// a <see cref="Flush"/>: effects still waiting run first, <paramref name="action"/> has run when it returns, and an
    /// error that neither a boundary nor <c>App.OnError</c> took is thrown from it.
    /// </para>
    /// <para>
    /// During a server render it does nothing, as <c>OnMount</c>: there is no document to work on.
    /// </para>
    /// </remarks>
    public static void AfterFlush(Action action)
    {
        if (action is null)
        {
            throw new ArgumentNullException(nameof(action));
        }

        if (ServerRendering.Active)
        {
            return;
        }

        // As a timer picks its scope. The effect's own one matters: an effect runs with no current owner, and a re-run
        // with no handler owner either.
        var owner = Tracker.CurrentOwner ?? (Tracker.Current as Effect)?.Owner ?? Tracker.HandlerOwner;
        QueueAfterFlush(() => Lifecycle.Invoke(action, owner?.Live));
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

        // Throws nothing: see Try.
        flushDepth++;
        FlushCore();
        flushDepth--;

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

        // Effects may enqueue further effects; drain until stable. A Flushed handler may re-enter
        // (see Flush), in which case effects and output are drained again.
        guard = 0;
        ++drain;
        do
        {
            flushRequested = false;

            // An error that escapes an effect must not keep the output from the host: the page would stay behind
            // until a later update. The other effects run too, as they do when no handler is set, so one that
            // throws holds back no other's changes.
            while (HasQueued && guard <= MaxRunsPerFlush)
            {
                Try(RunQueued);
            }

            running = null;
            wakes = null;

            // Each handler runs even if one before it threw: the DOM layer's may come after an app's own.
            var sent = true;
            foreach (var handler in flushed.ToArray())
            {
                sent &= Try(handler);
            }

            if (++guard > MaxRunsPerFlush)
            {
                ErrorHandling.Escaped(new InvalidOperationException("Reactive update cycle detected."));
            }

            if (!sent)
            {
                // The host may not have the update: what waits for it (OnMount) waits for the next flush.
                guard = MaxRunsPerFlush + 1;
            }
        }
        while (guard <= MaxRunsPerFlush && (flushRequested || HasQueued));

        flushing = false;
        flushRequested = false;
        Tracker.HandlerOwner = handlerOwner;

        // OnMount callbacks: the DOM is up to date now. Each runs in its own batch so its writes
        // flush before the next callback runs. Callbacks queued by those writes are picked up by this
        // loop (first in, first out), not by the nested flush; see drainingAfterFlush.
        if (drainingAfterFlush)
        {
            return;
        }

        // A callback's own exception is reported by OnMount; one that still escapes (App.OnError rethrew it) does not
        // stop the callbacks after it. A flush that was stopped, this one or the one that ends a callback's batch, does:
        // the next callback would only restart its cycle, or work on a page that may not have the update.
        drainingAfterFlush = true;
        var mountGuard = 0;
        while (afterFlush.Count > 0 && guard <= MaxRunsPerFlush)
        {
            if (++mountGuard > 100_000)
            {
                // Drop what is left: those callbacks are the loop. Keeping them would restart it
                // on the next flush.
                afterFlush.Clear();
                ErrorHandling.Escaped(new InvalidOperationException("OnMount cycle detected."));
                break;
            }

            BeginBatch();
            Try(afterFlush.Dequeue());
            EndBatch();
        }

        drainingAfterFlush = false;
    }

    /// <summary>
    /// Runs <paramref name="action"/>; false if it threw. The error is kept until the outermost flush is done, which
    /// throws the first one. One shared method rather than a try block at each call keeps the Wasm small.
    /// </summary>
    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            ErrorHandling.Escaped(ex);
            return false;
        }
    }

    // Inside a settle (a flush it started), the settle's own loop handles the computations.
    private static bool HasQueued => queue.Count > 0 || (Tracker.PendingSettles > 0 && !settling);

    /// <summary>
    /// Runs the queued effects until none is left or the flush reached its limit. An error that escapes one leaves the
    /// rest queued; calling this again goes on after it.
    /// </summary>
    private static void RunQueued()
    {
        while (HasQueued)
        {
            if (++guard > MaxRunsPerFlush)
            {
                return; // FlushCore reports it
            }

            // Inside a settle (a flush it started), the settle's own loop handles the rest.
            if (Tracker.PendingSettles > 0 && !settling)
            {
                SettleFirst();
            }
            else
            {
                var effect = queue.Dequeue();
                if (!effect.IsScheduled)
                {
                    // Its list ran it already, for a new item (see TemplateRow.Take).
                    continue;
                }

                // An effect in a branch or a list row whose own effect waits too goes behind that one, which may
                // dispose it because what it reads is gone. Not a run, so the guard doesn't count it; each turn
                // of the queue runs at least the outermost one waiting, so this ends.
                if ((WaitingDrivers > 0 || KeptHooks.InUse is not null) && effect.MustWait)
                {
                    if (KeptHooks.InUse is null)
                    {
                        queue.Enqueue(effect);
                        guard--;
                        continue;
                    }

                    var hold = KeptContent.Hold(effect);
                    if (hold == 0)
                    {
                        queue.Enqueue(effect);
                    }

                    if (hold < 2)
                    {
                        guard--;
                        continue;
                    }
                }

                var runs = effect.CountRun(drain);
                if (runs > MaxRunsPerEffect)
                {
                    var recorded = wakes;
                    if (recorded is null)
                    {
                        // Looks like a cycle: record who queues whom for a few turns of it, then decide.
                        wakes = new Dictionary<object, object?>();
                    }
                    else if (runs > MaxRunsPerEffect + RecordRuns)
                    {
                        // Stop the effect if it is on the cycle, or the next write to anything it reads
                        // starts the cycle again (and in Wasm, a second uncaught throw ends the program). An
                        // effect that only follows the cycle, such as a keyed list or one that copies a value
                        // into another signal, keeps running and its count starts again, so the page still
                        // updates afterwards. Stopping one effect of a cycle ends it; if none is found, the
                        // 100,000-run guard above still ends the drain.
                        if (OnCycle(effect, recorded))
                        {
                            effect.Unschedule();
                            var error = Scope.TryDispose(effect, null);

                            // To the stopped effect's own boundary, as an error from its run would go; with
                            // none, Flush rethrows it once this update has reached the host. Also when a
                            // cleanup of the effect threw: the cycle is what has to be fixed.
                            ErrorHandling.Report(new InvalidOperationException(CycleMessage), effect.Owner);
                            error?.Throw();
                            continue;
                        }

                        effect.ResetRuns();
                    }
                }

                running = effect;
                effect.Run();
            }
        }
    }

    /// <summary>
    /// Whether the effects that queued <paramref name="effect"/>, followed back one by one, lead to it again: it is then
    /// on the cycle. A follower's chain leads into the cycle and never back. The walk is bounded by the effects
    /// recorded, since the chain may end in a cycle the effect is not on, and it runs at most once per 1,000 runs of
    /// an effect, so it costs at most a step per run.
    /// </summary>
    private static bool OnCycle(Effect effect, Dictionary<object, object?> queuedBy)
    {
        queuedBy.TryGetValue(effect, out var waker);
        for (var steps = queuedBy.Count; waker is not null && steps > 0; steps--)
        {
            if (ReferenceEquals(waker, effect))
            {
                return true;
            }

            queuedBy.TryGetValue(waker, out waker);
        }

        return false;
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
        running = null;
        wakes = null;
        WaitingDrivers = 0;
        KeptContent.Reset();
        flushed.Clear();
        ErrorHandling.Reset();
    }
}
