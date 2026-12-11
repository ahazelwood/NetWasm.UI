using System;

namespace NetWasm.UI.Reactive;

/// <summary>
/// A typed, synchronous event channel. Publishers call <see cref="Publish"/>; every subscriber's handler
/// runs right away, in subscription order, inside one batch. Use a <see cref="Signal{T}"/> for state
/// and a channel for things that happen (each <see cref="Publish"/> is delivered, even with an equal value).
/// </summary>
public sealed class EventChannel<T>
{
    private Subscription[] subscriptions = [];

    /// <summary>True while at least one handler is subscribed.</summary>
    public bool HasSubscribers => subscriptions.Length > 0;

    /// <summary>
    /// Subscribes <paramref name="handler"/>. Called while building a component or branch, the
    /// subscription ends when that scope is disposed; inside an <see cref="Effect"/>, before its next run. Called from
    /// an event handler, it ends when that handler's component (or list row) goes, not with the branch the handler's
    /// element is in; from <c>OnMount</c>, with the scope that called it. Elsewhere (in a service, for example),
    /// dispose the returned handle to unsubscribe.
    /// The handler runs in the scope it subscribed in: <c>Use</c> and <c>Inject</c> resolve from the subscriber, not the publisher.
    /// </summary>
    public IDisposable Subscribe(Action<T> handler)
    {
        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        // The subscriber's scope: the component or branch being built, the scope that created the running effect, or
        // the scope of the running event handler. The handler runs with it, so Use and Inject inside the handler
        // resolve from where it subscribed, not from wherever the message is published.
        // Made in an event handler, it ends with that handler's component or row, not with the branch the handler's
        // element is in (see Scope.HandlerLifetime).
        var owner = Scope.ForLookup;
        var owned = Tracker.Current is Effect || Tracker.CurrentOwner is not null;
        var subscription = new Subscription(this, handler, owner, owned ? owner : Scope.HandlerLifetime);
        subscriptions = [.. subscriptions, subscription];
        if (owned)
        {
            Lifecycle.OnCleanup(subscription.Dispose);
        }

        return subscription;
    }

    /// <summary>
    /// Calls every subscribed handler with <paramref name="message"/>, untracked and in one batch.
    /// A handler that throws is reported to the error boundary of the scope it subscribed in;
    /// the other handlers still run. Handlers that subscribe during the call get the next message.
    /// </summary>
    public void Publish(T message)
    {
        var snapshot = subscriptions;
        if (snapshot.Length == 0)
        {
            return;
        }

        Scheduler.BeginBatch();

        // Handlers run outside the publisher's computation and build: published while B builds, a handler of A must
        // not see B's scope as the one it is building in (each Invoke supplies the subscriber's own scope instead).
        var previous = Tracker.Current;
        var previousOwner = Tracker.CurrentOwner;
        Tracker.Current = null;
        Tracker.CurrentOwner = null;
        try
        {
            foreach (var subscription in snapshot)
            {
                subscription.Invoke(message);
            }
        }
        finally
        {
            Tracker.Current = previous;
            Tracker.CurrentOwner = previousOwner;
            Scheduler.EndBatch();
        }
    }

    private void Remove(Subscription subscription)
    {
        var current = subscriptions;
        var index = Array.IndexOf(current, subscription);
        if (index < 0)
        {
            return;
        }

        var next = new Subscription[current.Length - 1];
        Array.Copy(current, 0, next, 0, index);
        Array.Copy(current, index + 1, next, index, next.Length - index);
        subscriptions = next;
    }

    private sealed class Subscription : IDisposable
    {
        private readonly EventChannel<T> channel;
        // The scope the handler runs in, and the one whose disposal ends the subscription.
        private readonly Scope? owner;
        private readonly Scope? lifetime;
        private Action<T>? handler;

        public Subscription(EventChannel<T> channel, Action<T> handler, Scope? owner, Scope? lifetime)
        {
            this.channel = channel;
            this.handler = handler;
            this.owner = owner;
            this.lifetime = lifetime;
        }

        public void Invoke(T message)
        {
            // Unsubscribed earlier in the same Publish, or its scope is gone.
            var h = handler;
            if (h is null)
            {
                return;
            }

            if (lifetime is { IsDisposed: true })
            {
                // A subscription made in an event handler isn't tied to the handler's component by a cleanup: it ends
                // here, the first time a message finds that component gone, rather than staying in the channel (and
                // keeping what the handler captured alive) for as long as the channel lives.
                Dispose();
                return;
            }

            // As Renderer.Invoke and Timers.Fire do: the handler runs in the subscriber's scope, so Use, Inject and
            // timers it starts belong there; once that scope is gone (a branch the subscribing handler hid), in the
            // nearest one still there. A subscription made outside any scope (a service) has none, and Use still
            // throws there rather than resolving from the publisher.
            var scope = owner is { IsDisposed: true } gone ? gone.Live : owner;
            var previous = Tracker.HandlerOwner;
            Tracker.HandlerOwner = scope;
            try
            {
                h(message);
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

        public void Dispose()
        {
            if (handler is null)
            {
                return;
            }

            handler = null;
            channel.Remove(this);
        }
    }
}
