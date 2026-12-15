using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// One open overlay (Dialog, Popover, Menu, Select, Tooltip or Combobox list) on the shared dismiss-layer stack, so
/// Escape closes only the topmost one (issue #89).
/// </summary>
/// <remarks>
/// <para>Layers push themselves while open, in the order they open. The top layer listens for Escape on the document
/// (bubble phase, after the handlers of the focused element) and decides who closes:</para>
/// <list type="bullet">
/// <item>A layer the browser closes itself (<see cref="ClosedByBrowser"/>: a modal <c>&lt;dialog&gt;</c> or a
/// <c>popover="auto"</c>) is left to the browser's close request, which targets the topmost of those anyway.</item>
/// <item>A layer the browser knows nothing about (a manual tooltip, the combobox list) closes here, and the Escape is
/// marked taken, so a <see cref="Dialog"/> below ignores the <c>cancel</c> that follows.</item>
/// <item>When a Menu or Select cancelled the keydown (<see cref="EscapeCancelled"/>), the browser closes nothing, so the
/// top layer closes here whatever its kind: the menu itself, or a tooltip opened inside it.</item>
/// </list>
/// <para>A Tooltip inside an open Dialog, Popover, Menu or Select that is the top layer opens as <c>popover="auto"</c>,
/// nested in it, so the browser's close request closes the tooltip and not its parent. Inside a popover layer that needs
/// the tooltip to be a DOM descendant of it (<see cref="PopoverElement"/>); otherwise it stays <c>manual</c>.</para>
/// </remarks>
internal sealed class DismissLayer
{
    /// <summary>The nearest enclosing layer, for content (a Tooltip) that wants to nest in it.</summary>
    public static readonly Context<DismissLayer?> Context = new("NetWasm.UI.Primitives.DismissLayer", null);

    // The stack and Escape marks of the app's UI: in a server render (where nothing opens, but effects still read
    // them), the render's own, so concurrent renders share nothing (see RenderLocal).
    private static readonly RenderLocal<Layers> Shared = new(static () => new Layers());

    private static List<DismissLayer> Stack => Shared.Value.Stack;

    // Bumped on every push and pop, so the layers can move the document listener to the new top.
    private static Signal<int> Version => Shared.Value.Version;

    // Set by the focused element's handlers during one Escape keydown, read and reset by the top layer's listener.
    private static bool pendingCancelled
    {
        get => Shared.Value.PendingCancelled;
        set => Shared.Value.PendingCancelled = value;
    }

    private static bool pendingHandled
    {
        get => Shared.Value.PendingHandled;
        set => Shared.Value.PendingHandled = value;
    }

    // Set by the top layer's listener when the Escape is used up, read and reset by a Dialog's cancel.
    private static bool escapeTaken
    {
        get => Shared.Value.EscapeTaken;
        set => Shared.Value.EscapeTaken = value;
    }

    private readonly Action close;

    private DismissLayer(Action close, bool closedByBrowser)
    {
        this.close = close;
        ClosedByBrowser = closedByBrowser;
    }

    /// <summary>The topmost open layer, or null.</summary>
    public static DismissLayer? Top => Stack.Count == 0 ? null : Stack[Stack.Count - 1];

    /// <summary>
    /// Whether the browser closes this layer itself on an Escape whose keydown is not cancelled: a modal dialog or a
    /// <c>popover="auto"</c>. Can change while closed (a tooltip picks its popover mode when it opens).
    /// </summary>
    public bool ClosedByBrowser { get; set; }

    /// <summary>
    /// The element of a popover layer (Popover, Menu, Select). A <c>popover="auto"</c> stays open with it only as its
    /// DOM descendant; opened elsewhere (moved out with a Portal), it would make the browser close this one. Null for a
    /// dialog, which an auto popover opening does not close.
    /// </summary>
    public Element? PopoverElement { get; set; }

    /// <summary>Whether the layer is on the stack.</summary>
    public bool IsOpen => Stack.Contains(this);

    /// <summary>
    /// Registers a layer that is on the stack while <paramref name="isOpen"/> is true. Call it while building the
    /// owning component: its effects and listener belong to it.
    /// </summary>
    /// <param name="isOpen">The open state, read reactively.</param>
    /// <param name="close">Closes the layer, as the user did it (a state change that is reported).</param>
    /// <param name="closedByBrowser">See <see cref="ClosedByBrowser"/>.</param>
    public static DismissLayer Register(Func<bool> isOpen, Action close, bool closedByBrowser)
    {
        var layer = new DismissLayer(close, closedByBrowser);

        _ = new Effect(() =>
        {
            if (!isOpen())
            {
                return;
            }

            layer.Push();
            OnCleanup(layer.Pop);
        });

        _ = new Effect(() =>
        {
            if (!isOpen() || Version.Value < 0 || Top != layer)
            {
                return;
            }

            // Owned by this effect run: only the top layer listens. A listener added while an Escape is dispatched
            // (the layer below, after the top closed) does not get that same Escape.
            OnDocument("keydown", layer.OnKeyDown);
        });

        return layer;
    }

    /// <summary>
    /// Whether this layer is the topmost open one when <paramref name="except"/> is left out: the layer a panel opening
    /// now would be nested in.
    /// </summary>
    public bool IsTopExcept(DismissLayer? except)
    {
        for (var i = Stack.Count - 1; i >= 0; i--)
        {
            if (Stack[i] != except)
            {
                return Stack[i] == this;
            }
        }

        return false;
    }

    /// <summary>
    /// Called by a handler that cancels the default action of the Escape keydown being dispatched (Menu and Select
    /// cancel every key): the browser will not close anything, so the top layer closes itself.
    /// </summary>
    public static void EscapeCancelled() => pendingCancelled = true;

    /// <summary>
    /// Called by a handler that used the Escape keydown being dispatched for something else (a closed Combobox clearing
    /// its text): no layer closes, and a Dialog ignores the <c>cancel</c> that follows.
    /// </summary>
    public static void EscapeHandled() => pendingHandled = true;

    /// <summary>
    /// For a Dialog's <c>cancel</c>: true when the Escape that caused it was already used by a layer above the dialog
    /// (or by the focused element), so the dialog stays open. Resets the mark.
    /// </summary>
    public static bool TakeEscape()
    {
        var taken = escapeTaken;
        escapeTaken = false;
        return taken;
    }

    private void Push()
    {
        if (Stack.Count == 0)
        {
            // Marks left by an Escape with no layer open (nothing listened to consume them).
            pendingCancelled = false;
            pendingHandled = false;
            escapeTaken = false;
        }

        Stack.Remove(this);
        Stack.Add(this);
        Version.Value = Version.Peek() + 1;
    }

    private void Pop()
    {
        if (!Stack.Remove(this))
        {
            return;
        }

        if (Stack.Count == 0)
        {
            escapeTaken = false;
        }

        Version.Value = Version.Peek() + 1;
    }

    private void OnKeyDown(DomEvent e)
    {
        if (e.Key != "Escape")
        {
            return;
        }

        var cancelled = pendingCancelled;
        var handled = pendingHandled;
        pendingCancelled = false;
        pendingHandled = false;

        // Only a keydown that is not cancelled goes on to the browser's close request (a dialog's cancel).
        escapeTaken = !cancelled && handled;
        if (handled || (ClosedByBrowser && !cancelled))
        {
            return;
        }

        escapeTaken = !cancelled;
        close();
    }

    private sealed class Layers
    {
        public readonly List<DismissLayer> Stack = new();
        public readonly Signal<int> Version = new(0);
        public bool PendingCancelled;
        public bool PendingHandled;
        public bool EscapeTaken;
    }
}
