using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// The root of a compound command menu (cmdk): a search input and a list of commands that is always shown,
/// <c>&lt;Command&gt;&lt;CommandInput /&gt;&lt;CommandList&gt;&lt;CommandGroup Heading="…"&gt;&lt;CommandItem Value="…" OnSelect="…"&gt;…&lt;/CommandItem&gt;&lt;/CommandGroup&gt;&lt;CommandEmpty&gt;…&lt;/CommandEmpty&gt;&lt;/CommandList&gt;&lt;/Command&gt;</c>.
/// Headless: it renders the structure, ARIA and <c>data-*</c> state, and leaves the looks to the app or a design system.
/// </summary>
/// <remarks>
/// <para>It has no popover of its own: put it in a page, a <see cref="Popover"/>, or a dialog
/// (<see cref="CommandDialog"/>).</para>
/// <para>By default it filters: an item is <c>hidden</c> unless its <see cref="CommandItem.Value"/> or one of its
/// <see cref="CommandItem.Keywords"/> contains the search text, ignoring case as
/// <see cref="StringComparison.OrdinalIgnoreCase"/> does (in any script, with no culture). Groups with no item left and separators are hidden too. With
/// <see cref="ShouldFilter"/> off the caller filters: it renders the items that match <see cref="Search"/>.</para>
/// <para>The focus stays in the input. The highlighted item is pointed at with <c>aria-activedescendant</c> and has
/// <c>aria-selected="true"</c> and <c>data-highlighted</c>; it is the first enabled item until the user moves.
/// ArrowDown, ArrowUp, Home, End, PageUp and PageDown move (skipping disabled and hidden items, without wrapping),
/// Enter runs the highlighted item's <see cref="CommandItem.OnSelect"/>, and so does a click.</para>
/// </remarks>
public sealed class Command : Component
{
    /// <summary>The text in the input, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<string>? Search { get; set; }

    /// <summary>Hide the items that do not match the search. On by default; off, the caller filters.</summary>
    public bool ShouldFilter { get; set; } = true;

    /// <summary>The accessible name of the input and the list (<c>aria-label</c>).</summary>
    public string? Label { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = new CommandState(UseId("command"), Search ?? new Signal<string>(""), ShouldFilter, Label);
        Provide(CommandState.Context, state);
        return Div(
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// The search input (<c>role="combobox"</c> with <c>aria-expanded="true"</c>, as the list is always shown). Its value
/// is the command's <see cref="Command.Search"/>.
/// </summary>
/// <remarks>
/// The keys that move in the list or pick an item (ArrowUp, ArrowDown, Home, End, PageUp, PageDown and Enter, with no
/// Ctrl, Alt or Meta) have their keydown default actions cancelled, so they don't move the caret, scroll the page or
/// submit a <c>&lt;form&gt;</c>. Typing, editing and every other key work as usual.
/// </remarks>
public sealed class CommandInput : Component
{
    protected override Node Build()
    {
        var state = Use(CommandState.Context);
        return Input(
            Type("text"),
            Attr("role", "combobox"),
            Attr("aria-autocomplete", "list"),
            Attr("aria-expanded", "true"),
            Attr("aria-controls", state.ListId),
            Attr("aria-activedescendant", state.ActiveDescendant),
            Attr("autocomplete", "off"),
            Attr("spellcheck", "false"),
            state.Label is { } label ? (Content)Attr("aria-label", label) : Spread(),
            Splat(Attributes),

            // After the caller's attributes: the list's aria-controls target is generated.
            Id(state.InputId),
            Value(() => state.Search.Value),
            OnInput(state.OnInput),
            On("keydown", state.OnKeyDown, ListenerFlags.PreventDefaultKeys, "ArrowDown ArrowUp Home End PageUp PageDown Enter"));
    }
}

/// <summary>
/// The list (<c>role="listbox"</c>) of items, groups, separators and the empty message. A press on it does not take
/// the focus from the input.
/// </summary>
public sealed class CommandList : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(CommandState.Context);
        return Div(
            Attr("role", "listbox"),
            state.Label is { } label ? (Content)Attr("aria-label", label) : Spread(),
            Splat(Attributes),

            // After the caller's attributes: the input's aria-controls points at this id.
            Id(state.ListId),

            // A press on an item (or the scrollbar) must not move the focus out of the input.
            On("mousedown", () => { }, ListenerFlags.PreventDefault),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// A command (<c>role="option"</c>) with <c>aria-selected</c> and <c>data-highlighted</c> while it is the input's
/// active descendant, and <c>aria-disabled</c> and <c>data-disabled</c>. Its <c>id</c> is generated, so the input can
/// point at it. While the search filters it out it is <c>hidden</c>.
/// </summary>
/// <remarks>
/// <para>The built-in filter matches <see cref="Value"/> and <see cref="Keywords"/>, not the text of the content: the
/// primitive cannot read it (issue #83).</para>
/// <para>The arrow keys move through the items in the order they are shown, and the item highlighted while typing is the
/// first enabled one shown, also when the caller filters with a keyed <c>@foreach</c>. Key results that arrive after the
/// search changed as <see cref="ComboboxItem"/> describes.</para>
/// </remarks>
public sealed class CommandItem : Component
{
    /// <summary>The value the built-in filter matches, passed to <see cref="OnSelect"/>.</summary>
    public string Value { get; set; } = "";

    /// <summary>More words the built-in filter matches, such as aliases.</summary>
    public IReadOnlyList<string>? Keywords { get; set; }

    /// <summary>Disables the item: it cannot be run, and the keys skip it.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>Called with <see cref="Value"/> when the user runs the item (Enter or a click).</summary>
    public Action<string>? OnSelect { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(CommandState.Context);
        var group = Use(CommandGroupState.Context);
        var list = state.Listbox;
        var disabled = Disabled;
        var value = Value;
        var keywords = Keywords;
        var onSelect = OnSelect;

        // Only a filtering command derives the visibility of each item.
        var visible = state.Filtering
            ? new Computed<bool>(() => CommandFilter.Matches(state.Search.Value, value, keywords))
            : null;
        var item = new ListboxItem(
            value, null, visible is null ? disabled : new Prop<bool>(() => disabled.Value || !visible.Value), UseId("command-item"));
        var entry = new CommandEntry(item, visible, () => onSelect?.Invoke(value));
        var id = item.Id!;

        item.Element = Div(
            Attr("role", "option"),
            Attr("aria-selected", () => state.IsActive(id) ? "true" : "false"),
            Attr("data-highlighted", () => state.IsActive(id) ? "" : null),
            Attr("aria-disabled", () => disabled.Value ? "true" : null),
            Attr("data-disabled", () => disabled.Value ? "" : null),
            visible is null ? Spread() : Attr("hidden", () => visible.Value ? null : ""),
            Splat(Attributes),

            // After the caller's attributes: the input's aria-activedescendant points at this id.
            Id(id),
            OnClick(() =>
            {
                if (!item.IsDisabled)
                {
                    entry.Select();
                }
            }),
            On("pointermove", () =>
            {
                if (!item.IsDisabled && list.Highlighted.Peek() != item)
                {
                    list.Highlighted.Value = item;
                }
            }),
            ChildContent is null ? Text(value) : ChildContent);

        list.Register(item);
        state.Entries.Add(entry);
        group?.Entries.Add(entry);
        OnCleanup(() =>
        {
            list.Unregister(item);
            state.Entries.Remove(entry);
            group?.Entries.Remove(entry);
        });
        return item.Element;
    }
}

/// <summary>
/// A group of items under a <see cref="Heading"/>: a <c>role="group"</c> labelled by the heading. With the built-in
/// filter it is <c>hidden</c> while none of its items match.
/// </summary>
/// <remarks>
/// It renders a wrapper <c>&lt;div role="presentation"&gt;</c> (which takes the caller's attributes and
/// <c>hidden</c>), the heading <c>&lt;div aria-hidden="true"&gt;</c> (named by the group, so it is not read twice)
/// and the <c>role="group"</c> with the items.
/// </remarks>
public sealed class CommandGroup : Component
{
    /// <summary>The group's heading, such as "Suggestions".</summary>
    public string? Heading { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(CommandState.Context);
        var group = new CommandGroupState();
        Provide(CommandGroupState.Context, group);
        var headingId = UseId("command-group") + "-heading";
        var heading = Heading;
        return Div(
            Attr("role", "presentation"),
            state.Filtering ? Attr("hidden", () => group.Entries.AnyVisible() ? null : "") : Spread(),
            Splat(Attributes),
            heading is null ? Spread() : Div(Id(headingId), Attr("aria-hidden", "true"), Text(heading)),
            Div(
                Attr("role", "group"),
                heading is null ? Spread() : Attr("aria-labelledby", headingId),
                ChildContent is null ? Spread() : ChildContent));
    }
}

/// <summary>
/// A divider between items or groups (<c>role="separator"</c>). With the built-in filter it is <c>hidden</c> while
/// there is a search, unless <see cref="AlwaysRender"/> is set.
/// </summary>
public sealed class CommandSeparator : Component
{
    /// <summary>Keep the separator while there is a search.</summary>
    public bool AlwaysRender { get; set; }

    protected override Node Build()
    {
        var state = Use(CommandState.Context);
        return Div(
            Attr("role", "separator"),
            state.Filtering && !AlwaysRender
                ? Attr("hidden", () => CommandFilter.IsBlank(state.Search.Value) ? null : "")
                : Spread(),
            Splat(Attributes));
    }
}

/// <summary>
/// Shown in the <see cref="CommandList"/> while no item is shown, such as "No results found". It is not an item, so
/// the keys skip it; it is <c>hidden</c> otherwise.
/// </summary>
public sealed class CommandEmpty : Component
{
    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var state = Use(CommandState.Context);
        return Div(
            Attr("role", "presentation"),
            Attr("hidden", () => state.Entries.AnyVisible() ? "" : null),
            Splat(Attributes),
            ChildContent is null ? Spread() : ChildContent);
    }
}

/// <summary>
/// A <see cref="Command"/> in a modal <see cref="Dialog"/>: <c>&lt;CommandDialog @bind-Open="open"&gt;&lt;CommandInput /&gt;&lt;CommandList&gt;…&lt;/CommandList&gt;&lt;/CommandDialog&gt;</c>.
/// The caller's attributes go on the <c>&lt;dialog&gt;</c>, and the input gets the focus when it opens.
/// </summary>
/// <remarks>
/// Opening it with a shortcut such as Ctrl+K or Cmd+K is the app's job (a document <c>keydown</c> listener that sets
/// <see cref="Open"/>), and so is closing it when an item is run.
/// </remarks>
public sealed class CommandDialog : Component
{
    /// <summary>The open state, owned by the caller. Leave it null to let the component keep its own.</summary>
    public Signal<bool>? Open { get; set; }

    /// <summary>The initial state when <see cref="Open"/> is not set.</summary>
    public bool DefaultOpen { get; set; }

    /// <summary>Called with the new state when the user closes the dialog (Escape or the backdrop).</summary>
    public Action<bool>? OnOpenChange { get; set; }

    /// <summary>The text in the input; see <see cref="Command.Search"/>.</summary>
    public Signal<string>? Search { get; set; }

    /// <summary>Hide the items that do not match the search; see <see cref="Command.ShouldFilter"/>.</summary>
    public bool ShouldFilter { get; set; } = true;

    /// <summary>The accessible name of the dialog, the input and the list (<c>aria-label</c>).</summary>
    public string? Label { get; set; }

    public Slot? ChildContent { get; set; }

    protected override Node Build()
    {
        var label = Label;
        var attributes = label is null ? Attributes : [Attr("aria-label", label), .. Attributes];
        var search = Search;
        var shouldFilter = ShouldFilter;
        var childContent = ChildContent;
        return new Dialog
        {
            Open = Open,
            DefaultOpen = DefaultOpen,
            OnOpenChange = OnOpenChange,
            ChildContent = new Slot(() => new DialogContent
            {
                Attributes = attributes,
                ChildContent = new Slot(() => new Command
                {
                    Search = search, ShouldFilter = shouldFilter, Label = label, ChildContent = childContent,
                }),
            }),
        }.Render();
    }
}

/// <summary>An item of a <see cref="Command"/>: its listbox option, its visibility and how to run it.</summary>
internal sealed class CommandEntry
{
    public CommandEntry(ListboxItem item, Computed<bool>? visible, Action select)
    {
        Item = item;
        Visible = visible;
        Select = select;
    }

    public ListboxItem Item { get; }

    /// <summary>Whether the search matches it; null when the command does not filter.</summary>
    public Computed<bool>? Visible { get; }

    public Action Select { get; }
}

/// <summary>The items of a command or a group, tracked: a reader is told when they come and go.</summary>
internal sealed class CommandEntries
{
    private readonly List<CommandEntry> entries = new();
    private readonly Signal<int> version = new(0);

    public void Add(CommandEntry entry)
    {
        entries.Add(entry);
        version.Value = version.Peek() + 1;
    }

    public void Remove(CommandEntry entry)
    {
        DomOrder.Remove(entries, entry);
        version.Value = version.Peek() + 1;
    }

    /// <summary>The entry of <paramref name="item"/>, or null. Not tracked.</summary>
    public CommandEntry? Find(ListboxItem item)
    {
        foreach (var entry in entries)
        {
            if (entry.Item == item)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>Whether any item is shown. Tracked up to the first shown item, which is all the answer depends on.</summary>
    public bool AnyVisible()
    {
        _ = version.Value;
        foreach (var entry in entries)
        {
            if (entry.Visible is not { } visible || visible.Value)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>What the items of a <see cref="CommandGroup"/> share.</summary>
internal sealed class CommandGroupState
{
    public static readonly Context<CommandGroupState?> Context = new("NetWasm.UI.Primitives.CommandGroup", null);

    public CommandEntries Entries { get; } = new();
}

/// <summary>What the parts of <see cref="Command"/> share. Internal: callers talk to the components only.</summary>
internal sealed class CommandState
{
    public static readonly Context<CommandState> Context = new("NetWasm.UI.Primitives.Command");

    private readonly Computed<ListboxItem?> active;

    // The active item's id ("" for none).
    private readonly Computed<string> activeId;

    // Only the item that stops and the one that starts being highlighted update.
    private readonly Selector<string> isActive;

    public CommandState(string id, Signal<string> search, bool filtering, string? label)
    {
        InputId = id + "-input";
        ListId = id + "-list";
        Search = search;
        Filtering = filtering;
        Label = label;
        active = new Computed<ListboxItem?>(FindActive);
        activeId = new Computed<string>(() => active.Value?.Id ?? "");
        isActive = new Selector<string>(activeId);

        _ = new Effect(() =>
        {
            // The caller's own filter can reorder the items without building any; the built-in one only hides them.
            if (!Filtering)
            {
                _ = Search.Value;
            }

            Listbox.SortAfterUpdate();
        });
    }

    public string InputId { get; }

    public string ListId { get; }

    public Signal<string> Search { get; }

    public bool Filtering { get; }

    public string? Label { get; }

    public Listbox Listbox { get; } = new(focusOptions: false);

    public CommandEntries Entries { get; } = new();

    public bool IsActive(string itemId) => isActive.Is(itemId);

    public string? ActiveDescendant()
    {
        var id = activeId.Value;
        return id.Length == 0 ? null : id;
    }

    public void OnInput(DomEvent e)
    {
        Search.Value = e.Value;

        // A new search highlights its first match.
        Listbox.Highlighted.Value = null;
        active.Peek()?.Element.ScrollIntoView("nearest");
    }

    public void OnKeyDown(DomEvent e)
    {
        if (e.Ctrl || e.Meta || e.Alt)
        {
            return;
        }

        switch (e.Key)
        {
            case "ArrowDown":
            case "ArrowUp":
            case "Home":
            case "End":
            case "PageUp":
            case "PageDown":
                Listbox.SortByDom();
                var to = Listbox.Navigate(e.Key, Listbox.IndexOf(active.Peek()));
                if (to >= 0)
                {
                    Listbox.MoveTo(to);
                }

                return;
            case "Enter":
                if (active.Peek() is { } item && Entries.Find(item) is { } entry)
                {
                    entry.Select();
                }

                return;
        }
    }

    // The item the user moved to while it is enabled and shown, else the first such item.
    private ListboxItem? FindActive()
    {
        if (Listbox.Highlighted.Value is { IsDisabled: false } highlighted)
        {
            return highlighted;
        }

        var count = Listbox.TrackedCount();
        for (var i = 0; i < count; i++)
        {
            if (!Listbox[i].IsDisabled)
            {
                return Listbox[i];
            }
        }

        return null;
    }
}

/// <summary>The built-in filter of <see cref="Command"/>: a contains that ignores case (<see cref="StringComparison.OrdinalIgnoreCase"/>).</summary>
internal static class CommandFilter
{
    /// <summary>
    /// Whether <paramref name="value"/> or one of <paramref name="keywords"/> contains <paramref name="search"/>
    /// (without its leading and trailing spaces), ignoring case. A blank search matches everything.
    /// </summary>
    public static bool Matches(string search, string value, IReadOnlyList<string>? keywords)
    {
        var start = 0;
        var end = search.Length;
        while (start < end && IsSpace(search[start]))
        {
            start++;
        }

        while (end > start && IsSpace(search[end - 1]))
        {
            end--;
        }

        if (start == end)
        {
            return true;
        }

        if (Contains(value, search, start, end))
        {
            return true;
        }

        if (keywords is not null)
        {
            for (var i = 0; i < keywords.Count; i++)
            {
                if (Contains(keywords[i], search, start, end))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="search"/> is empty or only spaces.</summary>
    public static bool IsBlank(string search)
    {
        foreach (var c in search)
        {
            if (!IsSpace(c))
            {
                return false;
            }
        }

        return true;
    }

    // Whether text contains search[start..end], ignoring case. OrdinalIgnoreCase rather than an ASCII fold: items in
    // other scripts must match what is typed in either case, and its casing data is already in any app that routes
    // (the router compares paths the same way). Spans, so the trimmed search isn't copied for every item.
    private static bool Contains(string? text, string search, int start, int end) =>
        text is not null && text.AsSpan().IndexOf(search.AsSpan(start, end - start), StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r';
}
