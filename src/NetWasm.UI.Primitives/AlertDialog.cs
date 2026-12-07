using System;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound alert dialog (the WAI-ARIA alertdialog pattern): a modal <see cref="Dialog"/> that asks
/// the user to confirm or cancel, so a click on the backdrop does not dismiss it (Escape still cancels) and focus
/// starts on <see cref="AlertDialogCancel"/>, the safe choice.
/// <c>&lt;AlertDialog&gt;&lt;AlertDialogTrigger&gt;…&lt;/AlertDialogTrigger&gt;&lt;AlertDialogContent&gt;&lt;AlertDialogTitle&gt;…&lt;/AlertDialogTitle&gt;&lt;AlertDialogDescription&gt;…&lt;/AlertDialogDescription&gt;&lt;AlertDialogCancel&gt;…&lt;/AlertDialogCancel&gt;&lt;AlertDialogAction @onclick="…"&gt;…&lt;/AlertDialogAction&gt;&lt;/AlertDialogContent&gt;&lt;/AlertDialog&gt;</c>.
/// </summary>
/// <remarks>Controlled and uncontrolled like <see cref="Dialog"/>; <see cref="OnOpenChange"/> reports only changes the user made.</remarks>
public sealed class AlertDialog : Component
{
    /// <summary>The open state, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the dialog.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build() =>
        DialogParts.Root(new DialogState(UseId("alertdialog"), Open ?? new Signal<bool>(DefaultOpen), OnOpenChange, alert: true), Attributes, ChildContent);
}

/// <summary>The button that opens the <see cref="AlertDialog"/>.</summary>
public sealed class AlertDialogTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Trigger(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>The <c>&lt;dialog role="alertdialog"&gt;</c>, shown with <c>showModal()</c> while the <see cref="AlertDialog"/> is open.</summary>
public sealed class AlertDialogContent : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() =>
        DialogParts.Content(Use(DialogState.Context), false, autoFocus: true, Attributes, ChildContent);
}

/// <summary>The alert dialog's heading (<c>h2</c>); the content's <c>aria-labelledby</c> points at it.</summary>
public sealed class AlertDialogTitle : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Title(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>The alert dialog's description (<c>p</c>); the content's <c>aria-describedby</c> points at it.</summary>
public sealed class AlertDialogDescription : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Description(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>The button that confirms: put the work in its <c>@onclick</c>; it then closes the dialog.</summary>
public sealed class AlertDialogAction : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => DialogParts.Close(Use(DialogState.Context), Attributes, ChildContent);
}

/// <summary>The button that cancels and closes the dialog. It has the focus when the dialog opens.</summary>
public sealed class AlertDialogCancel : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(DialogState.Context);
        var button = DialogParts.Close(state, Attributes, ChildContent);
        state.InitialFocus = button;
        OnCleanup(() =>
        {
            if (state.InitialFocus == button)
            {
                state.InitialFocus = null;
            }
        });
        return button;
    }
}
