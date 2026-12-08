using System;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// Shared delays for the <see cref="Tooltip"/>s inside it. Optional: a tooltip without a provider uses the defaults.
/// After one tooltip has been open, the next one opens at once (no delay) until <see cref="SkipDelayMs"/> after it
/// closed, so moving along a toolbar does not wait on every button.
/// </summary>
public sealed class TooltipProvider : Component
{
    /// <summary>How long the pointer rests on a trigger before its tooltip opens, in milliseconds. 700 by default.</summary>
    public int DelayMs { get; set; } = TooltipProviderState.DefaultDelayMs;

    /// <summary>How long after a tooltip closed the next one still opens without delay, in milliseconds. 300 by default.</summary>
    public int SkipDelayMs { get; set; } = TooltipProviderState.DefaultSkipDelayMs;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        Provide(TooltipProviderState.Context, new TooltipProviderState(DelayMs, SkipDelayMs));
        return Div(
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The root of a compound tooltip: a short description of its trigger, shown on hover and keyboard focus,
/// <c>&lt;Tooltip&gt;&lt;TooltipTrigger&gt;…&lt;/TooltipTrigger&gt;&lt;TooltipContent&gt;…&lt;/TooltipContent&gt;&lt;/Tooltip&gt;</c>.
/// Headless: it renders the structure, ARIA and <c>data-state</c>, and leaves the looks to the app or a design system.
/// </summary>
/// <remarks>
/// <para>It opens after a delay when a mouse or pen rests on the trigger (never on touch), and at once when the trigger
/// gets focus from the keyboard. It closes when the pointer leaves the trigger, unless it moves into the content (so the
/// text can be hovered and read, WCAG 1.4.13), on blur, on a click on the trigger and on Escape.</para>
/// <para>A tooltip never takes focus and holds no interactive content: for links, buttons or anything to tab to, use a
/// <see cref="Popover"/>.</para>
/// <para>Uncontrolled, it keeps its own state, starting from <see cref="DefaultOpen"/>. Controlled, the caller
/// passes <see cref="Open"/> (in a template, <c>@bind-Open</c>) and owns the state. Either way
/// <see cref="OnOpenChange"/> reports a change the user made.</para>
/// </remarks>
public sealed class Tooltip : Component
{
    /// <summary>The open state, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the tooltip.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    /// <summary>The hover delay for this tooltip, in milliseconds. Null (default) uses the <see cref="TooltipProvider"/>'s.</summary>
    public int? DelayMs { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var provider = Use(TooltipProviderState.Context)
            ?? new TooltipProviderState(TooltipProviderState.DefaultDelayMs, TooltipProviderState.DefaultSkipDelayMs);
        var state = new TooltipState(UseId("tooltip"), Open ?? new Signal<bool>(DefaultOpen), OnOpenChange, provider, DelayMs ?? provider.DelayMs);
        Provide(TooltipState.Context, state);

        // Escape is routed by the dismiss-layer stack: the content registers the tooltip as a layer while it is open.
        _ = new Effect(() =>
        {
            if (!state.Open.Value)
            {
                state.Closed();
            }
        });
        OnCleanup(state.Dispose);

        // display:contents: the root only carries the state and the caller's attributes, not a box of its own.
        return Div(
            Attr("data-state", state.DataState),
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The button the tooltip describes, and the anchor it is placed next to. While the tooltip is open it points at the
/// content with <c>aria-describedby</c>. Give an icon-only trigger an <c>aria-label</c>: the tooltip describes it, it
/// does not name it.
/// </summary>
public sealed class TooltipTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(TooltipState.Context);
        var trigger = Button(
            Type("button"),
            Attr("aria-describedby", () => state.Open.Value ? state.ContentId : null),
            Attr("data-state", state.DataState),
            Splat(Attributes),
            On("pointerenter", e =>
            {
                // Hover is a mouse or pen thing; on touch the press would also be the click.
                if (e.PointerType is "mouse" or "pen")
                {
                    state.PointerEnter();
                }
            }),
            On("pointerleave", state.PointerLeave),
            On("pointerdown", state.PointerDown),
            On("focusin", state.FocusIn),
            On("focusout", state.FocusOut),
            On("click", () => state.SetOpen(false)),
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
/// The tooltip text (<c>role="tooltip"</c>), in the top layer as a <c>popover="manual"</c> element (<c>popover="auto"</c>,
/// nested, when it opens inside an open Dialog, Popover, Menu or Select, so Escape closes only the tooltip; moved out of a
/// Popover, Menu or Select with a Portal, it stays <c>manual</c>, so it does not close them). Placed next to the
/// <see cref="TooltipTrigger"/> on <see cref="Side"/>, with <c>data-side</c> and <c>data-align</c> telling where it
/// ended up and <c>data-state</c> telling how it opened: <c>delayed-open</c> (after the hover delay),
/// <c>instant-open</c> (focus, the skip window, or set by the app) or <c>closed</c>.
/// </summary>
/// <remarks>
/// Keep it to text: it never takes focus. Its <c>id</c> is generated, so the trigger can point at it; select it by a
/// class or <c>data-*</c> attribute instead.
/// </remarks>
public sealed class TooltipContent : Component
{
    /// <summary>The side of the trigger to place the tooltip on: <c>top</c> (default), <c>right</c>, <c>bottom</c> or <c>left</c>.</summary>
    public string Side { get; set; } = "top";

    /// <summary>
    /// How to line the tooltip up with the trigger along that side: <c>start</c> (left or top edges), <c>center</c>
    /// (default) or <c>end</c> (right or bottom edges).
    /// </summary>
    public string Align { get; set; } = "center";

    /// <summary>The gap between the trigger and the tooltip, in pixels.</summary>
    public double SideOffset { get; set; }

    /// <summary>Moves the tooltip along the side, in pixels, away from the aligned edge.</summary>
    public double AlignOffset { get; set; }

    /// <summary>The distance to keep from the viewport edges when avoiding collisions, in pixels.</summary>
    public double CollisionPadding { get; set; }

    /// <summary>Flips the tooltip to the other side and shifts it to stay in the viewport. On by default.</summary>
    public bool AvoidCollisions { get; set; } = true;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(TooltipState.Context);

        // manual, not hint: popover="hint" is not in every browser of the floor yet, and the tooltip closes itself on
        // Escape through the dismiss-layer stack. Inside a Dialog, Popover, Menu or Select that is the top layer as it
        // opens, it opens as popover="auto" nested in it instead, so the browser's Escape closes only the tooltip (in a
        // popover only as its DOM descendant, see AnchoredPanel.NestIn).
        var panel = new AnchoredPanel(state.Open, () => state.Trigger)
        {
            Mode = "manual",
            NestIn = Use(DismissLayer.Context),
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
            AlignOffset = AlignOffset,
            CollisionPadding = CollisionPadding,
            AvoidCollisions = AvoidCollisions,
            AutoFocus = false,
            RestoreFocus = false,
            OnDismiss = () => state.SetOpen(false),
        };

        return panel.Render(
            new Content[]
            {
                Attr("role", "tooltip"),
                Attr("data-state", state.DataState),
                Splat(Attributes),

                // Hoverable: moving from the trigger into the content keeps it open.
                On("pointerenter", state.CancelClose),
                On("pointerleave", state.PointerLeave),

                // After the caller's attributes: the trigger's aria-describedby points at this id.
                Id(state.ContentId),
            },
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>The delays shared by the tooltips under one <see cref="TooltipProvider"/>, and which of them is open.</summary>
internal sealed class TooltipProviderState
{
    public const int DefaultDelayMs = 700;
    public const int DefaultSkipDelayMs = 300;

    public static readonly Context<TooltipProviderState?> Context = new("NetWasm.UI.Primitives.TooltipProvider", null);

    private TooltipState? current;
    private TooltipState? skipOwner;
    private IDisposable? skipTimer;

    public TooltipProviderState(int delayMs, int skipDelayMs)
    {
        DelayMs = delayMs;
        SkipDelayMs = skipDelayMs;
    }

    public int DelayMs { get; }

    public int SkipDelayMs { get; }

    /// <summary>True while a tooltip is open and for <see cref="SkipDelayMs"/> after it closed: the next one opens at once.</summary>
    public bool Instant { get; private set; }

    public void Opened(TooltipState tooltip)
    {
        // One tooltip at a time: hovering the next one closes the last.
        if (current is { } previous && previous != tooltip)
        {
            previous.SetOpen(false);
        }

        current = tooltip;
        StopSkip();
        Instant = true;
    }

    public void Closed(TooltipState tooltip)
    {
        if (current != tooltip)
        {
            return;
        }

        current = null;
        StopSkip();
        skipOwner = tooltip;
        skipTimer = After(SkipDelayMs, () =>
        {
            skipTimer = null;
            skipOwner = null;
            Instant = false;
        });
    }

    /// <summary>The tooltip is gone: a timer it started would be skipped, so end its skip window now.</summary>
    public void Remove(TooltipState tooltip)
    {
        if (current == tooltip)
        {
            current = null;
            Instant = false;
        }

        if (skipOwner == tooltip)
        {
            StopSkip();
            Instant = false;
        }
    }

    private void StopSkip()
    {
        skipTimer?.Dispose();
        skipTimer = null;
        skipOwner = null;
    }
}

internal sealed class TooltipState
{
    public static readonly Context<TooltipState> Context = new("NetWasm.UI.Primitives.Tooltip");

    /// <summary>How long the tooltip stays open after the pointer left the trigger, to let it move into the content.</summary>
    internal const int CloseGraceMs = 100;

    private readonly Action<bool>? onOpenChange;
    private readonly TooltipProviderState provider;
    private readonly int delayMs;
    private bool delayed;
    private bool pointerDown;
    private IDisposable? openTimer;
    private IDisposable? closeTimer;
    private IDisposable? keyListener;

    public TooltipState(string id, Signal<bool> open, Action<bool>? onOpenChange, TooltipProviderState provider, int delayMs)
    {
        ContentId = id + "-content";
        Open = open;
        this.onOpenChange = onOpenChange;
        this.provider = provider;
        this.delayMs = delayMs;
    }

    public string ContentId { get; }

    public Signal<bool> Open { get; }

    public Element? Trigger { get; set; }

    public string DataState() => Open.Value ? (delayed ? "delayed-open" : "instant-open") : "closed";

    /// <summary>A change the user made: sets the state and reports it, if it is a change.</summary>
    public void SetOpen(bool value)
    {
        CancelOpen();
        CancelClose();
        if (Open.Peek() == value)
        {
            return;
        }

        if (value)
        {
            provider.Opened(this);
        }

        Open.Value = value;
        onOpenChange?.Invoke(value);
    }

    public void PointerEnter()
    {
        CancelClose();
        if (Open.Peek() || openTimer is not null)
        {
            return;
        }

        if (provider.Instant)
        {
            Show(false);
            return;
        }

        openTimer = After(delayMs, () =>
        {
            openTimer = null;
            Show(true);
        });
    }

    public void PointerLeave()
    {
        CancelOpen();
        if (Open.Peek() && closeTimer is null)
        {
            closeTimer = After(CloseGraceMs, () =>
            {
                closeTimer = null;
                SetOpen(false);
            });
        }
    }

    // Focus that follows a press on the trigger (a click or a tap) is not keyboard focus, so it does not open the
    // tooltip: the same rule as :focus-visible for a button, without asking the browser. The next key press (Tab back
    // to the trigger) or the trigger losing focus ends it.
    public void PointerDown()
    {
        pointerDown = true;
        keyListener ??= OnDocument("keydown", _ => EndPointerDown(), ListenerFlags.Capture);
    }

    public void FocusIn()
    {
        if (!pointerDown)
        {
            Show(false);
        }
    }

    public void FocusOut()
    {
        EndPointerDown();
        SetOpen(false);
    }

    public void CancelClose()
    {
        closeTimer?.Dispose();
        closeTimer = null;
    }

    /// <summary>
    /// Called by the root's effect whenever the state is closed, by the user or by the app. The skip timer it starts
    /// belongs to that effect run: the next opening ends it anyway.
    /// </summary>
    public void Closed()
    {
        delayed = false;
        CancelClose();
        provider.Closed(this);
    }

    public void Dispose()
    {
        CancelOpen();
        CancelClose();
        EndPointerDown();
        provider.Remove(this);
    }

    private void Show(bool afterDelay)
    {
        if (Open.Peek())
        {
            return;
        }

        delayed = afterDelay;
        SetOpen(true);
    }

    private void CancelOpen()
    {
        openTimer?.Dispose();
        openTimer = null;
    }

    private void EndPointerDown()
    {
        pointerDown = false;
        keyListener?.Dispose();
        keyListener = null;
    }
}
