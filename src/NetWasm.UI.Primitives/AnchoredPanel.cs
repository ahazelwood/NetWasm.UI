using System;
using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// A panel in the top layer, positioned next to an anchor element: the shared part of Popover and, next, Menu,
/// Select and Tooltip. Internal: components configure it and pass their own ARIA and content.
/// </summary>
/// <remarks>
/// <para>It renders a <c>popover</c> element in place (the top layer escapes <c>overflow</c> and stacking contexts,
/// so no portal is needed, and DOM nesting makes nested popovers stay open together). <see cref="Open"/> drives it:
/// after the DOM is applied it calls <c>showPopover()</c>, measures the anchor and the panel, places the panel with
/// <see cref="Placement"/> and moves focus in. The first read flushes <c>showPopover()</c>, so the panel is measured
/// after it is shown and positioned before the browser paints, in the same task: it never shows at the wrong place.</para>
/// <para>While open it follows window resizes, scrolling (any scroll container, through a capture listener) and
/// size changes of the panel and the anchor. When the browser closes it (light dismiss, Escape, a parent popover
/// closing) <see cref="OnDismiss"/> lets the owner write its state back, and focus goes back to the anchor if it was
/// inside.</para>
/// <para>Every panel registers a <see cref="DismissLayer"/> while open, so Escape closes only the topmost overlay. For
/// a tooltip: <see cref="Mode"/> <c>"manual"</c> (no light dismiss; Escape comes from the layer stack) or <c>"hint"</c>,
/// and <see cref="AutoFocus"/> and <see cref="RestoreFocus"/> off. With <see cref="NestIn"/> a manual panel opened
/// inside the topmost browser-closed layer (a dialog or <c>auto</c> popover) is shown as <c>auto</c> instead, nested
/// in that layer, so the browser's Escape closes only it. In a popover layer only as its DOM descendant: shown as <c>auto</c>
/// elsewhere (moved out with a Portal), it would make the browser close that popover, so it stays <c>manual</c>.</para>
/// </remarks>
internal sealed class AnchoredPanel
{
    private const string BaseStyle = "position:fixed;inset:auto;margin:0;top:0;left:0";

    private readonly Signal<string> style = new(BaseStyle);
    private bool shown;
    private bool focusInside;

    public AnchoredPanel(Signal<bool> open, Func<Element?> anchor)
    {
        Open = open;
        Anchor = anchor;
    }

    /// <summary>Shows the panel while true.</summary>
    public Signal<bool> Open { get; }

    /// <summary>The element to place the panel next to, and to give focus back to. Read on each positioning.</summary>
    public Func<Element?> Anchor { get; }

    /// <summary>The <c>popover</c> attribute: <c>auto</c> (light dismiss, Escape, one stack), <c>manual</c> or <c>hint</c>.</summary>
    public string Mode { get; set; } = "auto";

    public string Side { get; set; } = "bottom";

    public string Align { get; set; } = "center";

    public double SideOffset { get; set; }

    public double AlignOffset { get; set; }

    public double CollisionPadding { get; set; }

    public bool AvoidCollisions { get; set; } = true;

    /// <summary>Moves focus to the first tabbable element in the panel (or the panel) when it opens.</summary>
    public bool AutoFocus { get; set; } = true;

    /// <summary>Gives focus back to the anchor when the panel closes with focus inside it.</summary>
    public bool RestoreFocus { get; set; } = true;

    /// <summary>Called when the browser closed the panel while <see cref="Open"/> was still true (light dismiss, Escape).</summary>
    public Action? OnDismiss { get; set; }

    /// <summary>
    /// Closes the panel when it is the top <see cref="DismissLayer"/> and the stack routes Escape to it, instead of the
    /// browser. Defaults to <see cref="OnDismiss"/>.
    /// </summary>
    public Action? OnEscape { get; set; }

    /// <summary>
    /// A layer to nest a <c>"manual"</c> panel in: when that layer is the top one as the panel opens, and the browser
    /// closes it on Escape, the panel opens as <c>popover="auto"</c> instead, so Escape closes only the panel. When that layer
    /// is a popover, only if the panel is inside it in the DOM (see <see cref="DismissLayer.PopoverElement"/>).
    /// </summary>
    public DismissLayer? NestIn { get; set; }

    /// <summary>The panel's place on the dismiss-layer stack, once <see cref="Render"/> has built it.</summary>
    public DismissLayer? Layer { get; private set; }

    /// <summary>Called after the panel opened and was positioned, where layout can be read (scroll an option into view).</summary>
    public Action? OnShown { get; set; }

    /// <summary>The side the panel is on after collision handling; also rendered as <c>data-side</c>.</summary>
    public Signal<string> ActualSide { get; } = new("bottom");

    /// <summary>The alignment after collision handling; also rendered as <c>data-align</c>.</summary>
    public Signal<string> ActualAlign { get; } = new("center");

    /// <summary>The panel element, once <see cref="Render"/> has built it.</summary>
    public Element? Element { get; private set; }

    /// <summary>
    /// Builds the panel. Call it once while building the owning component: its effect and listeners belong to that
    /// component.
    /// </summary>
    /// <param name="attributes">The owner's attributes and listeners (ARIA, <c>data-state</c>, a <c>Splat</c> of the
    /// caller's attributes). Their <c>class</c> and <c>style</c> are joined after the panel's position.</param>
    /// <param name="children">The panel's content.</param>
    public Element Render(Content[] attributes, params Content[] children)
    {
        ActualSide.Value = Placement.NormalizeSide(Side);
        ActualAlign.Value = Placement.NormalizeAlign(Align);
        var open = Open;
        var mode = new Signal<string>(Mode);
        var layer = DismissLayer.Register(() => open.Value, () => (OnEscape ?? OnDismiss)?.Invoke(), Mode == "auto");
        Layer = layer;
        DismissLayer.Context.Provide(layer);
        var disposed = false;
        OnCleanup(() => disposed = true);

        Element panel = null!;
        panel = Div(
            Attr("popover", () => mode.Value),
            AutoFocus ? (Content)Attr("tabindex", "-1") : Spread(),
            Attr("data-side", () => ActualSide.Value),
            Attr("data-align", () => ActualAlign.Value),
            On("beforetoggle", OnBeforeToggle),
            On("focusin", () => focusInside = true),
            On("focusout", e =>
            {
                if (!e.RelatedInside)
                {
                    focusInside = false;
                }
            }),

            // The position comes first in the style, so the owner's style is joined after it.
            Splat(new Content[] { Style(() => style.Value), Splat(attributes) }),
            Spread(children));
        Element = panel;
        layer.PopoverElement = Mode == "auto" ? panel : null;

        // Picks the popover mode while hidden (changing the attribute of a shown popover hides it). True when it changed.
        bool SetNested(bool nested)
        {
            var next = nested ? "auto" : Mode;
            layer.ClosedByBrowser = nested || Mode == "auto";
            layer.PopoverElement = layer.ClosedByBrowser ? panel : null;
            if (mode.Peek() == next)
            {
                return false;
            }

            mode.Value = next;
            return true;
        }

        void Show()
        {
            if (disposed || !open.Peek())
            {
                return;
            }

            if (!shown)
            {
                shown = true;
                panel.ShowPopover();
            }

            Position();
            if (AutoFocus)
            {
                panel.FocusFirst();
            }

            OnShown?.Invoke();
        }

        _ = new Effect(() =>
        {
            if (!open.Value)
            {
                if (shown)
                {
                    shown = false;
                    panel.HidePopover();
                }

                return;
            }

            // In an open popover layer, nesting also needs the panel to be its DOM descendant, a read that waits for
            // OnMount: a nested auto popover elsewhere (moved out with a Portal) would make the browser close it.
            DismissLayer? checkInside = null;
            if (!shown && NestIn is { } outer)
            {
                var nested = outer.ClosedByBrowser && outer.IsTopExcept(layer);
                if (nested && outer.PopoverElement is not null)
                {
                    checkInside = outer;
                }
                else
                {
                    SetNested(nested);
                }
            }

            // After the DOM is applied: showPopover needs a connected element, and reads are allowed there.
            OnMount(() =>
            {
                if (disposed || !open.Peek())
                {
                    return;
                }

                // A changed mode is applied with this callback's writes, before the next callback shows the panel.
                if (!shown && checkInside?.PopoverElement is { } outerPanel && SetNested(outerPanel.Contains(panel)))
                {
                    OnMount(Show);
                    return;
                }

                Show();
            });

            // Owned by this effect run, so they exist only while the panel is open.
            OnWindow("resize", _ => Position(), ListenerFlags.Passive);
            OnWindow("scroll", _ => Position(), ListenerFlags.Capture | ListenerFlags.Passive);
            OnResize(panel, _ => Position());
            if (Anchor() is { } anchor)
            {
                OnResize(anchor, _ => Position());
            }
        });

        return panel;
    }

    /// <summary>Measures the anchor and the panel and moves the panel. Call it from an event handler or OnMount.</summary>
    public void Position()
    {
        if (!shown || Element is not { } panel || Anchor() is not { } anchor)
        {
            return;
        }

        var a = anchor.GetRect();
        var p = panel.GetRect();
        var r = Placement.Compute(a, p.Width, p.Height, Viewport(), Side, Align, SideOffset, AlignOffset, CollisionPadding, AvoidCollisions);
        style.Value = "position:fixed;inset:auto;margin:0;top:" + Px(r.Y) + ";left:" + Px(r.X)
            + ";--nwui-anchor-width:" + Px(a.Width) + ";--nwui-anchor-height:" + Px(a.Height)
            + ";--nwui-available-width:" + Px(r.AvailableWidth) + ";--nwui-available-height:" + Px(r.AvailableHeight);
        ActualSide.Value = r.Side;
        ActualAlign.Value = r.Align;
    }

    private void OnBeforeToggle(DomEvent e)
    {
        // A nested popover's own toggle (beforetoggle does not bubble in browsers; the test renderer bubbles everything).
        if (Element is { } self && !e.IsTarget(self))
        {
            return;
        }

        if (e.NewState != "closed")
        {
            shown = true;
            return;
        }

        shown = false;

        // Back at the origin with no size limits, so the next opening measures the panel's natural size.
        style.Value = BaseStyle;
        if (focusInside && RestoreFocus)
        {
            Anchor()?.Focus();
        }

        focusInside = false;
        if (Open.Peek())
        {
            OnDismiss?.Invoke();
        }
    }

    private static string Px(double value) => ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture) + "px";
}
