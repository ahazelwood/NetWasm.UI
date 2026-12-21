using System;

namespace NetWasm.UI.Reactive;

/// <summary>Component/effect lifecycle hooks. Also exposed as <c>Html.OnMount</c> / <c>Html.OnCleanup</c>.</summary>
public static class Lifecycle
{
    /// <summary>
    /// Registers <paramref name="cleanup"/> to run when the current owner goes away.
    /// Inside an <see cref="Effect"/> it runs before the effect's next run and when the effect is disposed;
    /// while building it runs when the component/branch scope is disposed (reverse registration order).
    /// </summary>
    public static void OnCleanup(Action cleanup)
    {
        if (Tracker.Current is Effect effect)
        {
            effect.AddCleanup(cleanup);
            return;
        }

        var scope = Tracker.CurrentOwner ?? throw new InvalidOperationException(
            "OnCleanup must be called while building a component or inside an Effect.");
        scope.Register(new ActionDisposable(cleanup));
    }

    /// <summary>
    /// The scope whose <c>OnMount</c> callback is running, or null. A document listener added there belongs to that
    /// scope, as one added while building it does, not to its component (see <c>GlobalListener</c>).
    /// </summary>
#if NWUI_ISOLATED
    internal static Scope? Mounting
    {
        get => RenderState.Current.Mounting;
        set => RenderState.Current.Mounting = value;
    }
#else
    internal static Scope? Mounting;
#endif

    /// <summary>
    /// Runs <paramref name="callback"/> once, after the DOM ops of the current update have been applied
    /// by the host (so the nodes exist in the document). Skipped if the owning scope is disposed first.
    /// Signal writes inside the callback are batched into one follow-up update. During a server render
    /// (NwUi.Server) it is skipped: there is no document, and it runs in the browser once the page has hydrated.
    /// </summary>
    public static void OnMount(Action callback)
    {
        if (ServerRendering.Active)
        {
            return;
        }

        var scope = Tracker.CurrentOwner;
        Scheduler.QueueAfterFlush(() =>
        {
            if (scope is null || !scope.IsDisposed)
            {
                // With the scope that registered it as the handler owner, so Use and Inject work here as in an event
                // handler, and errors go to that scope's boundary.
                var previous = Mounting;
                Mounting = scope;
                try
                {
                    Invoke(callback, scope);
                }
                finally
                {
                    Mounting = previous;
                }
            }
        });
    }

    /// <summary>
    /// Runs a callback that user code registered (a timer, <c>OnMount</c>, a cleanup) untracked, with
    /// <paramref name="owner"/> as the handler owner: <c>Use</c>, <c>Inject</c> and timers it starts resolve from there
    /// (from nowhere when it is null), and an exception goes to the nearest error boundary of <paramref name="owner"/>.
    /// Outside an update it is one batched update; inside one (an effect's cleanups run in the effect's own update,
    /// <c>OnMount</c> in its own batch) it opens no batch of its own, so it adds no flush. It allocates nothing.
    /// One shared method rather than a try block at each call site keeps the Wasm small.
    /// </summary>
    internal static void Invoke(Action action, Scope? owner) => Invoke(action, owner, owner);

    /// <summary>As <see cref="Invoke(Action, Scope?)"/>, with exceptions reported to <paramref name="errors"/>'s nearest
    /// boundary instead of <paramref name="owner"/>'s.</summary>
    internal static void Invoke(Action action, Scope? owner, Scope? errors)
    {
        var previousOwner = Tracker.HandlerOwner;
        Tracker.HandlerOwner = owner;
        try
        {
            var batch = !Scheduler.Updating;
            if (batch)
            {
                Scheduler.BeginBatch();
            }

            var previous = Tracker.Current;
            Tracker.Current = null;
            try
            {
                action();
            }
            finally
            {
                Tracker.Current = previous;
                if (batch)
                {
                    // Inside the try, as Scheduler.Batch was: an error from this flush goes to the owner's boundary.
                    Scheduler.EndBatch();
                }
            }
        }
        catch (Exception ex)
        {
            ErrorHandling.Report(ex, errors);
        }
        finally
        {
            Tracker.HandlerOwner = previousOwner;
        }
    }

    private sealed class ActionDisposable : IDisposable
    {
        private Action? action;

        public ActionDisposable(Action action) => this.action = action;

        public void Dispose()
        {
            var a = action;
            action = null;
            if (a is not null)
            {
                // With no event handler's scope: the scope may be disposed from another component's handler, and the
                // cleanup must not look context or services up there.
                Invoke(a, null);
            }
        }
    }
}
