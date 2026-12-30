using System;
using System.Diagnostics;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound select (the WAI-ARIA select-only combobox): a button that opens a listbox,
/// <c>&lt;Select&gt;&lt;SelectTrigger&gt;&lt;SelectValue /&gt;&lt;/SelectTrigger&gt;&lt;SelectContent&gt;&lt;SelectItem Value="a"&gt;…&lt;/SelectItem&gt;&lt;/SelectContent&gt;&lt;/Select&gt;</c>.
/// Headless: it renders the structure, ARIA and <c>data-*</c> state, and leaves the looks to the app or a design system.
/// </summary>
/// <remarks>
/// <para>Uncontrolled, it keeps its own value, starting from <see cref="DefaultValue"/>. Controlled, the caller
/// passes <see cref="Value"/> (in a template, <c>@bind-Value</c>) and owns it. Either way
/// <see cref="OnValueChange"/> reports a value the user picked. <see cref="Open"/>, <see cref="DefaultOpen"/> and
/// <see cref="OnOpenChange"/> do the same for the list.</para>
/// <para>The list is real DOM focus with a roving <c>tabindex</c>: the highlighted option has the focus, as in a
/// menu. The trigger opens it with a click, Enter, Space, ArrowDown or ArrowUp; typing on the closed trigger picks
/// the next matching option without opening it. In the list, the arrow keys, Home, End, PageUp and PageDown move,
/// typing jumps to a matching option, Enter, Space and Tab pick the option and close, and Escape closes.</para>
/// <para>With <see cref="Name"/> set it renders a visually hidden <c>&lt;input&gt;</c> after its content, so a
/// native form submits the value and <see cref="Required"/> takes part in the browser's validation. When the form
/// is reset, the value goes back to the one the select started with (<see cref="DefaultValue"/>, or a controlled
/// <see cref="Value"/>'s value when it was built), reported through <see cref="OnValueChange"/>.</para>
/// </remarks>
public sealed class Select : Component
{
    /// <summary>The selected value, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<string?>? Value { get; set; }

    /// <summary>The initial value when <see cref="Value"/> is not set. Null or empty shows the placeholder.</summary>
    public string? DefaultValue { get; set; }

    /// <summary>
    /// Called with the new value when the user picks an option, or when a form reset puts the initial value back
    /// (the empty string when there was none).
    /// </summary>
    public Action<string>? OnValueChange { get; set; }

    /// <summary>The open state of the list, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial open state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user opens or closes the list.</summary>
    public Action<bool>? OnOpenChange { get; set; }

    /// <summary>Disables the trigger (and the hidden form input): the list cannot be opened and the value is not submitted.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>A value is required: <c>aria-required</c> on the trigger and <c>required</c> on the form input.</summary>
    public bool Required { get; set; }

    /// <summary>The form field name. When set, a hidden input carries the value in a native form submit, and a reset of the form resets the value.</summary>
    public string? Name { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var disabled = Disabled;
        var state = new SelectState(
            UseId("select"), Value ?? new Signal<string?>(DefaultValue), Open ?? new Signal<bool>(DefaultOpen),
            () => disabled.Value, Required, OnValueChange, OnOpenChange);
        Provide(SelectState.Context, state);

        // Whoever opened or closed it (the user, or the caller through Open), typeahead reads the options' text afresh:
        // the open list keeps what it read for one opening, the closed trigger for one typed search.
        _ = new Effect(() =>
        {
            _ = state.Open.Value;
            state.Listbox.ForgetTexts();
        });
        _ = new Effect(() => state.Listbox.MarkActive(state.Listbox.Active(state.Value.Value)));

        return Div(
            Attr("data-state", state.DataState),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            Splat(Attributes, baseStyle: "display:contents"),
            ChildContent is null ? Spread() : ChildContent,
            Name is { } name
                ? (Content)HiddenFormInput.Render(
                    name, state.Required, state.Disabled, () => state.Value.Value, () => state.Trigger, state.Rewrite, state.Reset)
                : Spread());
    }
}

/// <summary>
/// The button that opens the list (<c>role="combobox"</c>), and the anchor the <see cref="SelectContent"/> is placed
/// next to. Put a <see cref="SelectValue"/> in it. Give it an accessible name with <c>aria-label</c>,
/// <c>aria-labelledby</c> or a <c>&lt;label for&gt;</c> pointing at its <c>id</c>.
/// </summary>
/// <remarks>
/// It has <c>data-state</c> (<c>open</c> or <c>closed</c>), <c>data-placeholder</c> while nothing is selected and
/// <c>data-disabled</c>. Its <c>id</c> is generated unless you set one; the list is labelled by it, so if you set your
/// own <c>id</c>, label the <see cref="SelectContent"/> too.
/// </remarks>
public sealed class SelectTrigger : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(SelectState.Context);

        // Space on a button clicks it on keyup. When the Space was part of typeahead ("New York"), that click must not
        // open the list.
        var suppressClick = false;
        var trigger = Button(
            Type("button"),
            Id(state.TriggerId),
            Attr("role", "combobox"),
            Attr("aria-haspopup", "listbox"),
            Attr("aria-expanded", () => state.Open.Value ? "true" : "false"),
            Attr("aria-controls", state.ContentId),
            Attr("aria-autocomplete", "none"),
            state.Required ? (Content)Attr("aria-required", "true") : Spread(),

            // As on PopoverTrigger: the browser knows the button belongs to the panel, so a click on it is not a
            // click outside; the click handler cancels the native toggle and decides itself.
            Attr("popovertarget", state.ContentId),
            Attr("data-state", state.DataState),
            Attr("data-placeholder", () => state.HasValue() ? null : ""),
            Attr("disabled", () => state.Disabled() ? "" : null),
            Attr("data-disabled", () => state.Disabled() ? "" : null),
            Splat(Attributes),
            On("pointerdown", () => suppressClick = false),
            On("click", () =>
            {
                if (suppressClick)
                {
                    suppressClick = false;
                    return;
                }

                if (!state.Disabled())
                {
                    state.SetOpen(!state.Open.Peek());
                }
            }, ListenerFlags.PreventDefault),
            // ArrowDown and ArrowUp open the list instead of scrolling the page. Space is not prevented: it clicks the
            // trigger (which opens the list) unless typeahead is under way.
            On("keydown", e =>
            {
                suppressClick = false;
                if (state.Disabled() || state.Open.Peek() || e.Ctrl || e.Alt || e.Meta)
                {
                    return;
                }

                if (e.Key is "ArrowDown" or "ArrowUp")
                {
                    state.SetOpen(true);
                    return;
                }

                var list = state.Listbox;
                list.SortByDom();

                // The keys of one typed search read each option's rendered text once, as the open list does for one
                // opening; a search that starts over (nothing typed yet, or the typeahead timed out) reads it afresh.
                var typeahead = state.TriggerTypeahead;
                var now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
                if (typeahead.Search.Length == 0 || now - state.TriggerKeyAt > typeahead.Timeout)
                {
                    list.ForgetTexts();
                }

                var before = typeahead.Search;
                var to = typeahead.Next(e.Key, list.IndexOf(list.Find(state.Value.Peek())), list.Count, list.KeptTextAt, list.IsDisabled, now);

                // Next builds a new Search string exactly when it takes the key, which is when its own clock restarts.
                if (!ReferenceEquals(typeahead.Search, before))
                {
                    state.TriggerKeyAt = now;
                }
                suppressClick = e.Key == " " && typeahead.Search.Length > 0;
                if (to >= 0)
                {
                    state.SetValue(list[to].Value);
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
/// The selected option's text in the trigger, or <see cref="Placeholder"/> while nothing is selected. The text is the
/// option's <see cref="SelectItem.TextValue"/>, else its content when that is only text, else its
/// <see cref="SelectItem.Value"/>: rich content is not copied.
/// </summary>
public sealed class SelectValue : Component
{
    /// <summary>Shown while no value is selected. The trigger has <c>data-placeholder</c> then.</summary>
    public string? Placeholder { get; set; }

    protected override Node Build()
    {
        var state = Use(SelectState.Context);
        var placeholder = Placeholder ?? "";
        return Span(
            Splat(Attributes),
            Text(() => state.SelectedText() ?? placeholder));
    }
}

/// <summary>
/// The list (<c>role="listbox"</c>) in the top layer, placed under the <see cref="SelectTrigger"/>. By default it is at
/// least as wide as the trigger and no taller than the room on its side (it scrolls); <c>data-side</c> and
/// <c>data-align</c> tell where it ended up, and the CSS variables of <see cref="PopoverContent"/> are set on it.
/// </summary>
/// <remarks>
/// While the list is open its keydown default actions are cancelled, so the arrow keys and Space do not scroll the page.
/// That is why Tab picks the option and returns focus to the trigger instead of moving on (see issue #78), and why the
/// list is no place for a text field.
/// </remarks>
public sealed class SelectContent : Component
{
    /// <summary>The side of the trigger to place the list on: <c>bottom</c> (default), <c>top</c>, <c>right</c> or <c>left</c>.</summary>
    public string Side { get; set; } = "bottom";

    /// <summary>How to line the list up with the trigger: <c>start</c> (default), <c>center</c> or <c>end</c>.</summary>
    public string Align { get; set; } = "start";

    /// <summary>The gap between the trigger and the list, in pixels.</summary>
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
        var state = Use(SelectState.Context);

        // AutoFocus moves focus to the first tabbable element: with the roving tabindex, the selected option.
        var panel = new AnchoredPanel(state.Open, () => state.Trigger)
        {
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
            AlignOffset = AlignOffset,
            CollisionPadding = CollisionPadding,
            AvoidCollisions = AvoidCollisions,
            OnDismiss = () => state.SetOpen(false),
            OnEscape = state.Close,
        };

        return panel.Render(
            new Content[]
            {
                Attr("role", "listbox"),
                Attr("aria-labelledby", state.TriggerId),
                Attr("data-state", state.DataState),
                Splat(Attributes, baseStyle: "min-width:var(--nwui-anchor-width);max-height:var(--nwui-available-height)"),

                // After the caller's attributes: the trigger's popovertarget and aria-controls point at this id.
                Id(state.ContentId),

                // Every key is cancelled, so this handles Escape and Tab too, and typeahead takes any printable key.
                On("keydown", state.OnListKeyDown, ListenerFlags.PreventDefault),
            },
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// An option (<c>role="option"</c>) with <c>aria-selected</c>, <c>data-state</c> (<c>checked</c> or
/// <c>unchecked</c>), <c>data-highlighted</c> while it has the focus, and <c>data-disabled</c>.
/// </summary>
/// <remarks>
/// Its text for typeahead and for <see cref="SelectValue"/> is <see cref="TextValue"/> when set. Otherwise content
/// that is only text (<c>&lt;SelectItem Value="fr"&gt;France&lt;/SelectItem&gt;</c>, a <see cref="Slot(string)"/>) is the
/// text for both. Other content is read from the DOM for typeahead (<see cref="Element.GetText"/>: without
/// <c>aria-hidden</c> parts such as icons), and <see cref="SelectValue"/> shows <see cref="Value"/>; set
/// <see cref="TextValue"/> to show a better text there. Without content, the option shows its <see cref="Value"/>.
/// </remarks>
public sealed class SelectItem : Component
{
    /// <summary>The value the option selects. Unique within the select.</summary>
    public string Value { get; set; } = "";

    /// <summary>
    /// The option's text for typeahead and <see cref="SelectValue"/>, for content that is not only text. Defaults to the
    /// content's text when that is only text, else to the rendered text for typeahead and <see cref="Value"/> for
    /// <see cref="SelectValue"/>.
    /// </summary>
    public string? TextValue { get; set; }

    /// <summary>Disables the option: it cannot be picked, and the keys and typeahead skip it.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    [SlotText]
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(SelectState.Context);
        var list = state.Listbox;
        // Content that is only text (<SelectItem Value="fr">France</SelectItem>) is the text, here and in SelectValue;
        // other content is read from the DOM for typeahead.
        var text = TextValue ?? TrimAscii(ChildContent?.Text);
        var item = new ListboxItem(Value, text, Disabled, readsText: text is null && ChildContent is not null);
        bool Selected() => state.Value.Value == item.Value;

        item.Element = Div(
            Attr("role", "option"),
            Attr("aria-selected", () => Selected() ? "true" : "false"),
            Attr("tabindex", () => item.IsActive.Value ? "0" : "-1"),
            Attr("data-state", () => Selected() ? "checked" : "unchecked"),
            Attr("data-highlighted", () => state.Open.Value && item.IsActive.Value ? "" : null),
            Attr("aria-disabled", () => item.IsDisabled ? "true" : null),
            Attr("data-disabled", () => item.IsDisabled ? "" : null),
            Splat(Attributes),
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
                    item.Element.Focus();
                }
            }),
            On("focusin", () =>
            {
                if (!item.IsDisabled)
                {
                    list.Highlighted.Value = item;
                }
            }),
            ChildContent is null ? Text(item.Text) : ChildContent);

        list.Register(item);
        OnCleanup(() => list.Unregister(item));
        return item.Element;
    }

    // Template text keeps the white space around it (<SelectItem>\n    France\n</SelectItem>); ASCII only, which needs
    // no Unicode tables.
    private static string? TrimAscii(string? text)
    {
        if (text is null)
        {
            return null;
        }

        int start = 0, end = text.Length;
        while (start < end && text[start] <= ' ')
        {
            start++;
        }

        while (end > start && text[end - 1] <= ' ')
        {
            end--;
        }

        return start == 0 && end == text.Length ? text : text.Substring(start, end - start);
    }
}

/// <summary>A group of options (<c>role="group"</c>), labelled by the <see cref="SelectLabel"/> in it.</summary>
public sealed class SelectGroup : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var group = new SelectGroupState(UseId("select-group") + "-label");
        Provide(SelectGroupState.Context, group);
        return Div(
            Attr("role", "group"),
            Attr("aria-labelledby", () => group.HasLabel.Value ? group.LabelId : null),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>The heading of a <see cref="SelectGroup"/>; not an option, so the keys skip it.</summary>
public sealed class SelectLabel : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var group = Use(SelectGroupState.Context);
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

/// <summary>A visual divider between options or groups, hidden from assistive technology.</summary>
public sealed class SelectSeparator : Component
{
    protected override Node Build() => Div(Attr("aria-hidden", "true"), Splat(Attributes));
}

internal sealed class SelectGroupState
{
    public static readonly Context<SelectGroupState?> Context = new("NetWasm.UI.Primitives.SelectGroup", null);

    public SelectGroupState(string labelId)
    {
        LabelId = labelId;
    }

    public string LabelId { get; }

    public Signal<bool> HasLabel { get; } = new(false);
}

/// <summary>What the parts of <see cref="Select"/> share. Internal: callers talk to the components only.</summary>
internal sealed class SelectState
{
    public static readonly Context<SelectState> Context = new("NetWasm.UI.Primitives.Select");

    private readonly Action<string>? onValueChange;
    private readonly Action<bool>? onOpenChange;

    // What a form reset goes back to: the value at the start.
    private readonly string? initialValue;

    public SelectState(
        string id, Signal<string?> value, Signal<bool> open, Func<bool> disabled, bool required,
        Action<string>? onValueChange, Action<bool>? onOpenChange)
    {
        TriggerId = id + "-trigger";
        ContentId = id + "-content";
        Value = value;
        initialValue = value.Peek();
        Open = open;
        Disabled = disabled;
        Required = required;
        this.onValueChange = onValueChange;
        this.onOpenChange = onOpenChange;
    }

    public string TriggerId { get; }

    public string ContentId { get; }

    public Signal<string?> Value { get; }

    public Signal<bool> Open { get; }

    public Func<bool> Disabled { get; }

    public bool Required { get; }

    public Listbox Listbox { get; } = new();

    public Element? Trigger { get; set; }

    /// <summary>Read by the form input's value binding; bumping it writes the value again.</summary>
    public Signal<int> Rewrite { get; } = new(0);

    /// <summary>Typeahead on the closed trigger, which picks the value directly; the list has its own.</summary>
    public Typeahead TriggerTypeahead { get; } = new();

    /// <summary>When <see cref="TriggerTypeahead"/> last took a key, in its clock's milliseconds.</summary>
    public double TriggerKeyAt { get; set; }

    public string DataState() => Open.Value ? "open" : "closed";

    public bool HasValue() => !string.IsNullOrEmpty(Value.Value);

    /// <summary>The selected option's text, the value itself when no option has it, or null when nothing is selected.</summary>
    public string? SelectedText()
    {
        var value = Value.Value;
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return Listbox.Find(value)?.Text ?? value;
    }

    /// <summary>A value the user picked: sets it and reports it, if it is a change.</summary>
    public void SetValue(string value)
    {
        if (Value.Peek() == value)
        {
            return;
        }

        Value.Value = value;
        onValueChange?.Invoke(value);
    }

    /// <summary>The form was reset: puts the initial value back and reports it, if it is a change.</summary>
    public void Reset()
    {
        if ((Value.Peek() ?? "") == (initialValue ?? ""))
        {
            return;
        }

        Value.Value = initialValue;
        onValueChange?.Invoke(initialValue ?? "");
    }

    /// <summary>A change the user made: sets the state and reports it, if it is a change.</summary>
    public void SetOpen(bool value)
    {
        if (Open.Peek() == value)
        {
            return;
        }

        // Opening starts on the selected option; Listbox.Active falls back to it while nothing is highlighted, or to
        // the first enabled option shown.
        if (value)
        {
            Listbox.SortByDom();
        }

        Listbox.Highlighted.Value = null;
        Listbox.Typeahead.Reset();
        TriggerTypeahead.Reset();
        Open.Value = value;
        onOpenChange?.Invoke(value);
    }

    /// <summary>Picks <paramref name="item"/>, closes the list and gives the focus back to the trigger.</summary>
    public void Pick(ListboxItem? item)
    {
        if (item is not null && !item.IsDisabled)
        {
            SetValue(item.Value);
        }

        Close();
    }

    public void Close()
    {
        SetOpen(false);
        Trigger?.Focus();
    }

    public void OnListKeyDown(DomEvent e)
    {
        var list = Listbox;
        list.SortByDom();
        var active = list.Active(Value.Peek());
        switch (e.Key)
        {
            case "Escape":
                // Prevented, so the browser closes nothing: the dismiss-layer stack closes the top layer, this list
                // (OnEscape: Close) or a tooltip open above it.
                DismissLayer.EscapeCancelled();
                return;
            case "Tab":
            case "Enter":
                Pick(active);
                return;
        }

        if (e.Ctrl || e.Alt || e.Meta)
        {
            return;
        }

        var from = list.IndexOf(active);
        var to = list.Navigate(e.Key, from);
        if (to < 0)
        {
            to = list.Typeahead.Next(e.Key, from, list.Count, list.KeptTextAt, list.IsDisabled);
            if (to < 0 && e.Key == " " && list.Typeahead.Search.Length == 0)
            {
                Pick(active);
                return;
            }
        }

        if (to >= 0)
        {
            list.MoveTo(to);
        }
    }
}
