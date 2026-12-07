using System;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound popover: a non-modal panel anchored to its trigger,
/// <c>&lt;Popover&gt;&lt;PopoverTrigger&gt;…&lt;/PopoverTrigger&gt;&lt;PopoverContent&gt;…&lt;/PopoverContent&gt;&lt;/Popover&gt;</c>.
/// Headless: it renders the structure, ARIA and <c>data-state</c>, and leaves the looks to the app or a design system.
/// </summary>
/// <remarks>
/// <para>The content is a native <c>popover="auto"</c> element: the browser puts it in the top layer (above
/// <c>overflow</c> and <c>z-index</c>, so no portal), closes it on Escape and on a click outside, and keeps nested
/// popovers open together. Positioning is C#: the panel is placed next to the trigger, flips to the other side when
/// there is no room, shifts to stay in the viewport, and follows scrolling and resizing.</para>
/// <para>Uncontrolled, it keeps its own state, starting from <see cref="DefaultOpen"/>. Controlled, the caller
/// passes <see cref="Open"/> (in a template, <c>@bind-Open</c>) and owns the state. Either way
/// <see cref="OnOpenChange"/> reports a change the user made, including Escape and a click outside.</para>
/// </remarks>
public sealed class Popover : Component
{
    /// <summary>The open state, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the popover.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = new PopoverState(UseId("popover"), Open ?? new Signal<bool>(DefaultOpen), OnOpenChange);
        Provide(PopoverState.Context, state);

        // display:contents: the root only carries the state and the caller's attributes, not a box of its own.
        return Div(
            Attr("data-state", state.DataState),
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>The button that opens and closes the <see cref="PopoverContent"/>, and the anchor it is placed next to.</summary>
public sealed class PopoverTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(PopoverState.Context);
        var trigger = Button(
            Type("button"),

            // popovertarget tells the browser this button belongs to the panel: a click on it is not a click outside,
            // and assistive technology learns the relation. The click handler cancels the native toggle, so C# decides.
            Attr("popovertarget", state.ContentId),
            Attr("aria-haspopup", "dialog"),
            Attr("aria-expanded", () => state.Open.Value ? "true" : "false"),
            Attr("aria-controls", state.ContentId),
            Attr("data-state", state.DataState),
            Splat(Attributes),
            On("click", () => state.SetOpen(!state.Open.Peek()), ListenerFlags.PreventDefault),
            ChildContent is null ? Spread() : ChildContent);
        state.Trigger = trigger;
        OnCleanup(() =>
        {
            if (state.Trigger == trigger)
            {
                state.Trigger = null;
            }
        });
        return trigger;
    }
}

/// <summary>
/// The panel (<c>role="dialog"</c>, non-modal). Placed next to the <see cref="PopoverTrigger"/> on
/// <see cref="Side"/>, with <c>data-side</c> and <c>data-align</c> telling where it ended up, and the CSS variables
/// <c>--nwui-anchor-width</c>, <c>--nwui-anchor-height</c>, <c>--nwui-available-width</c> and
/// <c>--nwui-available-height</c> for sizing it (for example <c>max-height: var(--nwui-available-height)</c>).
/// </summary>
/// <remarks>
/// Give it an accessible name with <c>aria-label</c> or <c>aria-labelledby</c>. Focus moves into it when it opens
/// (see <see cref="AutoFocus"/>) and back to the trigger when it closes with focus inside. Its <c>id</c> is generated,
/// so the trigger can point at it; select it by a class or <c>data-*</c> attribute instead.
/// </remarks>
public sealed class PopoverContent : Component
{
    /// <summary>The side of the trigger to place the panel on: <c>top</c>, <c>right</c>, <c>bottom</c> (default) or <c>left</c>.</summary>
    public string Side { get; set; } = "bottom";

    /// <summary>
    /// How to line the panel up with the trigger along that side: <c>start</c> (left or top edges), <c>center</c>
    /// (default) or <c>end</c> (right or bottom edges).
    /// </summary>
    public string Align { get; set; } = "center";

    /// <summary>The gap between the trigger and the panel, in pixels.</summary>
    public double SideOffset { get; set; }

    /// <summary>Moves the panel along the side, in pixels, away from the aligned edge.</summary>
    public double AlignOffset { get; set; }

    /// <summary>The distance to keep from the viewport edges when avoiding collisions, in pixels.</summary>
    public double CollisionPadding { get; set; }

    /// <summary>Flips the panel to the other side and shifts it to stay in the viewport. On by default.</summary>
    public bool AvoidCollisions { get; set; } = true;

    /// <summary>Moves focus to the first tabbable element in the panel (or the panel itself) when it opens. On by default.</summary>
    public bool AutoFocus { get; set; } = true;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(PopoverState.Context);
        var panel = new AnchoredPanel(state.Open, () => state.Trigger)
        {
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
            AlignOffset = AlignOffset,
            CollisionPadding = CollisionPadding,
            AvoidCollisions = AvoidCollisions,
            AutoFocus = AutoFocus,
            OnDismiss = () => state.SetOpen(false),
        };

        return panel.Render(
            new Content[]
            {
                Attr("role", "dialog"),
                Attr("data-state", state.DataState),
                Splat(Attributes),

                // After the caller's attributes: the trigger's popovertarget and aria-controls point at this id.
                Id(state.ContentId),
            },
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>A button that closes the popover it is in.</summary>
public sealed class PopoverClose : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(PopoverState.Context);
        return Button(
            Type("button"),
            Splat(Attributes),
            OnClick(() => state.SetOpen(false)),
            ChildContent is null ? Spread() : ChildContent);
    }
}

internal sealed class PopoverState
{
    public static readonly Context<PopoverState> Context = new("NetWasm.UI.Primitives.Popover");

    private readonly Action<bool>? onOpenChange;

    public PopoverState(string id, Signal<bool> open, Action<bool>? onOpenChange)
    {
        ContentId = id + "-content";
        Open = open;
        this.onOpenChange = onOpenChange;
    }

    public string ContentId { get; }

    public Signal<bool> Open { get; }

    public Element? Trigger { get; set; }

    public string DataState() => Open.Value ? "open" : "closed";

    /// <summary>A change the user made: sets the state and reports it, if it is a change.</summary>
    public void SetOpen(bool value)
    {
        if (Open.Peek() == value)
        {
            return;
        }

        Open.Value = value;
        onOpenChange?.Invoke(value);
    }
}
