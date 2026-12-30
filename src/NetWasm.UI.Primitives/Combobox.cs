using System;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound combobox (the WAI-ARIA editable combobox with list autocomplete): a text input that opens
/// a listbox of suggestions,
/// <c>&lt;Combobox @bind-Query="query"&gt;&lt;ComboboxInput /&gt;&lt;ComboboxContent&gt;&lt;ComboboxItem Value="a"&gt;…&lt;/ComboboxItem&gt;&lt;ComboboxEmpty&gt;…&lt;/ComboboxEmpty&gt;&lt;/ComboboxContent&gt;&lt;/Combobox&gt;</c>.
/// Headless: it renders the structure, ARIA and <c>data-*</c> state, and leaves the looks to the app or a design system.
/// </summary>
/// <remarks>
/// <para>The caller filters: <see cref="Query"/> is the text in the input, and the caller renders the
/// <see cref="ComboboxItem"/>s that match it (synchronously, or after fetching them). The primitive does not hide
/// options itself.</para>
/// <para>Uncontrolled, it keeps its own value, starting from <see cref="DefaultValue"/>. Controlled, the caller
/// passes <see cref="Value"/> (in a template, <c>@bind-Value</c>) and owns it. Either way
/// <see cref="OnValueChange"/> reports a value the user picked or cleared (the empty string).
/// <see cref="Open"/>, <see cref="DefaultOpen"/> and <see cref="OnOpenChange"/> do the same for the list.</para>
/// <para>The focus stays in the input. The highlighted option is pointed at with <c>aria-activedescendant</c> and has
/// <c>data-highlighted</c>. Typing opens the list and highlights the first option. ArrowDown and ArrowUp open the
/// list (on the selected option) and move; Alt+ArrowDown opens it without highlighting, Alt+ArrowUp closes it. While
/// it is open Home, End, PageUp and PageDown move too. Enter picks the highlighted option, Escape closes the list and
/// a second Escape clears the input and the value. A click on the input opens the list.</para>
/// <para>When the input loses the focus, its text is committed: an option whose text is exactly the input's text is
/// picked; otherwise, with <see cref="AllowCustomValue"/> the text becomes the value, and without it the input goes
/// back to the selected option's text. An empty input clears the value.</para>
/// <para>With <see cref="Name"/> set it renders a visually hidden <c>&lt;input&gt;</c> after its content, so a
/// native form submits the value (not the text) and <see cref="Required"/> takes part in the browser's validation.
/// When the form is reset, the value goes back to the one the combobox started with (<see cref="DefaultValue"/>, or a
/// controlled <see cref="Value"/>'s value when it was built), reported through <see cref="OnValueChange"/>, and the
/// input shows its text. Without <see cref="Name"/> a reset cannot be noticed.</para>
/// </remarks>
public sealed class Combobox : Component
{
    /// <summary>The selected value, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<string?>? Value { get; set; }

    /// <summary>The initial value when <see cref="Value"/> is not set. Null or empty means nothing is selected.</summary>
    public string? DefaultValue { get; set; }

    /// <summary>
    /// Called with the new value when the user picks an option, commits a custom value or clears the input (empty
    /// string), or when a form reset puts the initial value back.
    /// </summary>
    public Action<string>? OnValueChange { get; set; }

    /// <summary>
    /// The text in the input, owned by the caller: pass it to filter the options by it. Leave it null to let the
    /// component keep its own. Picking an option sets it to the option's text.
    /// </summary>
    public Signal<string>? Query { get; set; }

    /// <summary>The open state of the list, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial open state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the list.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    /// <summary>Disables the input (and the hidden form input): the list cannot be opened and the value is not submitted.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>
    /// Text that matches no option becomes the value when the input loses the focus (or on Enter with no option
    /// highlighted). Off, the input goes back to the selected option's text.
    /// </summary>
    public bool AllowCustomValue { get; set; }

    /// <summary>A value is required: <c>aria-required</c> on the input and <c>required</c> on the form input.</summary>
    public bool Required { get; set; }

    /// <summary>The form field name. When set, a hidden input carries the value in a native form submit, and a reset of the form resets the value.</summary>
    public string? Name { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var disabled = Disabled;
        var state = new ComboboxState(
            UseId("combobox"), Value ?? new Signal<string?>(DefaultValue), Query ?? new Signal<string>(""),
            Open ?? new Signal<bool>(DefaultOpen), () => disabled.Value, Required, AllowCustomValue,
            OnValueChange, OnOpenChange);
        Provide(ComboboxState.Context, state);

        return Div(
            Attr("data-state", state.DataState),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent,
            Name is { } name
                ? (Content)HiddenFormInput.Render(
                    name, state.Required, state.Disabled, () => state.Value.Value, () => state.Input, state.Rewrite, state.Reset)
                : Spread());
    }
}

/// <summary>
/// A <c>&lt;label&gt;</c> for the <see cref="ComboboxInput"/>. It names the input and the list (the list's
/// <c>aria-labelledby</c> points at it). Without one, give both an <c>aria-label</c>.
/// </summary>
public sealed class ComboboxLabel : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(ComboboxState.Context);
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
/// The text input (<c>role="combobox"</c>), and the anchor the <see cref="ComboboxContent"/> is placed next to. Its
/// value is the combobox's <see cref="Combobox.Query"/>.
/// </summary>
/// <remarks>
/// <para>It has <c>aria-expanded</c>, <c>aria-controls</c>, <c>aria-activedescendant</c> (the highlighted option
/// while the list is open), <c>data-state</c> (<c>open</c> or <c>closed</c>) and <c>data-disabled</c>. Its
/// <c>id</c> is generated (the <see cref="ComboboxLabel"/> points at it); <c>autocomplete="off"</c> keeps the
/// browser's own suggestions away.</para>
/// <para>Of its keydown default actions only ArrowUp and ArrowDown (also with Alt) are cancelled, so they don't move
/// the caret or scroll the page, and typing and editing work. Home, End, PageUp and PageDown move in the open list and
/// also move the caret, and Enter in a <c>&lt;form&gt;</c> also submits it, as they keep their default actions
/// while the list is closed.</para>
/// </remarks>
public sealed class ComboboxInput : Component
{
    protected override Node Build()
    {
        var state = Use(ComboboxState.Context);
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
            OnClick(() => state.SetOpen(true, ComboboxState.HighlightSelected)));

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
/// The list (<c>role="listbox"</c>) in the top layer, placed under the <see cref="ComboboxInput"/>. By default it is
/// at least as wide as the input and no taller than the room on its side (it scrolls); <c>data-side</c> and
/// <c>data-align</c> tell where it ended up, and the CSS variables of <see cref="PopoverContent"/> are set on it.
/// </summary>
/// <remarks>
/// It is a manual popover: the combobox closes it itself, when the input loses the focus or on Escape. A press on it
/// does not take the focus from the input. Its <c>id</c> is generated, so the input can point at it.
/// </remarks>
public sealed class ComboboxContent : Component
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
        var state = Use(ComboboxState.Context);

        // Manual: an auto popover would close on the press that puts the caret in the input. The focus stays in the
        // input, so nothing is focused when the list opens or given back when it closes.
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

            // A script layer on the dismiss-layer stack: Escape closes the list when it is the top layer.
            OnDismiss = () => state.SetOpen(false, ComboboxState.HighlightSelected),
            OnShown = () => state.Active()?.Element.ScrollIntoView("nearest"),
        };

        return panel.Render(
            new Content[]
            {
                Attr("role", "listbox"),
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
/// <c>unchecked</c>) for the selected value, <c>data-highlighted</c> while it is the input's active descendant, and
/// <c>data-disabled</c>. Its <c>id</c> is generated, so the input can point at it.
/// </summary>
/// <remarks>
/// <para>Its text, which goes into the input when it is picked, is <see cref="TextValue"/>, or <see cref="Value"/>
/// when that is not set: the primitive cannot read the text of its content (issue #83).</para>
/// <para>The arrow keys move through the options in the order they are shown, and the option highlighted while typing is
/// the first enabled one shown, also when a keyed <c>@foreach</c> keeps some options and builds others. Results that
/// arrive after the query changed can hold the same options in a new order, which only moves the rows: key those by the
/// result they came with too (<c>@key="(resultNumber, item.Id)"</c>), so each result builds them again.</para>
/// </remarks>
public sealed class ComboboxItem : Component
{
    /// <summary>The value the option selects. Unique within the combobox.</summary>
    public string Value { get; set; } = "";

    /// <summary>The option's text, put in the input when it is picked. Defaults to <see cref="Value"/>.</summary>
    public string? TextValue { get; set; }

    /// <summary>Disables the option: it cannot be picked, and the keys skip it.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(ComboboxState.Context);
        var list = state.Listbox;
        var item = new ListboxItem(Value, TextValue, Disabled, UseId("combobox-option"));
        bool Selected() => state.Value.Value == item.Value;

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

        // Only a combobox with groups looks for one: without groups an option costs nothing more.
        if (state.HasGroups && Use(ComboboxGroupState.Context) is { } group && group.Owner == state)
        {
            group.Add();
            OnCleanup(group.Remove);
        }

        return item.Element;
    }
}

/// <summary>
/// A group of options (<c>role="group"</c>) in the <see cref="ComboboxContent"/>, labelled by the
/// <see cref="ComboboxGroupLabel"/> in it. It is <c>hidden</c> while none of its options are built, so a group the
/// query filters out does not leave its heading behind.
/// </summary>
/// <remarks>
/// The arrow keys move through the options in the order they are shown, across the groups, and the option highlighted
/// while typing is the first enabled one shown. Key the groups of results that arrive after the query changed as
/// <see cref="ComboboxItem"/> describes.
/// </remarks>
public sealed class ComboboxGroup : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(ComboboxState.Context);
        state.HasGroups = true;
        var group = new ComboboxGroupState(state, UseId("combobox-group") + "-label");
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
/// The heading of a <see cref="ComboboxGroup"/>: the group's <c>aria-labelledby</c> points at it. It is not an option,
/// so the keys skip it. (<see cref="ComboboxLabel"/> names the input.)
/// </summary>
public sealed class ComboboxGroupLabel : Component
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

internal sealed class ComboboxGroupState
{
    public static readonly Context<ComboboxGroupState?> Context = new("NetWasm.UI.Primitives.ComboboxGroup", null);

    private int count;

    public ComboboxGroupState(object owner, string labelId)
    {
        Owner = owner;
        LabelId = labelId;
    }

    /// <summary>
    /// The combobox (a ComboboxState or MultiComboboxState) the group is in: an option of a combobox nested in the
    /// group is not the group's.
    /// </summary>
    public object Owner { get; }

    public string LabelId { get; }

    public Signal<bool> HasLabel { get; } = new(false);

    /// <summary>Whether any of the group's options are built. Written only when that changes.</summary>
    public Signal<bool> HasOptions { get; } = new(false);

    public void Add()
    {
        if (++count == 1)
        {
            HasOptions.Value = true;
        }
    }

    public void Remove()
    {
        if (--count == 0)
        {
            HasOptions.Value = false;
        }
    }
}

/// <summary>
/// Shown in the <see cref="ComboboxContent"/> while it has no options, such as "No results". It is not an option, so
/// the keys skip it; it is <c>hidden</c> while there are options.
/// </summary>
public sealed class ComboboxEmpty : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(ComboboxState.Context);
        return Div(
            Attr("hidden", () => state.Listbox.TrackedCount() == 0 ? null : ""),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>What the parts of <see cref="Combobox"/> share. Internal: callers talk to the components only.</summary>
internal sealed class ComboboxState
{
    public static readonly Context<ComboboxState> Context = new("NetWasm.UI.Primitives.Combobox");

    // What is highlighted while the user has not moved to an option (Listbox.Highlighted is null).
    public const int HighlightNone = 0;
    public const int HighlightSelected = 1;
    public const int HighlightFirst = 2;

    private readonly Action<string>? onValueChange;
    private readonly Action<bool>? onOpenChange;
    private readonly bool allowCustomValue;
    private readonly Signal<int> autoHighlight = new(HighlightSelected);

    // What a form reset goes back to: the value at the start.
    private readonly string? initialValue;

    public ComboboxState(
        string id, Signal<string?> value, Signal<string> query, Signal<bool> open, Func<bool> disabled, bool required,
        bool allowCustomValue, Action<string>? onValueChange, Action<bool>? onOpenChange)
    {
        InputId = id + "-input";
        ContentId = id + "-content";
        LabelId = id + "-label";
        Value = value;
        initialValue = value.Peek();
        Query = query;
        Open = open;
        Disabled = disabled;
        Required = required;
        this.allowCustomValue = allowCustomValue;
        this.onValueChange = onValueChange;
        this.onOpenChange = onOpenChange;

        _ = new Effect(SyncText);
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

    public Signal<string?> Value { get; }

    public Signal<string> Query { get; }

    public Signal<bool> Open { get; }

    public Func<bool> Disabled { get; }

    public bool Required { get; }

    public Signal<bool> HasLabel { get; } = new(false);

    public Listbox Listbox { get; } = new(focusOptions: false);

    public Element? Input { get; set; }

    /// <summary>Set by the first <see cref="ComboboxGroup"/>; until then the options do not look for a group.</summary>
    public bool HasGroups { get; set; }

    /// <summary>Read by the value bindings of the input and the form input; bumping it writes them again.</summary>
    public Signal<int> Rewrite { get; } = new(0);

    /// <summary>The selected option's text: what the input goes back to when its text is not committed.</summary>
    public string SelectedText { get; private set; } = "";

    // The value SelectedText was derived from; null before the first run.
    private string? syncedValue;

    // The unbuilt value the query was emptied for.
    private string? clearedFor;

    public string DataState() => Open.Value ? "open" : "closed";

    /// <summary>The highlighted option: the one the user moved to, else the one <see cref="autoHighlight"/> picks.</summary>
    public ListboxItem? Active()
    {
        if (Listbox.Highlighted.Value is { } highlighted)
        {
            return highlighted;
        }

        return autoHighlight.Value switch
        {
            HighlightSelected => Listbox.Active(Value.Value),
            HighlightFirst => Listbox.Active(null),
            _ => null,
        };
    }

    public string? ActiveDescendant() => Open.Value ? Active()?.Id : null;

    /// <summary>A value the user picked, committed or cleared: sets it and reports it, if it is a change.</summary>
    public void SetValue(string value)
    {
        if ((Value.Peek() ?? "") == value)
        {
            return;
        }

        Value.Value = value;
        onValueChange?.Invoke(value);
    }

    /// <summary>
    /// The form was reset: puts the initial value back and reports it, if it is a change, and the input shows its
    /// text. For a new value the query is emptied first, so an option the typed text filtered out is built again and
    /// SyncText sets its text.
    /// </summary>
    public void Reset()
    {
        if ((Value.Peek() ?? "") == (initialValue ?? ""))
        {
            SetQuery(SelectedText);
            return;
        }

        SetQuery("");
        Value.Value = initialValue;
        onValueChange?.Invoke(initialValue ?? "");
    }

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

    /// <summary>Picks <paramref name="item"/>: sets the value, puts its text in the input and closes the list.</summary>
    public void Pick(ListboxItem item)
    {
        SetValue(item.Value);
        SelectedText = item.Text;
        syncedValue = item.Value;
        SetQuery(item.Text);
        SetOpen(false, HighlightSelected);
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
                    SetOpen(true, e.Alt ? HighlightNone : HighlightSelected);
                }
                else if (!e.Alt)
                {
                    Move(e.Key);
                }

                return;
            case "ArrowUp":
                if (e.Alt)
                {
                    SetOpen(false, HighlightSelected);
                }
                else if (!open)
                {
                    SetOpen(true, HighlightSelected);
                    if (Listbox.Find(Value.Peek()) is not { IsDisabled: false })
                    {
                        Move("End");
                    }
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
                    return;
                }

                Commit();
                SetOpen(false, HighlightSelected);
                return;
            case "Escape":
                // Open: the dismiss-layer stack closes the list, or a layer above it.
                if (open)
                {
                    return;
                }

                // Closed: clear the text and the value, and keep the Escape from closing a dialog around it.
                if (Query.Peek().Length > 0 || !string.IsNullOrEmpty(Value.Peek()))
                {
                    DismissLayer.EscapeHandled();
                }

                SetQuery("");
                SetValue("");
                return;
        }
    }

    public void OnFocusOut(DomEvent e)
    {
        SetOpen(false, HighlightSelected);
        Commit();
    }

    /// <summary>
    /// Settles the input's text: an option with exactly that text is picked; otherwise the text becomes the value
    /// (with AllowCustomValue) or the input goes back to the selected option's text. An empty input clears the value.
    /// </summary>
    public void Commit()
    {
        var text = Query.Peek();
        if (text.Length == 0)
        {
            SetValue("");
            return;
        }

        if (Listbox.FindByText(text) is { } match)
        {
            SetValue(match.Value);
            SelectedText = match.Text;
            syncedValue = match.Value;
            return;
        }

        if (allowCustomValue)
        {
            SetValue(text);
            return;
        }

        SetQuery(SelectedText);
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

    // Keeps the input's text in step with a value set from outside (DefaultValue, a controlled Value) once its option
    // is built. While the option is filtered out the text it had is kept, so typing is not overwritten. For a new value
    // whose option is not built (the query could be filtering it out) the query is emptied, unless custom values are
    // allowed: then the value is its own text.
    private void SyncText()
    {
        var value = Value.Value ?? "";
        var item = Listbox.Find(value);
        var first = syncedValue is null;
        string text;
        if (value.Length == 0)
        {
            text = "";
        }
        else if (item is not null)
        {
            text = item.Text;
        }
        else if (value == syncedValue)
        {
            return;
        }
        else if (!allowCustomValue)
        {
            // Until the option is built, leaving the input goes back to an empty text. The text is emptied once per
            // value, so a filter that hides the option lets go of it (and later typing is not wiped).
            SelectedText = "";
            if (clearedFor != value)
            {
                clearedFor = value;
                SetQuery("");
            }

            return;
        }
        else
        {
            text = value;
        }

        if (value == syncedValue && text == SelectedText)
        {
            return;
        }

        syncedValue = value;
        SelectedText = text;

        // An empty value at the start leaves a caller's initial query alone.
        if (!(first && value.Length == 0))
        {
            SetQuery(text);
        }
    }
}
