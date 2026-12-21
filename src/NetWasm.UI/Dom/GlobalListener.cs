using System;
using System.Buffers.Binary;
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

    private GlobalListener()
    {
    }

    internal static GlobalListener Add(GlobalTarget target, string eventName, Action<DomEvent> handler, ListenerFlags flags, string? keys, Element? within)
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
        UI.Listener? listener = null;
        Action<DomEvent> run = outlives ? e => { Track(listener!); handler(e); } : handler;
        listener = keys is null ? new UI.Listener(eventName, run, flags) : new UI.Listener(eventName, run, flags, keys);
        listener.Owner = outlives ? Tracker.HandlerOwner : Scope.ForLookup;
        result.handlerId = Renderer.AddGlobalListener(target, listener, flags, within?.Id ?? 0);
        result.Own(owner);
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
        UI.Listener? listener = null;

        // The host sends the rect with the event; a host that sends nothing is asked for it.
        Renderer.UseRawListeners();
        Action<byte[]> measured = payload => handler(ReadRect(payload) ?? element.GetRect());
        listener = new UI.Listener("resize", outlives
            ? payload => { Track(listener!); measured(payload); }
            : measured);
        listener.Owner = outlives ? Tracker.HandlerOwner : Scope.ForLookup;
        result.handlerId = Renderer.ObserveResize(element.Id, listener);
        result.Own(owner);
        return result;
    }

    /// <summary>The rect of a resize payload: x, y, width and height as little-endian doubles. Null when there is none.</summary>
    internal static Rect? ReadRect(byte[] payload)
    {
        if (payload.Length < 32)
        {
            return null;
        }

        var span = new ReadOnlySpan<byte>(payload);
        return new Rect(
            BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(span)),
            BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(span.Slice(8))),
            BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(span.Slice(16))),
            BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(span.Slice(24))));
    }

    /// <summary>The payload <see cref="ReadRect"/> reads: what the browser host sends with a resize observation.</summary>
    internal static byte[] WriteRect(Rect rect)
    {
        var bytes = new byte[32];
        var span = new Span<byte>(bytes);
        BinaryPrimitives.WriteInt64LittleEndian(span, BitConverter.DoubleToInt64Bits(rect.X));
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(8), BitConverter.DoubleToInt64Bits(rect.Y));
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(16), BitConverter.DoubleToInt64Bits(rect.Width));
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(24), BitConverter.DoubleToInt64Bits(rect.Height));
        return bytes;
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
        if (Tracker.Current is Effect || Tracker.CurrentOwner is not null || Scope.HandlerLifetime is not { } owner)
        {
            return null;
        }

        outlives = owner != Tracker.HandlerOwner && !owner.IsDisposed;
        return owner;
    }

    /// <summary>
    /// Ties the registration to the current scope or effect run, or else to <paramref name="owner"/> (see
    /// <see cref="LifetimeOwner"/>): it goes when they do. Added with none of them, the caller
    /// disposes it.
    /// </summary>
    private void Own(Scope? owner)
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
            lifetimeOwner = owner;
            owner.Register(this);
        }
    }

    /// <summary>
    /// Runs before the handler of a listener added in a branch of its component (an "Edit" button's click outside, the
    /// button's branch hidden by that same click): once that branch is gone, the listener runs in the nearest scope
    /// still there, so <c>Use</c>, <c>Inject</c>, timers it starts and its errors go there rather than nowhere.
    /// </summary>
    /// <remarks>
    /// Only for a listener added from an event handler (its owner is that handler's scope, never null) and owned by a
    /// scope above it, which is there while the listener is: <see cref="Scope.Live"/> finds that one at the latest.
    /// </remarks>
    private static void Track(UI.Listener listener)
    {
        var scope = listener.Owner!;
        if (scope.IsDisposed)
        {
            listener.Owner = scope.Live;
            Tracker.HandlerOwner = listener.Owner;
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
    }
}
