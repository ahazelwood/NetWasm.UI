using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound multi-select combobox: a text input that filters a listbox of options, where picking an
/// option toggles it in a list of values, shown as chips,
/// <c>&lt;MultiCombobox @bind-Values="langs" Query="query"&gt;&lt;MultiComboboxChips&gt;…&lt;MultiComboboxInput /&gt;&lt;/MultiComboboxChips&gt;&lt;MultiComboboxContent&gt;&lt;MultiComboboxItem Value="a"&gt;…&lt;/MultiComboboxItem&gt;&lt;/MultiComboboxContent&gt;&lt;/MultiCombobox&gt;</c>.
/// Headless: it renders the structure, ARIA and <c>data-*</c> state, and leaves the looks to the app or a design system.
/// </summary>
/// <remarks>
/// <para>A component of its own rather than a mode of <see cref="Combobox"/>, so an app with single-select comboboxes
/// only does not pay for the values and chips.</para>
/// <para>The caller filters, as for <see cref="Combobox"/>: <see cref="Query"/> is the text in the input, and the
/// caller renders the <see cref="MultiComboboxItem"/>s that match it. The caller also renders the chips, one
/// <see cref="MultiComboboxChip"/> per value of <see cref="Values"/>, so it decides how a value is shown.</para>
/// <para>Uncontrolled, it keeps its own values, starting from <see cref="DefaultValues"/>. Controlled, the caller
/// passes <see cref="Values"/> (in a template, <c>@bind-Values</c>) and owns it. Either way
/// <see cref="OnValuesChange"/> reports the values after the user changed them. Values are unique and kept in the
/// order they were picked.</para>
/// <para>The focus stays in the input; the highlighted option is its <c>aria-activedescendant</c>. Picking an
/// option (Enter or a click) toggles it, keeps the list open and empties the input. Backspace in an empty input
/// removes the last value. Escape closes the list, and a second Escape empties the input. When the input loses the
/// focus, the list closes and the input is emptied.</para>
/// <para>With <see cref="Name"/> set it renders one hidden <c>&lt;input&gt;</c> per value, all with that name, so a
/// native form submits every value. A form reset puts back the values it started with.</para>
/// <para>Moving between the chips with the arrow keys is not supported: it needs the caret position in the input,
/// which a component cannot read yet. The chips' remove buttons are in the tab order instead.</para>
/// </remarks>
public sealed class MultiCombobox : Component
{
    /// <summary>The selected values, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<IReadOnlyList<string>>? Values { get; set; }

    /// <summary>The initial values when <see cref="Values"/> is not set.</summary>
    public IReadOnlyList<string>? DefaultValues { get; set; }

    /// <summary>
    /// Called with the new values when the user picks or removes one, or when a form reset puts the initial values back.
    /// </summary>
    public Action<IReadOnlyList<string>>? OnValuesChange { get; set; }

    /// <summary>
    /// The text in the input, owned by the caller: pass it to filter the options by it. Leave it null to let the
    /// component keep its own. Picking an option empties it.
    /// </summary>
    public Signal<string>? Query { get; set; }

    /// <summary>The open state of the list, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial open state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the list.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    /// <summary>Disables the input, the chips' remove buttons and the form inputs: the values cannot change and are not submitted.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>At least one value is required: <c>aria-required</c> on the input, and with <see cref="Name"/> an empty list blocks a form submit.</summary>
    public bool Required { get; set; }

    /// <summary>The form field name. When set, a hidden input per value carries the values in a native form submit, and a reset of the form resets them.</summary>
    public string? Name { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var disabled = Disabled;
        var state = new MultiComboboxState(
            UseId("multi-combobox"), Values ?? new Signal<IReadOnlyList<string>>(DefaultValues ?? Array.Empty<string>()),
            Query ?? new Signal<string>(""), Open ?? new Signal<bool>(DefaultOpen), () => disabled.Value, Required,
            OnValuesChange, OnOpenChange);
        Provide(MultiComboboxState.Context, state);

        return Div(
            Attr("data-state", state.DataState),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent,
            Name is { } name ? FormInputs(state, name) : Spread());
    }

    // A hidden input per value (type="hidden": a form reset leaves its value alone), and an unnamed input that
    // notices a reset and, with Required, fails validation while there are no values.
    private static Content FormInputs(MultiComboboxState state, string name) => Spread(
        Each(
            state.Values,
            v => v,
            v => Input(
                Type("hidden"),
                Attr("name", name),
                Attr("value", v),
                Attr("disabled", () => state.Disabled() ? "" : null))),
        HiddenFormInput.Render(
            null, state.Required, state.Disabled, () => state.Values.Value is { Count: > 0 } values ? values[0] : "",
            () => state.Input, state.Rewrite, state.Reset));
}

/// <summary>
/// A <c>&lt;label&gt;</c> for the <see cref="MultiComboboxInput"/>. It names the input and the list (the list's
/// <c>aria-labelledby</c> points at it). Without one, give both an <c>aria-label</c>.
/// </summary>
public sealed class MultiComboboxLabel : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        state.HasLabel.Value = true;
        OnCleanup(() => state.HasLabel.Value = false);
        return Label(
            Attr("for", state.InputId),
            Splat(Attributes),

            // After the caller's attributes: the list's aria-labelledby points at this id.
            Id(state.LabelId),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// A container for the <see cref="MultiComboboxChip"/>s and, typically, the <see cref="MultiComboboxInput"/> after
/// them, styled as one field. A press on it does not take the focus from the input, and a click puts the focus in
/// the input. It has <c>data-disabled</c>.
/// </summary>
public sealed class MultiComboboxChips : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        return Div(
            Attr("data-disabled", () => state.Disabled() ? "" : null),
            Splat(Attributes),

            // A press on the chips must not blur the input (that closes the list and empties the query); the
            // input stops its own mousedown from getting here, so the caret still moves.
            On("mousedown", () => { }, ListenerFlags.PreventDefault),
            OnClick(() =>
            {
                if (!state.Disabled())
                {
                    state.Input?.Focus();
                }
            }),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// A chip for one of the values. Render one per value of <see cref="MultiCombobox.Values"/>, keyed by the value,
/// with the value's text and a <see cref="MultiComboboxChipRemove"/>. It has <c>data-value</c> and
/// <c>data-disabled</c>.
/// </summary>
public sealed class MultiComboboxChip : Component
{
    /// <summary>The value the chip shows; its <see cref="MultiComboboxChipRemove"/> removes it.</summary>
    public string Value { get; set; } = "";

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        Provide(MultiComboboxState.ChipContext, Value);
        return Div(
            Attr("data-value", Value),
            Attr("data-disabled", () => state.Disabled() ? "" : null),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// A <c>&lt;button type="button"&gt;</c> in a <see cref="MultiComboboxChip"/> that removes the chip's value. Give it an
/// <c>aria-label</c> such as "Remove Rust". A press on it does not take the focus from the input, and after a
/// removal the focus goes to the input.
/// </summary>
public sealed class MultiComboboxChipRemove : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        var value = Use(MultiComboboxState.ChipContext);
        return Button(
            Type("button"),
            Attr("disabled", () => state.Disabled() ? "" : null),
            Splat(Attributes),
            On("mousedown", () => { }, ListenerFlags.PreventDefault),
            OnClick(() =>
            {
                if (value is not null && !state.Disabled())
                {
                    state.Remove(value);
                    state.Input?.Focus();
                }
            }),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The text input (<c>role="combobox"</c>), and the anchor the <see cref="MultiComboboxContent"/> is placed next to.
/// Its value is the combobox's <see cref="MultiCombobox.Query"/>.
/// </summary>
/// <remarks>
/// It has <c>aria-expanded</c>, <c>aria-controls</c>, <c>aria-activedescendant</c> (the highlighted option while
/// the list is open), <c>data-state</c> (<c>open</c> or <c>closed</c>) and <c>data-disabled</c>. Its <c>id</c> is
/// generated; <c>autocomplete="off"</c> keeps the browser's own suggestions away. As for <see cref="ComboboxInput"/>,
/// only ArrowUp and ArrowDown (also with Alt) have their keydown default actions cancelled.
/// </remarks>
public sealed class MultiComboboxInput : Component
{
    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        var input = Input(
            Type("text"),
            Attr("role", "combobox"),
            Attr("aria-autocomplete", "list"),
            Attr("aria-expanded", () => state.Open.Value ? "true" : "false"),
            Attr("aria-controls", state.ContentId),
            Attr("aria-activedescendant", state.ActiveDescendant),
            Attr("autocomplete", "off"),
            state.Required ? (Content)Attr("aria-required", "true") : Spread(),
            Attr("data-state", state.DataState),
            Attr("disabled", () => state.Disabled() ? "" : null),
            Attr("data-disabled", () => state.Disabled() ? "" : null),
            Splat(Attributes),

            // After the caller's attributes: the label's for points at this id.
            Id(state.InputId),
            Value(() =>
            {
                // A form reset empties the input; the reset check bumps Rewrite to put the text back.
                _ = state.Rewrite.Value;
                return state.Query.Value;
            }),
            OnInput(state.OnInput),
            On("keydown", state.OnKeyDown, ListenerFlags.PreventDefaultKeys, "ArrowDown ArrowUp Alt+ArrowDown Alt+ArrowUp"),
            On("focusout", state.OnFocusOut),

            // Keeps the MultiComboboxChips' mousedown cancel off the input, so a press still moves the caret.
            On("mousedown", () => { }, ListenerFlags.StopPropagation),
            OnClick(() => state.SetOpen(true, MultiComboboxState.HighlightFirst)));

        state.Input = input;
        OnCleanup(() =>
        {
            if (state.Input == input)
            {
                state.Input = null;
            }
        });
        return input;
    }
}

/// <summary>
/// The list (<c>role="listbox"</c>, <c>aria-multiselectable="true"</c>) in the top layer, placed under the
/// <see cref="MultiComboboxInput"/>, like <see cref="ComboboxContent"/> and with the same props.
/// </summary>
public sealed class MultiComboboxContent : Component
{
    /// <summary>The side of the input to place the list on: <c>bottom</c> (default), <c>top</c>, <c>right</c> or <c>left</c>.</summary>
    public string Side { get; set; } = "bottom";

    /// <summary>How to line the list up with the input: <c>start</c> (default), <c>center</c> or <c>end</c>.</summary>
    public string Align { get; set; } = "start";

    /// <summary>The gap between the input and the list, in pixels.</summary>
    public double SideOffset { get; set; }

    /// <summary>Moves the list along the side, in pixels, away from the aligned edge.</summary>
    public double AlignOffset { get; set; }

    /// <summary>The distance to keep from the viewport edges when avoiding collisions, in pixels.</summary>
    public double CollisionPadding { get; set; }

    /// <summary>Flips the list to the other side and shifts it to stay in the viewport. On by default.</summary>
    public bool AvoidCollisions { get; set; } = true;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        var panel = new AnchoredPanel(state.Open, () => state.Input)
        {
            Mode = "manual",
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
            AlignOffset = AlignOffset,
            CollisionPadding = CollisionPadding,
            AvoidCollisions = AvoidCollisions,
            AutoFocus = false,
            RestoreFocus = false,
            OnDismiss = () => state.SetOpen(false, MultiComboboxState.HighlightFirst),
            OnShown = () => state.Active()?.Element.ScrollIntoView("nearest"),
        };

        return panel.Render(
            new Content[]
            {
                Attr("role", "listbox"),
                Attr("aria-multiselectable", "true"),
                Attr("aria-labelledby", () => state.HasLabel.Value ? state.LabelId : null),
                Attr("data-state", state.DataState),
                Splat(Attributes, baseStyle: "min-width:var(--nwui-anchor-width);max-height:var(--nwui-available-height)"),

                // After the caller's attributes: the input's aria-controls points at this id.
                Id(state.ContentId),

                // A press on an option (or the scrollbar) must not move the focus out of the input.
                On("mousedown", () => { }, ListenerFlags.PreventDefault),
            },
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// An option (<c>role="option"</c>) with <c>aria-selected</c> and <c>data-state</c> (<c>checked</c> or
/// <c>unchecked</c>) for whether its value is one of the values, <c>data-highlighted</c> while it is the input's
/// active descendant, and <c>data-disabled</c>. Picking it toggles its value.
/// </summary>
/// <remarks>
/// The arrow keys move through the options in the order they are shown, and the option highlighted while typing is the
/// first enabled one shown. Key results that arrive after the query changed as <see cref="ComboboxItem"/> describes.
/// </remarks>
public sealed class MultiComboboxItem : Component
{
    /// <summary>The value the option toggles. Unique within the combobox.</summary>
    public string Value { get; set; } = "";

    /// <summary>The option's text, shown when there is no content. Defaults to <see cref="Value"/>.</summary>
    public string? TextValue { get; set; }

    /// <summary>Disables the option: it cannot be picked, and the keys skip it.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        var list = state.Listbox;
        var item = new ListboxItem(Value, TextValue, Disabled, UseId("multi-combobox-option"));
        bool Selected() => state.IsSelected(item.Value);

        item.Element = Div(
            Attr("role", "option"),
            Attr("aria-selected", () => Selected() ? "true" : "false"),
            Attr("data-state", () => Selected() ? "checked" : "unchecked"),
            Attr("data-highlighted", () => item.IsActive.Value ? "" : null),
            Attr("aria-disabled", () => item.IsDisabled ? "true" : null),
            Attr("data-disabled", () => item.IsDisabled ? "" : null),
            Splat(Attributes),

            // After the caller's attributes: the input's aria-activedescendant points at this id.
            Id(item.Id!),
            OnClick(() =>
            {
                if (!item.IsDisabled)
                {
                    state.Pick(item);
                }
            }),
            On("pointermove", () =>
            {
                if (!item.IsDisabled && list.Highlighted.Peek() != item)
                {
                    list.Highlighted.Value = item;
                }
            }),
            ChildContent is null ? Text(item.Text) : ChildContent);

        list.Register(item);
        OnCleanup(() => list.Unregister(item));

        if (state.HasGroups && Use(ComboboxGroupState.Context) is { } group && group.Owner == state)
        {
            group.Add();
            OnCleanup(group.Remove);
        }

        return item.Element;
    }
}

/// <summary>
/// A group of options (<c>role="group"</c>) in the <see cref="MultiComboboxContent"/>, labelled by the
/// <see cref="MultiComboboxGroupLabel"/> in it, and <c>hidden</c> while none of its options are built, like
/// <see cref="ComboboxGroup"/>.
/// </summary>
public sealed class MultiComboboxGroup : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        state.HasGroups = true;
        var group = new ComboboxGroupState(state, UseId("multi-combobox-group") + "-label");
        Provide(ComboboxGroupState.Context, group);
        return Div(
            Attr("role", "group"),
            Attr("aria-labelledby", () => group.HasLabel.Value ? group.LabelId : null),
            Attr("hidden", () => group.HasOptions.Value ? null : ""),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The heading of a <see cref="MultiComboboxGroup"/>: the group's <c>aria-labelledby</c> points at it. It is not an
/// option, so the keys skip it.
/// </summary>
public sealed class MultiComboboxGroupLabel : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var group = Use(ComboboxGroupState.Context);
        if (group is null)
        {
            return Div(Splat(Attributes), ChildContent is null ? Spread() : ChildContent);
        }

        group.HasLabel.Value = true;
        OnCleanup(() => group.HasLabel.Value = false);
        return Div(
            Splat(Attributes),

            // After the caller's attributes: the group's aria-labelledby points at this id.
            Id(group.LabelId),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// Shown in the <see cref="MultiComboboxContent"/> while it has no options, such as "No results". It is
/// <c>hidden</c> while there are options.
/// </summary>
public sealed class MultiComboboxEmpty : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(MultiComboboxState.Context);
        return Div(
            Attr("hidden", () => state.Listbox.TrackedCount() == 0 ? null : ""),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>What the parts of <see cref="MultiCombobox"/> share. Internal: callers talk to the components only.</summary>
internal sealed class MultiComboboxState
{
    public static readonly Context<MultiComboboxState> Context = new("NetWasm.UI.Primitives.MultiCombobox");

    /// <summary>The value of the <see cref="MultiComboboxChip"/> around a <see cref="MultiComboboxChipRemove"/>.</summary>
    public static readonly Context<string?> ChipContext = new("NetWasm.UI.Primitives.MultiComboboxChip", null);

    // What is highlighted while the user has not moved to an option (Listbox.Highlighted is null).
    public const int HighlightNone = 0;
    public const int HighlightFirst = 1;
    public const int HighlightPicked = 2;

    private readonly Action<IReadOnlyList<string>>? onValuesChange;
    private readonly Action<bool>? onOpenChange;
    private readonly Signal<int> autoHighlight = new(HighlightFirst);

    // The option picked last: it stays highlighted when the emptied query builds the options again.
    private readonly Signal<string?> picked = new(null);

    // What a form reset goes back to: the values at the start.
    private readonly IReadOnlyList<string> initialValues;

    public MultiComboboxState(
        string id, Signal<IReadOnlyList<string>> values, Signal<string> query, Signal<bool> open, Func<bool> disabled,
        bool required, Action<IReadOnlyList<string>>? onValuesChange, Action<bool>? onOpenChange)
    {
        InputId = id + "-input";
        ContentId = id + "-content";
        LabelId = id + "-label";
        Values = values;
        initialValues = values.Peek() ?? Array.Empty<string>();
        Query = query;
        Open = open;
        Disabled = disabled;
        Required = required;
        this.onValuesChange = onValuesChange;
        this.onOpenChange = onOpenChange;

        _ = new Effect(() =>
        {
            // Opening sorts the options itself; the query can reorder them without building any.
            if (Open.Value)
            {
                _ = Query.Value;
                Listbox.SortAfterUpdate();
            }
        });

        // Only an open list has a highlighted option, so opening it changes that one and not every option.
        _ = new Effect(() => Listbox.MarkActive(Open.Value ? Active() : null));
    }

    public string InputId { get; }

    public string ContentId { get; }

    public string LabelId { get; }

    public Signal<IReadOnlyList<string>> Values { get; }

    public Signal<string> Query { get; }

    public Signal<bool> Open { get; }

    public Func<bool> Disabled { get; }

    public bool Required { get; }

    public Signal<bool> HasLabel { get; } = new(false);

    public Listbox Listbox { get; } = new(focusOptions: false);

    public Element? Input { get; set; }

    /// <summary>Set by the first <see cref="MultiComboboxGroup"/>; until then the options do not look for a group.</summary>
    public bool HasGroups { get; set; }

    /// <summary>Read by the value bindings of the input and the form input; bumping it writes them again.</summary>
    public Signal<int> Rewrite { get; } = new(0);

    public string DataState() => Open.Value ? "open" : "closed";

    /// <summary>Whether <paramref name="value"/> is one of the values. Tracked.</summary>
    public bool IsSelected(string value) => IndexOf(Values.Value, value) >= 0;

    /// <summary>The highlighted option: the one the user moved to, else the one <see cref="autoHighlight"/> picks.</summary>
    public ListboxItem? Active()
    {
        if (Listbox.Highlighted.Value is { } highlighted)
        {
            return highlighted;
        }

        return autoHighlight.Value switch
        {
            HighlightFirst => Listbox.Active(null),
            HighlightPicked => Listbox.Active(picked.Value),
            _ => null,
        };
    }

    public string? ActiveDescendant() => Open.Value ? Active()?.Id : null;

    /// <summary>A change the user made: sets the state and reports it, if it is a change.</summary>
    public void SetOpen(bool value, int highlight)
    {
        if (Open.Peek() == value || (value && Disabled()))
        {
            return;
        }

        // The first enabled option, if that is what gets highlighted, is the first one shown.
        if (value)
        {
            Listbox.SortByDom();
        }

        Listbox.Highlighted.Value = null;
        autoHighlight.Value = highlight;
        Open.Value = value;
        onOpenChange?.Invoke(value);
    }

    /// <summary>Picks <paramref name="item"/>: toggles its value, empties the input and keeps the list open on it.</summary>
    public void Pick(ListboxItem item)
    {
        var values = Values.Peek() ?? Array.Empty<string>();
        var index = IndexOf(values, item.Value);
        SetValues(index >= 0 ? Without(values, index) : With(values, item.Value));

        // The emptied query may build the options again: the picked one is found again by its value.
        picked.Value = item.Value;
        autoHighlight.Value = HighlightPicked;
        Listbox.Highlighted.Value = null;
        SetQuery("");
    }

    /// <summary>Removes <paramref name="value"/> from the values, if it is one.</summary>
    public void Remove(string value)
    {
        var values = Values.Peek() ?? Array.Empty<string>();
        var index = IndexOf(values, value);
        if (index >= 0)
        {
            SetValues(Without(values, index));
        }
    }

    /// <summary>The form was reset: puts the initial values back and reports them, if it is a change, and empties the input.</summary>
    public void Reset()
    {
        SetQuery("");
        if (!SameValues(Values.Peek() ?? Array.Empty<string>(), initialValues))
        {
            SetValues(initialValues);
        }
    }

    public void OnInput(DomEvent e)
    {
        Query.Value = e.Value;

        // Typing highlights the first option of whatever the new text matches.
        Listbox.Highlighted.Value = null;
        autoHighlight.Value = HighlightFirst;
        SetOpen(true, HighlightFirst);
    }

    public void OnKeyDown(DomEvent e)
    {
        if (Disabled() || e.Ctrl || e.Meta)
        {
            return;
        }

        var open = Open.Peek();
        switch (e.Key)
        {
            case "ArrowDown":
                if (!open)
                {
                    SetOpen(true, e.Alt ? HighlightNone : HighlightFirst);
                }
                else if (!e.Alt)
                {
                    Move(e.Key);
                }

                return;
            case "ArrowUp":
                if (e.Alt)
                {
                    SetOpen(false, HighlightFirst);
                }
                else if (!open)
                {
                    SetOpen(true, HighlightFirst);
                    Move("End");
                }
                else
                {
                    Move(e.Key);
                }

                return;
            case "Home":
            case "End":
            case "PageUp":
            case "PageDown":
                if (open && !e.Alt && !e.Shift)
                {
                    Move(e.Key);
                }

                return;
            case "Enter":
                if (open && Active() is { IsDisabled: false } active)
                {
                    Pick(active);
                }

                return;
            case "Escape":
                // Open: the dismiss-layer stack closes the list, or a layer above it.
                if (open)
                {
                    return;
                }

                // Closed: empty the input, and keep the Escape from closing a dialog around it.
                if (Query.Peek().Length > 0)
                {
                    DismissLayer.EscapeHandled();
                    SetQuery("");
                }

                return;
            case "Backspace":
                // Keydown comes before the input changes: an empty query means there is no text to delete.
                if (Query.Peek().Length == 0 && Values.Peek() is { Count: > 0 } values)
                {
                    SetValues(Without(values, values.Count - 1));
                }

                return;
        }
    }

    public void OnFocusOut(DomEvent e)
    {
        SetOpen(false, HighlightFirst);
        SetQuery("");
    }

    private void SetValues(IReadOnlyList<string> values)
    {
        Values.Value = values;
        onValuesChange?.Invoke(values);
    }

    private void SetQuery(string text)
    {
        if (Query.Peek() != text)
        {
            Query.Value = text;
        }
    }

    private void Move(string key)
    {
        Listbox.SortByDom();
        var to = Listbox.Navigate(key, Listbox.IndexOf(Active()));
        if (to >= 0)
        {
            Listbox.MoveTo(to);
        }
    }

    private static int IndexOf(IReadOnlyList<string>? values, string value)
    {
        if (values is null)
        {
            return -1;
        }

        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] == value)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool SameValues(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    private static string[] With(IReadOnlyList<string> values, string value)
    {
        var result = new string[values.Count + 1];
        for (var i = 0; i < values.Count; i++)
        {
            result[i] = values[i];
        }

        result[values.Count] = value;
        return result;
    }

    private static string[] Without(IReadOnlyList<string> values, int index)
    {
        var result = new string[values.Count - 1];
        for (int i = 0, j = 0; i < values.Count; i++)
        {
            if (i != index)
            {
                result[j++] = values[i];
            }
        }

        return result;
    }
}
