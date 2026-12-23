using System;
using System.Collections.Generic;
using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound accordion (the WAI-ARIA accordion pattern): a list of disclosures, each a button in a heading
/// that shows and hides a region.
/// <c>&lt;Accordion&gt;&lt;AccordionItem Value="a"&gt;&lt;AccordionTrigger&gt;…&lt;/AccordionTrigger&gt;&lt;AccordionContent&gt;…&lt;/AccordionContent&gt;&lt;/AccordionItem&gt;&lt;/Accordion&gt;</c>.
/// </summary>
/// <remarks>
/// In single mode (the default) at most one item is open: <see cref="Value"/>, <see cref="DefaultValue"/> and
/// <see cref="OnValueChange"/>. With <see cref="Multiple"/>, any number can be open: <see cref="Values"/>,
/// <see cref="DefaultValues"/> and <see cref="OnValuesChange"/>; the single-mode properties are then ignored, and
/// the other way round. Every enabled trigger is in the tab order; the arrow keys, Home and End move the focus
/// between the triggers, skipping disabled ones.
/// </remarks>
public sealed class Accordion : Component
{
    /// <summary>The open item's value (single mode), owned by the caller; null when none is open. Leave it null to let the component keep its own.</summary>
    public Signal<string?>? Value { get; set; }

    /// <summary>The initially open item (single mode) when <see cref="Value"/> is not set. Null opens none.</summary>
    public string? DefaultValue { get; set; }

    /// <summary>Called with the newly open item, or null when the user closes it (single mode).</summary>
    public Action<string?>? OnValueChange { get; set; }

    /// <summary>In single mode, lets the user close the open item. Without it, one item stays open once one is.</summary>
    public bool Collapsible { get; set; }

    /// <summary>Lets several items be open at once, through <see cref="Values"/> instead of <see cref="Value"/>.</summary>
    public bool Multiple { get; set; }

    /// <summary>The open items' values (multiple mode), owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<IReadOnlyList<string>>? Values { get; set; }

    /// <summary>The initially open items (multiple mode) when <see cref="Values"/> is not set. Null opens none.</summary>
    public IReadOnlyList<string>? DefaultValues { get; set; }

    /// <summary>Called with the open items, in the order they were opened, when the user opens or closes one (multiple mode).</summary>
    public Action<IReadOnlyList<string>>? OnValuesChange { get; set; }

    /// <summary>The level of the heading around each trigger, 1 to 6 (<c>h3</c> by default). Pick the one that fits the page's outline.</summary>
    public int HeadingLevel { get; set; } = 3;

    /// <summary>Disables every item.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>The triggers are stacked (the default) and use ArrowUp/ArrowDown. False lays them out in a row with ArrowLeft/ArrowRight.</summary>
    public bool Vertical { get; set; } = true;

    /// <summary>
    /// The reading direction, <c>"ltr"</c> or <c>"rtl"</c>, rendered as <c>dir</c> on the root. In a horizontal
    /// accordion with <c>"rtl"</c>, ArrowLeft moves to the next trigger and ArrowRight to the previous one.
    /// </summary>
    public Prop<string?> Dir { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var heading = HeadingLevel switch
        {
            1 => "h1",
            2 => "h2",
            3 => "h3",
            4 => "h4",
            5 => "h5",
            6 => "h6",
            _ => throw new ArgumentOutOfRangeException(nameof(HeadingLevel), HeadingLevel, "HeadingLevel must be between 1 and 6."),
        };
        var dir = Dir;
        var disabled = Disabled;
        var state = new AccordionState(
            UseId("accordion"),
            Multiple,
            Value ?? new Signal<string?>(DefaultValue),
            Values ?? new Signal<IReadOnlyList<string>>(DefaultValues ?? Array.Empty<string>()),
            Collapsible,
            heading,
            Vertical,
            () => dir.Value == "rtl",
            () => disabled.Value,
            OnValueChange,
            OnValuesChange);
        Provide(AccordionState.Context, state);
        return Div(
            Attr("data-orientation", state.Orientation),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            Attr("dir", () => dir.Value),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// One section of an <see cref="Accordion"/>: an <see cref="AccordionTrigger"/> and its <see cref="AccordionContent"/>.
/// Must be inside an <see cref="Accordion"/>.
/// </summary>
public sealed class AccordionItem : Component
{
    /// <summary>Identifies the item in <see cref="Accordion.Value"/> and <see cref="Accordion.Values"/>. Used in element ids, so keep it id-safe.</summary>
    public string Value { get; set; } = "";

    /// <summary>Disables the item: its trigger cannot be pressed, and the arrow keys, Home and End skip it.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var accordion = Use(AccordionState.Context);
        var disabled = Disabled;
        var item = new AccordionItemState(accordion, Value, () => accordion.Disabled() || disabled.Value);
        Provide(AccordionItemState.Context, item);
        return Div(
            Attr("data-state", item.State),
            Attr("data-disabled", item.DisabledAttr),
            Attr("data-orientation", accordion.Orientation),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The button that opens and closes its <see cref="AccordionItem"/>, inside a heading of the accordion's
/// <see cref="Accordion.HeadingLevel"/>. The caller's attributes land on the button. Must be inside an <see cref="AccordionItem"/>.
/// </summary>
public sealed class AccordionTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var item = Use(AccordionItemState.Context);
        var accordion = item.Accordion;
        var value = item.Value;

        var button = Button(
            Type("button"),
            Id(accordion.TriggerId(value)),
            Attr("aria-controls", accordion.ContentId(value)),
            Attr("aria-expanded", () => item.IsOpen() ? "true" : "false"),
            Attr("aria-disabled", () => accordion.IsLocked(value) ? "true" : null),
            Attr("data-state", item.State),
            Attr("disabled", item.DisabledAttr),
            Attr("data-disabled", item.DisabledAttr),
            Attr("data-orientation", accordion.Orientation),
            Splat(Attributes),
            OnClick(() =>
            {
                if (!item.Disabled())
                {
                    accordion.Toggle(value);
                }
            }),
            // Only the keys that move between triggers are prevented, so they don't also scroll the page.
            On("keydown", e =>
            {
                // With Ctrl, Alt or Meta the key is the browser's (Alt+ArrowLeft goes back in the history).
                if (e.Ctrl || e.Alt || e.Meta)
                {
                    return;
                }

                accordion.SortByDom();
                var to = RovingFocus.Move(e.Key, accordion.IndexOf(value), accordion.Count, accordion.Vertical, accordion.Rtl, accordion.IsDisabled);
                if (to >= 0)
                {
                    accordion.ElementAt(to).Focus();
                }
            }, ListenerFlags.PreventDefaultKeys, RovingFocus.Keys(accordion.Vertical)),
            ChildContent is null ? Spread() : ChildContent);

        accordion.Register(value, button, item.Disabled);
        OnCleanup(() => accordion.Unregister(value));
        return El(accordion.Heading,
            Attr("data-state", item.State),
            Attr("data-disabled", item.DisabledAttr),
            Attr("data-orientation", accordion.Orientation),
            button);
    }
}

/// <summary>
/// The region that its <see cref="AccordionItem"/> shows and hides; <c>hidden</c> while closed. Must be inside an <see cref="AccordionItem"/>.
/// </summary>
/// <remarks>
/// The content is wrapped in an inner <c>div</c> whose height is published on the region as
/// <c>--nwui-accordion-content-height</c> (in px) whenever it changes, so CSS can animate the region's height
/// between 0 and the content's. The last height is kept while the region is hidden, for a closing animation.
/// Give the inner <c>div</c> the padding (not the region), so the measured height includes it. A region that is
/// open when it mounts has inline <c>transition-duration: 0s; animation-name: none</c> until it is first
/// measured, so it does not animate in on page load.
/// </remarks>
public sealed class AccordionContent : Component
{
    /// <summary>The name of the CSS custom property with the content's height.</summary>
    internal const string HeightProperty = "--nwui-accordion-content-height";

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var item = Use(AccordionItemState.Context);
        var accordion = item.Accordion;
        var value = item.Value;
        var height = new Signal<int>(0);

        // An item that is open when it mounts must not animate in (that would shift the page on load), so
        // transitions and animations are off until its first measurement, as Radix does.
        var mounting = new Signal<bool>(item.IsOpen());

        var inner = Div(ChildContent is null ? Spread() : ChildContent);
        OnResize(inner, rect =>
        {
            var h = (int)Math.Ceiling(rect.Height);
            if (h > 0)
            {
                height.Value = h;   // a hidden region measures 0: keep the last height for a closing animation
                mounting.Value = false;
            }
        });

        var attributes = new Content[(Attributes?.Length ?? 0) + 1];
        attributes[0] = Style(() => height.Value > 0
            ? HeightProperty + ": " + height.Value.ToString(CultureInfo.InvariantCulture) + "px"
            : mounting.Value ? "transition-duration: 0s; animation-name: none" : null);
        Attributes?.CopyTo(attributes, 1);

        return Div(
            Id(accordion.ContentId(value)),
            Attr("role", "region"),
            Attr("aria-labelledby", accordion.TriggerId(value)),
            Attr("data-state", item.State),
            Attr("data-disabled", item.DisabledAttr),
            Attr("data-orientation", accordion.Orientation),
            Attr("hidden", () => item.IsOpen() ? null : ""),
            Splat(attributes),
            inner);
    }
}

/// <summary>What the parts of <see cref="Accordion"/> share. Internal: callers talk to the components only.</summary>
internal sealed class AccordionState
{
    public static readonly Context<AccordionState> Context = new("NetWasm.UI.Primitives.Accordion");

    private readonly string id;
    private readonly bool multiple;
    private readonly Signal<string?> value;
    private readonly Signal<IReadOnlyList<string>> values;
    private readonly bool collapsible;
    private readonly Func<bool> rtl;
    private readonly Action<string?>? onValueChange;
    private readonly Action<IReadOnlyList<string>>? onValuesChange;
    private readonly List<(string Value, Element Element, Func<bool> Disabled)> triggers = new();

    public AccordionState(string id, bool multiple, Signal<string?> value, Signal<IReadOnlyList<string>> values, bool collapsible,
        string heading, bool vertical, Func<bool> rtl, Func<bool> disabled, Action<string?>? onValueChange,
        Action<IReadOnlyList<string>>? onValuesChange)
    {
        this.id = id;
        this.multiple = multiple;
        this.value = value;
        this.values = values;
        this.collapsible = collapsible;
        this.rtl = rtl;
        this.onValueChange = onValueChange;
        this.onValuesChange = onValuesChange;
        Heading = heading;
        Vertical = vertical;
        Orientation = vertical ? "vertical" : "horizontal";
        Disabled = disabled;
        IsDisabled = index => triggers[index].Disabled();
    }

    public string Heading { get; }

    public bool Vertical { get; }

    public string Orientation { get; }

    public bool Rtl => rtl();

    public Func<bool> Disabled { get; }

    /// <summary>For <see cref="RovingFocus.Move(string?, int, int, bool, bool, Func{int, bool}?, bool)"/>.</summary>
    public Func<int, bool> IsDisabled { get; }

    public int Count => triggers.Count;

    public string TriggerId(string item) => id + "-trigger-" + item;

    public string ContentId(string item) => id + "-content-" + item;

    public bool IsOpen(string item)
    {
        if (!multiple)
        {
            return value.Value == item;
        }

        var open = values.Value;
        for (var i = 0; i < open.Count; i++)
        {
            if (open[i] == item)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The open item of a single, non-collapsible accordion: pressing its trigger does nothing.</summary>
    public bool IsLocked(string item) => !multiple && !collapsible && value.Value == item;

    public void Toggle(string item)
    {
        if (!multiple)
        {
            if (value.Value != item)
            {
                value.Value = item;
                onValueChange?.Invoke(item);
            }
            else if (collapsible)
            {
                value.Value = null;
                onValueChange?.Invoke(null);
            }

            return;
        }

        var open = values.Value;
        var next = new List<string>(open.Count + 1);
        var wasOpen = false;
        for (var i = 0; i < open.Count; i++)
        {
            if (open[i] == item)
            {
                wasOpen = true;
            }
            else
            {
                next.Add(open[i]);
            }
        }

        if (!wasOpen)
        {
            next.Add(item);
        }

        IReadOnlyList<string> result = next.ToArray();
        values.Value = result;
        onValuesChange?.Invoke(result);
    }

    public void Register(string item, Element element, Func<bool> disabled) => triggers.Add((item, element, disabled));

    public void Unregister(string item)
    {
        var index = IndexOf(item);
        if (index >= 0)
        {
            triggers.RemoveAt(index);
        }
    }

    /// <summary>Puts the triggers in the order they are shown, for the keys (they register in build order).</summary>
    public void SortByDom() => DomOrder.Sort(triggers, t => t.Element.Id);

    public int IndexOf(string item)
    {
        for (var i = 0; i < triggers.Count; i++)
        {
            if (triggers[i].Value == item)
            {
                return i;
            }
        }

        return -1;
    }

    public Element ElementAt(int index) => triggers[index].Element;
}

/// <summary>What an <see cref="AccordionItem"/> shares with its trigger and content.</summary>
internal sealed class AccordionItemState
{
    public static readonly Context<AccordionItemState> Context = new("NetWasm.UI.Primitives.AccordionItem");

    public AccordionItemState(AccordionState accordion, string value, Func<bool> disabled)
    {
        Accordion = accordion;
        Value = value;
        Disabled = disabled;
        IsOpen = () => accordion.IsOpen(value);
        State = () => accordion.IsOpen(value) ? "open" : "closed";
        DisabledAttr = () => disabled() ? "" : null;
    }

    public AccordionState Accordion { get; }

    public string Value { get; }

    public Func<bool> Disabled { get; }

    public Func<bool> IsOpen { get; }

    public Func<string?> State { get; }

    public Func<string?> DisabledAttr { get; }
}
