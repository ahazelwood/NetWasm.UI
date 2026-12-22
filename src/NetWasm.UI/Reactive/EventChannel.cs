using System;
using System.ComponentModel;

namespace NetWasm.UI.Reactive;

/// <summary>
/// A typed, synchronous event channel. Publishers call <see cref="Publish"/>; every subscriber's handler
/// runs right away, in subscription order, inside one batch. Use a <see cref="Signal{T}"/> for state
/// and a channel for things that happen (each <see cref="Publish"/> is delivered, even with an equal value).
/// </summary>
/// <remarks>
/// A thin typed view of <see cref="EventChannel"/>: only the cast to <typeparamref name="T"/> is compiled per message type,
/// so each event type costs little in the Wasm. A value-type message is boxed once per <see cref="Publish"/>.
/// </remarks>
public sealed class EventChannel<T> : EventChannel
{
    /// <summary>
    /// Subscribes <paramref name="handler"/>. Called while building a component or branch, the
    /// subscription ends when that scope is disposed; inside an <see cref="Effect"/>, before its next run. Called from
    /// an event handler, it ends when that handler's component (or list row) goes, not with the branch the handler's
    /// element is in; from <c>OnMount</c>, with the scope that called it. Elsewhere (in a service, for example),
    /// dispose the returned handle to unsubscribe.
    /// The handler runs in the scope it subscribed in: <c>Use</c> and <c>Inject</c> resolve from the subscriber, not the publisher.
    /// </summary>
    public IDisposable Subscribe(Action<T> handler) => Add(handler ?? throw new ArgumentNullException(nameof(handler)));

    /// <summary>
    /// Calls every subscribed handler with <paramref name="message"/>, untracked and in one batch.
    /// A handler that throws is reported to the error boundary of the scope it subscribed in;
    /// the other handlers still run. Handlers that subscribe during the call get the next message.
    /// </summary>
    public void Publish(T message) => PublishObject(message);

    private protected override void Invoke(Delegate handler, object? message) => ((Action<T>)handler)((T)message!);
}

/// <summary>
/// The part of every <see cref="EventChannel{T}"/> that does not depend on the message type: its subscriptions and the
/// publish loop, compiled once in the Wasm rather than once per message type. Use <see cref="EventChannel{T}"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class EventChannel
{
    private EventSubscription[] subscriptions = [];

    private protected EventChannel()
    {
    }

    /// <summary>True while at least one handler is subscribed.</summary>
    public bool HasSubscribers => subscriptions.Length > 0;

    // Runs once, when the first handler subscribes (NwUi.Realtime opens its connection there).
    internal Action? FirstSubscribed { get; set; }

    // Publishes a message that must be a T of this channel's EventChannel<T>.
    internal void PublishObject(object? message)
    {
        var snapshot = subscriptions;
        if (snapshot.Length == 0)
        {
            return;
        }

        var previous = EventSubscription.BeginPublish(out var previousOwner);
        try
        {
            foreach (var subscription in snapshot)
            {
                subscription.Invoke(message);
            }
        }
        finally
        {
            EventSubscription.EndPublish(previous, previousOwner);
        }
    }

    private protected IDisposable Add(Delegate handler)
    {
        var subscription = new EventSubscription(this, handler);
        subscriptions = EventSubscription.Add(subscriptions, subscription);
        if (FirstSubscribed is { } first)
        {
            FirstSubscribed = null;
            first();
        }

        return subscription;
    }

    // Calls handler, an Action<T>, with message, a T.
    private protected abstract void Invoke(Delegate handler, object? message);

    internal void Remove(EventSubscription subscription) => subscriptions = EventSubscription.Remove(subscriptions, subscription);

    internal void Call(Delegate handler, object? message) => Invoke(handler, message);
}
/// <summary>A subscription to an <see cref="EventChannel"/>.</summary>
internal sealed class EventSubscription(EventChannel channel, Delegate handler) : IDisposable
{
    private Delegate? handler = handler;
    // The scope the handler runs in, and the one whose disposal ends the subscription.
    private Scope? owner;
    private Scope? lifetime;

    // The subscriber's scope: the component or branch being built, the scope that created the running effect, or
    // the scope of the running event handler. The handler runs with it, so Use and Inject inside the handler
    // resolve from where it subscribed, not from wherever the message is published.
    // Made in an event handler, it ends with that handler's component or row, not with the branch the handler's
    // element is in (see Scope.HandlerLifetime).
    internal static EventSubscription[] Add(EventSubscription[] current, EventSubscription subscription)
    {
        var owner = Scope.ForLookup;
        var owned = Tracker.Current is Effect || Tracker.CurrentOwner is not null;
        subscription.owner = owner;
        subscription.lifetime = owned ? owner : Scope.HandlerLifetime;
        var next = new EventSubscription[current.Length + 1];
        Array.Copy(current, next, current.Length);
        next[current.Length] = subscription;
        if (owned)
        {
            Lifecycle.OnCleanup(subscription.Dispose);
        }

        return next;
    }

    internal static EventSubscription[] Remove(EventSubscription[] current, EventSubscription subscription)
    {
        var index = Array.IndexOf(current, subscription);
        if (index < 0)
        {
            return current;
        }

        var next = new EventSubscription[current.Length - 1];
        Array.Copy(current, 0, next, 0, index);
        Array.Copy(current, index + 1, next, index, next.Length - index);
        return next;
    }

    // Handlers run outside the publisher's computation and build: published while B builds, a handler of A must
    // not see B's scope as the one it is building in (each Invoke supplies the subscriber's own scope instead).
    internal static Computation? BeginPublish(out Scope? previousOwner)
    {
        Scheduler.BeginBatch();
        var previous = Tracker.Current;
        previousOwner = Tracker.CurrentOwner;
        Tracker.Current = null;
        Tracker.CurrentOwner = null;
        return previous;
    }

    internal static void EndPublish(Computation? previous, Scope? previousOwner)
    {
        Tracker.Current = previous;
        Tracker.CurrentOwner = previousOwner;
        Scheduler.EndBatch();
    }

    public void Dispose()
    {
        if (handler is null)
        {
            return;
        }

        handler = null;
        channel.Remove(this);
    }

    public void Invoke(object? message)
    {
        // Unsubscribed earlier in the same Publish, or its scope is gone.
        var h = handler;
        if (h is null || !TryEnter(out var scope, out var previous))
        {
            return;
        }

        try
        {
            channel.Call(h, message);
        }
        catch (Exception ex)
        {
            ErrorHandling.Report(ex, scope);
        }
        finally
        {
            Tracker.HandlerOwner = previous;
        }
    }

    // False when the subscription's lifetime is over. Otherwise sets the handler's scope as Tracker.HandlerOwner and
    // returns the previous one, which the caller restores.
    private bool TryEnter(out Scope? scope, out Scope? previous)
    {
        if (lifetime is { IsDisposed: true })
        {
            // A subscription made in an event handler isn't tied to the handler's component by a cleanup: it ends
            // here, the first time a message finds that component gone, rather than staying in the channel (and
            // keeping what the handler captured alive) for as long as the channel lives.
            Dispose();
            scope = previous = null;
            return false;
        }

        // As Renderer.Invoke and Timers.Fire do: the handler runs in the subscriber's scope, so Use, Inject and
        // timers it starts belong there; once that scope is gone (a branch the subscribing handler hid), in the
        // nearest one still there. A subscription made outside any scope (a service) has none, and Use still
        // throws there rather than resolving from the publisher.
        scope = owner is { IsDisposed: true } gone ? gone.Live : owner;
        previous = Tracker.HandlerOwner;
        Tracker.HandlerOwner = scope;
        return true;
    }
}