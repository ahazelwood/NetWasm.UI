using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound dropdown menu (WAI-ARIA APG menu button):
/// <c>&lt;Menu&gt;&lt;MenuTrigger&gt;…&lt;/MenuTrigger&gt;&lt;MenuContent&gt;&lt;MenuItem&gt;…&lt;/MenuItem&gt;&lt;/MenuContent&gt;&lt;/Menu&gt;</c>.
/// Headless: it renders the structure, ARIA, focus handling and <c>data-*</c> state, and leaves the looks to the app
/// or a design system.
/// </summary>
/// <remarks>
/// <para>The content is a native <c>popover="auto"</c> element in the top layer, placed next to the trigger like
/// <see cref="PopoverContent"/>; a click outside closes it. The items use a roving tabindex and real DOM focus: the
/// arrow keys, Home and End move between them (wrapping, skipping disabled items), typing moves to the next item whose
/// text (its <c>TextValue</c>, or its rendered text) starts with the typed text, Enter and Space select, Escape and Tab close it, and focus goes back to
/// the trigger when it closes.</para>
/// <para>Uncontrolled, it keeps its own state, starting from <see cref="DefaultOpen"/>. Controlled, the caller
/// passes <see cref="Open"/> (in a template, <c>@bind-Open</c>) and owns the state. Either way
/// <see cref="OnOpenChange"/> reports a change the user made.</para>
/// </remarks>
public sealed class Menu : Component
{
    /// <summary>The open state, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the menu.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = new MenuState(UseId("menu"), Open ?? new Signal<bool>(DefaultOpen), OnOpenChange);
        Provide(MenuState.Context, state);

        // Whoever closed it (the user, or the caller through Open), it opens fresh next time.
        _ = new Effect(() =>
        {
            if (!state.Open.Value)
            {
                state.Reset();
            }
        });

        return Div(
            Attr("data-state", state.DataState),
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The button that opens and closes the <see cref="MenuContent"/>, and the anchor it is placed next to. Enter, Space
/// and ArrowDown open the menu on its first item, ArrowUp on its last; a pointer opens it with the menu itself
/// focused. The menu labels itself with the trigger, so the trigger keeps its own <c>id</c>.
/// </summary>
public sealed class MenuTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MenuState.Context);
        var pointer = false;
        var trigger = Button(
            Type("button"),
            Attr("popovertarget", state.ContentId),
            Attr("aria-haspopup", "menu"),
            Attr("aria-expanded", () => state.Open.Value ? "true" : "false"),
            Attr("aria-controls", state.ContentId),
            Attr("data-state", state.DataState),
            Splat(Attributes),

            // After the caller's attributes: the content's aria-labelledby points at this id.
            Id(state.TriggerId),
            On("pointerdown", () => pointer = true),

            // popovertarget makes a click here not a click outside; the handler cancels the native toggle, so C#
            // decides. A click without a pointerdown before it came from Enter or Space.
            On("click", () =>
            {
                var fromPointer = pointer;
                pointer = false;
                if (state.Open.Peek())
                {
                    state.SetOpen(false);
                }
                else
                {
                    state.OpenAt(fromPointer ? null : "Home");
                }
            }, ListenerFlags.PreventDefault),

            // Only the arrow keys are prevented (they open the menu instead of scrolling the page): Tab, Enter and Space
            // keep working on the trigger.
            On("keydown", e =>
            {
                pointer = false;
                if (e.Key == "ArrowDown")
                {
                    state.OpenAt("Home");
                }
                else if (e.Key == "ArrowUp")
                {
                    state.OpenAt("End");
                }
            }, ListenerFlags.PreventDefaultKeys, "ArrowDown ArrowUp"),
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
/// The menu (<c>role="menu"</c>), labelled by the <see cref="MenuTrigger"/>. Placed next to the trigger on
/// <see cref="Side"/>, with <c>data-side</c> and <c>data-align</c> telling where it ended up, and the CSS variables
/// <c>--nwui-anchor-width</c>, <c>--nwui-anchor-height</c>, <c>--nwui-available-width</c> and
/// <c>--nwui-available-height</c> for sizing it.
/// </summary>
/// <remarks>
/// <para>While focus is in the menu it handles every key itself and prevents the browser's default action, so the
/// arrow keys, Space, Home and End do not scroll the page (until #78 lets a listener prevent only some keys). That
/// also means browser shortcuts do not work while the menu has focus, and the menu should not contain text fields.</para>
/// <para>Its <c>id</c> is generated, so the trigger can point at it; select it by a class or <c>data-*</c> attribute.</para>
/// </remarks>
public sealed class MenuContent : Component
{
    /// <summary>The side of the trigger to place the menu on: <c>top</c>, <c>right</c>, <c>bottom</c> (default) or <c>left</c>.</summary>
    public string Side { get; set; } = "bottom";

    /// <summary>
    /// How to line the menu up with the trigger along that side: <c>start</c> (default; left or top edges),
    /// <c>center</c> or <c>end</c> (right or bottom edges).
    /// </summary>
    public string Align { get; set; } = "start";

    /// <summary>The gap between the trigger and the menu, in pixels.</summary>
    public double SideOffset { get; set; }

    /// <summary>Moves the menu along the side, in pixels, away from the aligned edge.</summary>
    public double AlignOffset { get; set; }

    /// <summary>The distance to keep from the viewport edges when avoiding collisions, in pixels.</summary>
    public double CollisionPadding { get; set; }

    /// <summary>Flips the menu to the other side and shifts it to stay in the viewport. On by default.</summary>
    public bool AvoidCollisions { get; set; } = true;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MenuState.Context);
        var panel = new AnchoredPanel(state.Open, () => state.Trigger)
        {
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
            AlignOffset = AlignOffset,
            CollisionPadding = CollisionPadding,
            AvoidCollisions = AvoidCollisions,
            OnDismiss = () => state.SetOpen(false),
        };

        var content = panel.Render(
            new Content[]
            {
                Attr("role", "menu"),
                Attr("aria-labelledby", state.TriggerId),
                Attr("data-state", state.DataState),
                Splat(Attributes),

                // After the caller's attributes: the trigger's popovertarget and aria-controls point at this id.
                Id(state.ContentId),
                On("keydown", state.OnKeyDown, ListenerFlags.PreventDefault),
            },
            ChildContent is null ? Spread() : ChildContent);
        state.Content = content;
        OnCleanup(() =>
        {
            if (state.Content == content)
            {
                state.Content = null;
            }
        });
        return content;
    }
}

/// <summary>What <see cref="MenuItem.OnSelect"/> and the other items' <c>OnSelect</c> get when the user selects an item.</summary>
public sealed class MenuSelectEventArgs
{
    /// <summary>Set it to keep the menu open after this selection, for example to toggle several checkbox items.</summary>
    public bool KeepOpen { get; set; }
}

/// <summary>
/// An item (<c>role="menuitem"</c>). Selected with a click, Enter or Space: it calls <see cref="OnSelect"/> and closes
/// the menu, unless <see cref="OnSelect"/> sets <see cref="MenuSelectEventArgs.KeepOpen"/>.
/// </summary>
public sealed class MenuItem : Component
{
    /// <summary>Called when the user selects the item.</summary>
    public Action<MenuSelectEventArgs>? OnSelect { get; set; }

    /// <summary>Disables the item: it cannot be selected, and the arrow keys and typeahead skip it (<c>aria-disabled</c>, <c>data-disabled</c>).</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>
    /// The item's text for typeahead: typing moves to the next item whose text starts with what was typed (ASCII case and
    /// leading white space ignored). Without it, the item's content is used when it is only text, else the item's
    /// rendered text (<see cref="Element.GetText"/>, without <c>aria-hidden</c> parts such as a
    /// <see cref="MenuItemIndicator"/> or an icon). Set it when that text does not start with what a person would type.
    /// </summary>
    public string? TextValue { get; set; }

    [SlotText]
    public Slot? ChildContent { get; set; }

    protected override Node Build() =>
        MenuItemProps.Render(this, "menuitem", Disabled, TextValue, OnSelect, null, null, ChildContent);
}

/// <summary>
/// An item that toggles (<c>role="menuitemcheckbox"</c>, <c>aria-checked</c>, <c>data-state="checked"</c> or
/// <c>"unchecked"</c>). Selecting it toggles it and closes the menu, unless <see cref="OnSelect"/> sets
/// <see cref="MenuSelectEventArgs.KeepOpen"/>. Show the check with a <see cref="MenuItemIndicator"/> or with CSS.
/// </summary>
public sealed class MenuCheckboxItem : Component
{
    /// <summary>The checked state, owned by the caller. Leave it null to let the item keep its own.</summary>
    public Signal<bool>? Checked { get; set; }

    /// <summary>The initial state when <see cref="Checked"/> is not set.</summary>
    public bool DefaultChecked { get; set; }

    /// <summary>Called with the new state when the user toggles the item.</summary>
    public Action<bool>? OnCheckedChange { get; set; }

    /// <summary>Called when the user selects the item, before it toggles.</summary>
    public Action<MenuSelectEventArgs>? OnSelect { get; set; }

    /// <summary>Disables the item: it cannot be selected, and the arrow keys and typeahead skip it (<c>aria-disabled</c>, <c>data-disabled</c>).</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>
    /// The item's text for typeahead: typing moves to the next item whose text starts with what was typed (ASCII case and
    /// leading white space ignored). Without it, the item's content is used when it is only text, else the item's
    /// rendered text (<see cref="Element.GetText"/>, without <c>aria-hidden</c> parts such as a
    /// <see cref="MenuItemIndicator"/> or an icon). Set it when that text does not start with what a person would type.
    /// </summary>
    public string? TextValue { get; set; }

    [SlotText]
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var isChecked = Checked ?? new Signal<bool>(DefaultChecked);
        var onCheckedChange = OnCheckedChange;
        return MenuItemProps.Render(this, "menuitemcheckbox", Disabled, TextValue, OnSelect, () => isChecked.Value, () =>
        {
            var value = !isChecked.Peek();
            isChecked.Value = value;
            onCheckedChange?.Invoke(value);
        }, ChildContent);
    }
}

/// <summary>
/// A group of <see cref="MenuRadioItem"/>s (<c>role="group"</c>) of which one is checked. Give it an accessible name
/// with <c>aria-label</c> or <c>aria-labelledby</c> when the menu has more than one group.
/// </summary>
public sealed class MenuRadioGroup : Component
{
    /// <summary>The checked item's <see cref="MenuRadioItem.Value"/>, owned by the caller. Leave it null to let the group keep its own.</summary>
    public Signal<string>? Value { get; set; }

    /// <summary>The initially checked value when <see cref="Value"/> is not set. Empty for none.</summary>
    public string DefaultValue { get; set; } = "";

    /// <summary>Called with the new value when the user checks another item.</summary>
    public Action<string>? OnValueChange { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        Provide(MenuRadioGroupState.Context, new MenuRadioGroupState(Value ?? new Signal<string>(DefaultValue), OnValueChange));
        return Div(
            Attr("role", "group"),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// An item of a <see cref="MenuRadioGroup"/> (<c>role="menuitemradio"</c>, <c>aria-checked</c>,
/// <c>data-state="checked"</c> or <c>"unchecked"</c>). Selecting it checks it and closes the menu, unless
/// <see cref="OnSelect"/> sets <see cref="MenuSelectEventArgs.KeepOpen"/>.
/// </summary>
public sealed class MenuRadioItem : Component
{
    /// <summary>The value the group gets when this item is checked.</summary>
    public string Value { get; set; } = "";

    /// <summary>Called when the user selects the item, before it is checked.</summary>
    public Action<MenuSelectEventArgs>? OnSelect { get; set; }

    /// <summary>Disables the item: it cannot be selected, and the arrow keys and typeahead skip it (<c>aria-disabled</c>, <c>data-disabled</c>).</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>
    /// The item's text for typeahead: typing moves to the next item whose text starts with what was typed (ASCII case and
    /// leading white space ignored). Without it, the item's content is used when it is only text, else the item's
    /// rendered text (<see cref="Element.GetText"/>, without <c>aria-hidden</c> parts such as a
    /// <see cref="MenuItemIndicator"/> or an icon). Set it when that text does not start with what a person would type.
    /// </summary>
    public string? TextValue { get; set; }

    [SlotText]
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var group = Use(MenuRadioGroupState.Context);
        var value = Value;
        return MenuItemProps.Render(this, "menuitemradio", Disabled, TextValue, OnSelect, () => group.Value.Value == value,
            () => group.Select(value), ChildContent);
    }
}

/// <summary>
/// Shows its content only while the <see cref="MenuCheckboxItem"/> or <see cref="MenuRadioItem"/> it is in is checked:
/// a <c>span</c> with <c>aria-hidden="true"</c> (the item's <c>aria-checked</c> already tells assistive technology)
/// and <c>data-state</c>.
/// </summary>
public sealed class MenuItemIndicator : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var item = Use(MenuItemCheckedState.Context);
        return Span(
            Attr("aria-hidden", "true"),
            Attr("data-state", () => item.Checked() ? "checked" : "unchecked"),
            Attr("hidden", () => item.Checked() ? null : ""),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>A label for a part of the menu. Not focusable; to name a <see cref="MenuGroup"/>, give the label an <c>id</c> and the group <c>aria-labelledby</c>.</summary>
public sealed class MenuLabel : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => Div(
        Splat(Attributes),
        ChildContent is null ? Spread() : ChildContent);
}

/// <summary>Groups related items (<c>role="group"</c>).</summary>
public sealed class MenuGroup : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build() => Div(
        Attr("role", "group"),
        Splat(Attributes),
        ChildContent is null ? Spread() : ChildContent);
}

/// <summary>A line between items (<c>role="separator"</c>).</summary>
public sealed class MenuSeparator : Component
{
    protected override Node Build() => Div(
        Attr("role", "separator"),
        Attr("aria-orientation", "horizontal"),
        Splat(Attributes));
}

/// <summary>The parts the item components share.</summary>
internal static class MenuItemProps
{
    public static Node Render(Component owner, string role, Prop<bool> disabled, string? textValue,
        Action<MenuSelectEventArgs>? onSelect, Func<bool>? isChecked, Action? toggle, Slot? childContent)
    {
        var state = Use(MenuState.Context);
        var entry = new MenuItemEntry(disabled, textValue ?? childContent?.Text, onSelect, toggle);
        if (isChecked is not null)
        {
            Provide(MenuItemCheckedState.Context, new MenuItemCheckedState(isChecked));
        }

        bool Highlighted() => state.Active.Value == entry;
        var item = Div(
            Attr("role", role),
            Attr("tabindex", () => Highlighted() ? "0" : "-1"),
            isChecked is null ? Spread() : Attr("aria-checked", () => isChecked() ? "true" : "false"),
            isChecked is null ? Spread() : Attr("data-state", () => isChecked() ? "checked" : "unchecked"),
            Attr("aria-disabled", () => disabled.Value ? "true" : null),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            Attr("data-highlighted", () => Highlighted() ? "" : null),
            Splat(owner.Attributes),
            On("click", () => state.Select(entry)),
            On("focusin", e =>
            {
                if (e.IsTarget(entry.Element))
                {
                    state.Active.Value = entry;
                }
            }),

            // As a native menu: the item under the pointer has the focus, and none when the pointer is elsewhere.
            On("pointermove", e =>
            {
                if (e.PointerType == "touch")
                {
                    return;
                }

                if (disabled.Value)
                {
                    state.FocusContent();
                }
                else if (state.Active.Peek() != entry)
                {
                    state.Focus(entry);
                }
            }),
            On("pointerleave", e =>
            {
                if (e.PointerType != "touch" && state.Active.Peek() == entry)
                {
                    state.FocusContent();
                }
            }),
            childContent is null ? Spread() : childContent);
        entry.Element = item;
        state.Register(entry);
        OnCleanup(() => state.Unregister(entry));
        return item;
    }
}

/// <summary>An item as the menu sees it.</summary>
internal sealed class MenuItemEntry
{
    public MenuItemEntry(Prop<bool> disabled, string? textValue, Action<MenuSelectEventArgs>? onSelect, Action? toggle)
    {
        Disabled = disabled;
        TextValue = textValue;
        OnSelect = onSelect;
        Toggle = toggle;
    }

    public Element Element { get; set; } = null!;

    public Prop<bool> Disabled { get; }

    public string? TextValue { get; }

    public Action<MenuSelectEventArgs>? OnSelect { get; }

    /// <summary>What a checkbox or radio item does when selected; null for a plain item.</summary>
    public Action? Toggle { get; }

    /// <summary>
    /// The rendered text typeahead read since the menu opened, kept on the item so it follows the item when the menu
    /// is sorted again. Null until read, and again once the menu closes.
    /// </summary>
    public string? RenderedText { get; set; }
}

internal sealed class MenuItemCheckedState
{
    public static readonly Context<MenuItemCheckedState> Context = new("NetWasm.UI.Primitives.MenuItem.Checked");

    public MenuItemCheckedState(Func<bool> isChecked) => Checked = isChecked;

    public Func<bool> Checked { get; }
}

internal sealed class MenuRadioGroupState
{
    public static readonly Context<MenuRadioGroupState> Context = new("NetWasm.UI.Primitives.MenuRadioGroup");

    private readonly Action<string>? onValueChange;

    public MenuRadioGroupState(Signal<string> value, Action<string>? onValueChange)
    {
        Value = value;
        this.onValueChange = onValueChange;
    }

    public Signal<string> Value { get; }

    public void Select(string value)
    {
        if (Value.Peek() != value)
        {
            Value.Value = value;
            onValueChange?.Invoke(value);
        }
    }
}

/// <summary>What the parts of <see cref="Menu"/> share. Internal: callers talk to the components only.</summary>
internal sealed class MenuState
{
    public static readonly Context<MenuState> Context = new("NetWasm.UI.Primitives.Menu");

    private readonly Action<bool>? onOpenChange;
    private readonly List<MenuItemEntry> items = new();
    private readonly Typeahead typeahead = new();

    public MenuState(string id, Signal<bool> open, Action<bool>? onOpenChange)
    {
        TriggerId = id + "-trigger";
        ContentId = id + "-content";
        Open = open;
        this.onOpenChange = onOpenChange;
        IsDisabled = index => items[index].Disabled.Value;
        // TextValue, or content that is only text, else the item's rendered text, read at the first key typed after
        // the menu opens: a key that matches nothing in a long menu of rich items reads each item once per opening.
        TextAt = index => items[index].TextValue ?? (items[index].RenderedText ??= items[index].Element.GetText());
    }

    public string TriggerId { get; }

    public string ContentId { get; }

    public Signal<bool> Open { get; }

    public Element? Trigger { get; set; }

    public Element? Content { get; set; }

    /// <summary>The item with the focus (<c>tabindex="0"</c>, <c>data-highlighted</c>); null while the menu itself has it.</summary>
    public Signal<MenuItemEntry?> Active { get; } = new(null);

    public Func<int, bool> IsDisabled { get; }

    public Func<int, string?> TextAt { get; }

    public string DataState() => Open.Value ? "open" : "closed";

    public void Register(MenuItemEntry entry)
    {
        items.Add(entry);
    }

    /// <summary>Puts the items in the order they are shown, for the keys (they register in build order).</summary>
    private void SortByDom() => DomOrder.Sort(items, entry => entry.Element.Id);

    public void Unregister(MenuItemEntry entry)
    {
        items.Remove(entry);
        if (Active.Peek() == entry)
        {
            Active.Value = null;
        }
    }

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

    /// <summary>Forgets the focused item and the typed text, for the next opening.</summary>
    public void Reset()
    {
        Active.Value = null;
        typeahead.Reset();
        foreach (var entry in items)
        {
            entry.RenderedText = null;
        }
    }

    /// <summary>
    /// Opens the menu with the focus on the first (<c>"Home"</c>) or last (<c>"End"</c>) enabled item, or on the menu
    /// itself for null. Already open, it only moves the focus.
    /// </summary>
    public void OpenAt(string? edge)
    {
        if (edge is not null)
        {
            SortByDom();
        }

        var to = edge is null ? -1 : RovingFocus.Move(edge, -1, items.Count, vertical: true, isDisabled: IsDisabled);
        if (Open.Peek())
        {
            if (to >= 0)
            {
                Focus(items[to]);
            }

            return;
        }

        typeahead.Reset();

        // The panel focuses its first tabbable element once shown: the item with tabindex="0", or the panel itself.
        Active.Value = to >= 0 ? items[to] : null;
        SetOpen(true);
    }

    public void Focus(MenuItemEntry entry)
    {
        Active.Value = entry;
        entry.Element.Focus();
    }

    public void FocusContent()
    {
        Active.Value = null;
        Content?.Focus();
    }

    public void Select(MenuItemEntry entry)
    {
        if (entry.Disabled.Value || !Open.Peek())
        {
            return;
        }

        var args = new MenuSelectEventArgs();
        entry.OnSelect?.Invoke(args);
        entry.Toggle?.Invoke();
        if (!args.KeepOpen)
        {
            SetOpen(false);
        }
    }

    public void OnKeyDown(DomEvent e)
    {
        SortByDom();
        var from = Active.Peek() is { } active ? items.IndexOf(active) : -1;
        switch (e.Key)
        {
            case "Escape":
                // Prevented, so the browser closes nothing: the dismiss-layer stack closes the top layer, this menu
                // or a tooltip open above it, and the panel gives the focus back to the trigger.
                DismissLayer.EscapeCancelled();
                return;
            case "Tab":
                // Prevented, so the menu closes here and the panel gives the focus back to the trigger.
                SetOpen(false);
                return;
            case "Enter":
                if (from >= 0)
                {
                    Select(items[from]);
                }

                return;
        }

        var to = RovingFocus.Move(e.Key, from, items.Count, vertical: true, isDisabled: IsDisabled);
        if (to >= 0)
        {
            Focus(items[to]);
            return;
        }

        if (e.Ctrl || e.Alt || e.Meta)
        {
            return;
        }

        to = typeahead.Next(e.Key, from, items.Count, TextAt, IsDisabled);
        if (e.Key == " " && typeahead.Search.Length == 0)
        {
            if (from >= 0)
            {
                Select(items[from]);
            }
        }
        else if (to >= 0)
        {
            Focus(items[to]);
        }
    }
}
