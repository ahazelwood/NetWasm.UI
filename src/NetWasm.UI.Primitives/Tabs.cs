using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound tabs component (the WAI-ARIA tabs pattern):
/// <c>&lt;Tabs&gt;&lt;TabList&gt;&lt;Tab Value="a"&gt;…&lt;/Tab&gt;&lt;/TabList&gt;&lt;TabPanel Value="a"&gt;…&lt;/TabPanel&gt;&lt;/Tabs&gt;</c>.
/// The parts find each other through a context, so the caller decides the markup between them.
/// </summary>
public sealed class Tabs : Component
{
    /// <summary>The selected tab's value, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<string>? Value { get; set; }

    /// <summary>The initially selected value when <see cref="Value"/> is not set. Empty selects the first tab.</summary>
    public string DefaultValue { get; set; } = "";

    /// <summary>Called with the new value when the user selects a tab.</summary>
    public Action<string>? OnValueChange { get; set; }

    /// <summary>Arrow up and down instead of left and right.</summary>
    public bool Vertical { get; set; }

    /// <summary>
    /// The reading direction, <c>"ltr"</c> or <c>"rtl"</c>, rendered as <c>dir</c> on the root. With <c>"rtl"</c>,
    /// ArrowLeft moves to the next tab and ArrowRight to the previous one. Null (the default) renders no
    /// <c>dir</c> and uses left-to-right keys.
    /// </summary>
    public Prop<string?> Dir { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var dir = Dir;
        var state = new TabsState(UseId("tabs"), Value ?? new Signal<string>(DefaultValue), Vertical, () => dir.Value == "rtl", OnValueChange);
        Provide(TabsState.Context, state);
        return Div(
            Attr("data-orientation", Vertical ? "vertical" : "horizontal"),
            Attr("dir", () => dir.Value),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>The row of <see cref="Tab"/>s.</summary>
public sealed class TabList : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(TabsState.Context);
        return Div(
            Attr("role", "tablist"),
            Attr("aria-orientation", state.Vertical ? "vertical" : "horizontal"),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// A tab button. Only the selected tab is in the tab order (roving tabindex); the arrow keys, Home and End
/// move the selection and the focus between the tabs in the order they are shown, skipping disabled tabs. With Ctrl,
/// Alt or Meta held, those keys are left to the browser.
/// </summary>
public sealed class Tab : Component
{
    /// <summary>Identifies the tab and its <see cref="TabPanel"/>. Used in element ids, so keep it id-safe.</summary>
    public string Value { get; set; } = "";

    /// <summary>Disables the tab: it cannot be selected, and the arrow keys, Home and End skip it.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(TabsState.Context);
        var value = Value;
        var disabled = Disabled;
        bool Selected() => state.Selected.Value == value;

        Element button = null!;
        button = Button(
            Type("button"),
            Id(state.TabId(value)),
            Attr("role", "tab"),
            Attr("aria-controls", state.PanelId(value)),
            Attr("aria-selected", () => Selected() ? "true" : "false"),
            Attr("tabindex", () => state.IsTabStop(value) ? "0" : "-1"),
            Attr("data-state", () => Selected() ? "active" : "inactive"),
            Attr("disabled", () => disabled.Value ? "" : null),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            Splat(Attributes),
            OnClick(() =>
            {
                if (!disabled.Value)
                {
                    state.Select(value);
                }
            }),
            // Only the keys that move between tabs are prevented, so they don't also scroll the page.
            On("keydown", e =>
            {
                // With Ctrl, Alt or Meta the key is the browser's (Alt+ArrowLeft goes back in the history).
                if (e.Ctrl || e.Alt || e.Meta)
                {
                    return;
                }

                state.SortByDom();
                var to = RovingFocus.Move(e.Key, state.IndexOf(value), state.Count, state.Vertical, state.Rtl, state.IsDisabled);
                if (to >= 0)
                {
                    state.Select(state.ValueAt(to));
                    state.ElementAt(to).Focus();
                }
            }, ListenerFlags.PreventDefaultKeys, RovingFocus.Keys(state.Vertical)),
            ChildContent is null ? Spread() : ChildContent);

        state.Register(value, button, disabled);
        OnCleanup(() => state.Unregister(value));
        return button;
    }
}

/// <summary>The content for the <see cref="Tab"/> with the same <see cref="Value"/>; hidden while another tab is selected.</summary>
public sealed class TabPanel : Component
{
    public string Value { get; set; } = "";

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(TabsState.Context);
        var value = Value;
        bool Selected() => state.Selected.Value == value;
        return Div(
            Id(state.PanelId(value)),
            Attr("role", "tabpanel"),
            Attr("aria-labelledby", state.TabId(value)),
            Attr("tabindex", "0"),
            Attr("data-state", () => Selected() ? "active" : "inactive"),
            Attr("hidden", () => Selected() ? null : ""),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>What the parts of <see cref="Tabs"/> share. Internal: callers talk to the components only.</summary>
internal sealed class TabsState
{
    public static readonly Context<TabsState> Context = new("NetWasm.UI.Primitives.Tabs");

    private readonly string id;
    private readonly Func<bool> rtl;
    private readonly Action<string>? onChange;
    private readonly List<(string Value, Element Element, Prop<bool> Disabled)> tabs = new();

    // Bumped when a tab registers or leaves, so a tab stop chosen before all tabs were built is chosen again.
    private readonly Signal<int> registrations = new(0);

    public TabsState(string id, Signal<string> selected, bool vertical, Func<bool> rtl, Action<string>? onChange)
    {
        this.id = id;
        this.rtl = rtl;
        this.onChange = onChange;
        Selected = selected;
        Vertical = vertical;
        IsDisabled = index => tabs[index].Disabled.Value;
    }

    public Signal<string> Selected { get; }

    public bool Vertical { get; }

    public bool Rtl => rtl();

    /// <summary>For <see cref="RovingFocus.Move(string?, int, int, bool, bool, Func{int, bool}?, bool)"/>.</summary>
    public Func<int, bool> IsDisabled { get; }

    public int Count => tabs.Count;

    public string TabId(string value) => id + "-tab-" + value;

    public string PanelId(string value) => id + "-panel-" + value;

    public void Register(string value, Element element, Prop<bool> disabled)
    {
        tabs.Add((value, element, disabled));
        if (Selected.Value.Length == 0 && !disabled.Value)
        {
            Selected.Value = value;   // no default: the first enabled tab starts selected
        }

        registrations.Value = registrations.Peek() + 1;
    }

    public void Unregister(string value)
    {
        tabs.RemoveAt(IndexOf(value));
        registrations.Value = registrations.Peek() + 1;
    }

    /// <summary>Puts the tabs in the order they are shown, for the keys (they register in build order).</summary>
    public void SortByDom()
    {
        if (DomOrder.Sort(tabs, t => t.Element.Id))
        {
            registrations.Value = registrations.Peek() + 1;
        }
    }

    /// <summary>
    /// Whether the tab is the one in the tab order: the selected tab, or the first enabled tab while the selected
    /// one is disabled or missing, so the keyboard can always reach the tab list.
    /// </summary>
    public bool IsTabStop(string value)
    {
        _ = registrations.Value;
        var selected = Selected.Value;
        var index = IndexOf(selected);
        if (index >= 0 && !tabs[index].Disabled.Value)
        {
            return selected == value;
        }

        for (var i = 0; i < tabs.Count; i++)
        {
            if (!tabs[i].Disabled.Value)
            {
                return tabs[i].Value == value;
            }
        }

        return false;
    }

    public int IndexOf(string value)
    {
        for (var i = 0; i < tabs.Count; i++)
        {
            if (tabs[i].Value == value)
            {
                return i;
            }
        }

        return -1;
    }

    public string ValueAt(int index) => tabs[index].Value;

    public Element ElementAt(int index) => tabs[index].Element;

    public void Select(string value)
    {
        if (Selected.Value != value)
        {
            Selected.Value = value;
            onChange?.Invoke(value);
        }
    }
}
