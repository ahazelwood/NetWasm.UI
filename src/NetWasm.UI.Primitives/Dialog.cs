using System;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound modal dialog (the WAI-ARIA dialog pattern) on the native <c>&lt;dialog&gt;</c>:
/// <c>&lt;Dialog&gt;&lt;DialogTrigger&gt;…&lt;/DialogTrigger&gt;&lt;DialogContent&gt;&lt;DialogTitle&gt;…&lt;/DialogTitle&gt;…&lt;DialogClose&gt;…&lt;/DialogClose&gt;&lt;/DialogContent&gt;&lt;/Dialog&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// The content opens with <c>showModal()</c>, so the browser makes the rest of the page inert, traps focus,
/// renders <c>::backdrop</c> and puts focus back on the opener when it closes. Escape and a click on the
/// backdrop close it.
/// </para>
/// <para>
/// Uncontrolled, it keeps its own state, starting from <see cref="DefaultOpen"/>. Controlled, the caller
/// passes <see cref="Open"/> (in a template, <c>@bind-Open</c>) and owns the state. Either way
/// <see cref="OnOpenChange"/> reports only a change the user made (trigger, close button, Escape, backdrop),
/// never one the caller made by setting the signal.
/// </para>
/// <para>
/// Headless: the parts render structure, ARIA and <c>data-state="open|closed"</c>. Animations and the
/// page-scroll lock belong in CSS (see docs/headless-libraries.md).
/// </para>
/// </remarks>
public sealed class Dialog : Component
{
    /// <summary>The open state, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the dialog.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build() =>
        DialogParts.Root(new DialogState(UseId("dialog"), Open ?? new Signal<bool>(DefaultOpen), OnOpenChange, alert: false), Attributes, ChildContent);
}

/// <summary>The button that opens the <see cref="Dialog"/>.</summary>
public sealed class DialogTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Trigger(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>
/// The <c>&lt;dialog&gt;</c> itself, shown with <c>showModal()</c> while the <see cref="Dialog"/> is open. It is
/// labelled by the <see cref="DialogTitle"/> and described by the <see cref="DialogDescription"/> when they exist.
/// </summary>
public sealed class DialogContent : Component
{
    /// <summary>Close when the user clicks the backdrop (outside the dialog's box). Default true.</summary>
    public Prop<bool> CloseOnBackdrop { get; set; } = true;

    /// <summary>
    /// Let the browser focus the first focusable element on open (the default, or the element with
    /// <c>autofocus</c>). False focuses the dialog itself instead.
    /// </summary>
    public bool AutoFocus { get; set; } = true;

    public Slot? ChildContent { get; set; }

    protected override Node Build() =>
        DialogParts.Content(Use(DialogState.Context), CloseOnBackdrop, AutoFocus, Attributes, ChildContent);
}

/// <summary>The dialog's heading (<c>h2</c>); the content's <c>aria-labelledby</c> points at it.</summary>
public sealed class DialogTitle : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Title(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>The dialog's description (<c>p</c>); the content's <c>aria-describedby</c> points at it.</summary>
public sealed class DialogDescription : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Description(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>A button that closes the <see cref="Dialog"/>.</summary>
public sealed class DialogClose : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Close(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>What the parts of <see cref="Dialog"/> and <see cref="AlertDialog"/> share. Internal: callers talk to the components only.</summary>
internal sealed class DialogState
{
    public static readonly Context<DialogState> Context = new("NetWasm.UI.Primitives.Dialog");

    private readonly Action<bool>? onChange;

    public DialogState(string id, Signal<bool> open, Action<bool>? onChange, bool alert)
    {
        this.onChange = onChange;
        Open = open;
        Alert = alert;
        ContentId = id + "-content";
        TitleId = id + "-title";
        DescriptionId = id + "-description";
    }

    public Signal<bool> Open { get; }

    /// <summary>An alert dialog: <c>role="alertdialog"</c>, no backdrop close, focus starts on the cancel button.</summary>
    public bool Alert { get; }

    public string ContentId { get; }

    public string TitleId { get; }

    public string DescriptionId { get; }

    /// <summary>How many titles and descriptions are built, so the content refers only to ones that exist.</summary>
    public Signal<int> Titles { get; } = new(0);

    public Signal<int> Descriptions { get; } = new(0);

    /// <summary>The alert dialog's cancel button, focused when it opens.</summary>
    public Element? InitialFocus { get; set; }

    /// <summary>The trigger that opened the dialog, focused again when it closes.</summary>
    public Element? ReturnFocus { get; set; }

    public string State() => Open.Value ? "open" : "closed";

    /// <summary>A change the user made: updates the state and reports it.</summary>
    public void Set(bool open)
    {
        if (Open.Value != open)
        {
            Open.Value = open;
            onChange?.Invoke(open);
        }
    }
}

/// <summary>The markup and behaviour of the dialog parts, shared by <see cref="Dialog"/> and <see cref="AlertDialog"/>.</summary>
internal static class DialogParts
{
    public static Node Root(DialogState state, Content[] attributes, Slot? childContent)
    {
        Provide(DialogState.Context, state);
        return Div(
            Style("display:contents"),
            Attr("data-state", state.State),
            Splat(attributes),
            childContent is null ? Spread() : childContent);
    }

    public static Node Trigger(DialogState state, Content[] attributes, Slot? childContent)
    {
        // The browser returns focus to the element focused before showModal(), but Safari doesn't focus a
        // clicked button, so the trigger that opened the dialog takes focus back itself.
        Element trigger = null!;
        trigger = Button(
            Type("button"),
            Attr("aria-haspopup", "dialog"),
            Attr("aria-expanded", () => state.Open.Value ? "true" : "false"),
            Attr("aria-controls", state.ContentId),
            Attr("data-state", state.State),
            Splat(attributes),
            OnClick(() =>
            {
                state.ReturnFocus = trigger;
                state.Set(true);
            }),
            childContent is null ? Spread() : childContent);
        OnCleanup(() =>
        {
            if (state.ReturnFocus == trigger)
            {
                state.ReturnFocus = null;
            }
        });
        return trigger;
    }

    public static Node Content(DialogState state, Prop<bool> closeOnBackdrop, bool autoFocus, Content[] attributes, Slot? childContent)
    {
        // A click closes the dialog only when the press also started on the backdrop, so selecting text and
        // releasing the mouse outside the box does not.
        var pressedBackdrop = false;

        // Our close() calls minus the close events that arrived. The browser sends the event in a later task, when the
        // dialog may be open again, so an event is a close by the browser only when no call of ours accounts for it.
        var pendingCloses = 0;

        // On the dismiss-layer stack while open, and the layer its content (a Tooltip) nests in. The browser closes
        // a modal dialog on Escape (the cancel below), so the layer only marks its place.
        DismissLayer.Context.Provide(DismissLayer.Register(() => state.Open.Value, () => state.Set(false), closedByBrowser: true));
        Element dialog = null!;
        bool OnBackdrop(DomEvent e)
        {
            if (state.Alert || !closeOnBackdrop.Value || !e.IsTarget(dialog))
            {
                return false;
            }

            // The backdrop belongs to the dialog element, so tell it from the dialog's own padding by position.
            var box = dialog.GetRect();
            return e.ClientX < box.Left || e.ClientX > box.Right || e.ClientY < box.Top || e.ClientY > box.Bottom;
        }

        dialog = El("dialog",
            Id(state.ContentId),
            state.Alert ? Attr("role", "alertdialog") : Spread(),
            Attr("aria-modal", "true"),
            Attr("aria-labelledby", () => state.Titles.Value > 0 ? state.TitleId : null),
            Attr("aria-describedby", () => state.Descriptions.Value > 0 ? state.DescriptionId : null),
            autoFocus ? Spread() : Attr("tabindex", "-1"),
            Attr("data-state", state.State),
            Splat(attributes),

            // Escape: keep the dialog open until the state says closed, so data-state="closed" is set first
            // and a CSS exit transition can run. A cancel the browser does not let us stop (Chrome, after
            // repeated Escapes) and form method="dialog" still close it; the close event syncs the state then. The
            // effect below calls close() for that too: it does nothing on a closed dialog, and evens out the count.
            // An Escape a layer above the dialog already used (a tooltip, a combobox list) leaves it open.
            On("cancel", () =>
            {
                if (!DismissLayer.TakeEscape())
                {
                    state.Set(false);
                }
            }, ListenerFlags.PreventDefault),
            On("close", () =>
            {
                if (--pendingCloses < 0)
                {
                    state.Set(false);
                }
            }),
            On("pointerdown", e => pressedBackdrop = OnBackdrop(e)),
            OnClick(e =>
            {
                var close = pressedBackdrop && OnBackdrop(e);
                pressedBackdrop = false;
                if (close)
                {
                    state.Set(false);
                }
            }),
            childContent is null ? Spread() : childContent);

        // showModal() needs the dialog in the document, so wait for the first flush. The data-state attribute
        // effect above was created first, so it updates before the dialog closes.
        var mounted = new Signal<bool>(false);
        var shown = false;
        OnMount(() => mounted.Value = true);
        new Effect(() =>
        {
            var open = state.Open.Value;
            if (!mounted.Value || open == shown)
            {
                return;
            }

            shown = open;
            if (!open)
            {
                var back = state.ReturnFocus;
                state.ReturnFocus = null;
                pendingCloses++;
                dialog.Close();
                back?.Focus();
                return;
            }

            dialog.ShowModal();
            if (state.InitialFocus is { } first)
            {
                first.Focus();
            }
            else if (!autoFocus)
            {
                dialog.Focus();
            }
        });

        return dialog;
    }

    public static Node Title(DialogState state, Content[] attributes, Slot? childContent)
    {
        Register(state.Titles);
        return H2(Id(state.TitleId), Splat(attributes), childContent is null ? Spread() : childContent);
    }

    public static Node Description(DialogState state, Content[] attributes, Slot? childContent)
    {
        Register(state.Descriptions);
        return P(Id(state.DescriptionId), Splat(attributes), childContent is null ? Spread() : childContent);
    }

    public static Element Close(DialogState state, Content[] attributes, Slot? childContent) =>
        Button(
            Type("button"),
            Splat(attributes),
            OnClick(() => state.Set(false)),
            childContent is null ? Spread() : childContent);

    private static void Register(Signal<int> count)
    {
        count.Value = count.Peek() + 1;
        OnCleanup(() => count.Value = count.Peek() - 1);
    }
}
