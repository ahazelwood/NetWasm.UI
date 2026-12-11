using System;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Dom;

/// <summary>
/// A document/window listener or resize observation owned by the current component scope or effect run, by the scope
/// whose <c>OnMount</c> added it, or, added from an event handler, by that handler's component or list row (removed when
/// that is disposed). Created by <c>Html.OnDocument</c>, <c>Html.OnWindow</c> and <c>Html.OnResize</c>.
/// </summary>
internal sealed class GlobalListener : IDisposable
{
    private int handlerId;

    // The component's or row's scope this registration was added to, so disposing it early takes it out again.
    private Scope? lifetimeOwner;

    // Set when the listener can outlive the scope it runs in (see Track).
    private UI.Listener? listener;

    private GlobalListener()
    {
    }

    internal static GlobalListener Add(GlobalTarget target, string eventName, Action<DomEvent> handler, ListenerFlags flags, Element? within)
    {
        if (string.IsNullOrEmpty(eventName))
        {
            throw new ArgumentException("An event name is required.", nameof(eventName));
        }

        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        var result = new GlobalListener();
        var owner = result.LifetimeOwner(out var outlives);

        // The handler runs in the scope it was added from (for Use, Inject and error boundaries), as for Html.After: the
        // component being built, the scope that created the running effect, or the running handler's or OnMount's scope.
        var listener = outlives
            ? new UI.Listener(eventName, e => { result.Track(); handler(e); }, flags)
            : new UI.Listener(eventName, handler, flags);
        listener.Owner = Scope.ForLookup;
        result.handlerId = Renderer.AddGlobalListener(target, listener, flags, within?.Id ?? 0);
        result.Own(owner, outlives ? listener : null);
        return result;
    }

    internal static GlobalListener Resize(Element element, Action<Rect> handler)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        var result = new GlobalListener();
        var owner = result.LifetimeOwner(out var outlives);
        var listener = new UI.Listener("resize", outlives
            ? () => { result.Track(); handler(element.GetRect()); }
            : () => handler(element.GetRect()));
        listener.Owner = Scope.ForLookup;
        result.handlerId = Renderer.ObserveResize(element.Id, listener);
        result.Own(owner, outlives ? listener : null);
        return result;
    }

    /// <summary>
    /// Where the registration belongs when added from an event handler: the component or list row of that handler's
    /// scope (<see cref="Scope.LifetimeOwner"/>), not the branch its element was built in. From <c>OnMount</c>, the
    /// scope that called it. Null while building or in an effect run (which own it themselves) and outside all of these
    /// (the caller disposes it). <paramref name="outlives"/> tells whether that is a scope above the handler's, which
    /// may go first.
    /// </summary>
    private Scope? LifetimeOwner(out bool outlives)
    {
        outlives = false;
        if (Tracker.Current is Effect || Tracker.CurrentOwner is not null || Tracker.HandlerOwner is not { } handlerScope)
        {
            return null;
        }

        // OnMount runs for the scope that called it, a branch's included, as part of building it: what it adds goes with
        // that scope. An event handler's additions go with its component or row.
        var owner = Lifecycle.Mounting == handlerScope ? handlerScope : handlerScope.LifetimeOwner;
        outlives = owner != handlerScope && !owner.IsDisposed;
        return owner;
    }

    /// <summary>
    /// Ties the registration to the current scope or effect run, or else to <paramref name="owner"/> (see
    /// <see cref="LifetimeOwner"/>): it goes when they do. Added with none of them, the caller
    /// disposes it.
    /// </summary>
    private void Own(Scope? owner, UI.Listener? outliving)
    {
        if (owner is null)
        {
            if (Tracker.Current is Effect || Tracker.CurrentOwner is not null)
            {
                Lifecycle.OnCleanup(Dispose);
            }
        }
        else if (owner.IsDisposed)
        {
            // Its component or row is already gone: it would never be removed.
            Dispose();
        }
        else
        {
            listener = outliving;
            lifetimeOwner = owner;
            owner.Register(this);
        }
    }

    /// <summary>
    /// Runs before the handler of a listener added in a branch of its component (an "Edit" button's click outside, the
    /// button's branch hidden by that same click): once that branch is gone, the listener runs in the nearest scope
    /// still there, so <c>Use</c>, <c>Inject</c>, timers it starts and its errors go there rather than nowhere.
    /// </summary>
    private void Track()
    {
        if (listener is { Owner: { IsDisposed: true } gone } l)
        {
            l.Owner = gone.Live;
            Tracker.HandlerOwner = l.Owner;
        }
    }

    public void Dispose()
    {
        if (handlerId != 0)
        {
            Renderer.RemoveGlobalListener(handlerId);
            handlerId = 0;
        }

        // Disposed before its component or row: the scope no longer holds it, so adding and removing listeners in a
        // handler again and again does not grow the scope.
        lifetimeOwner?.Unregister(this);
        lifetimeOwner = null;
        listener = null;
    }
}
