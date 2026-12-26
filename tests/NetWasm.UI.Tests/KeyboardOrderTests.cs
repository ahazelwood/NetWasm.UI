using NetWasm.UI.Primitives;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Issue #91: the keys move through items in the order they are shown, not the order they registered in, after a
/// keyed list moves them, a conditional adds one, or one leaves.
/// </summary>
public class KeyboardOrderTests
{
    // ---- Html.DocumentOrder ----

    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    [Fact]
    public void DocumentOrder_gives_the_indices_in_tree_order()
    {
        Element a = null!, b = null!, c = null!, inner = null!;
        using var r = TestRenderer.Render(new Host(() =>
        {
            a = Div("a");
            inner = Span("inner");
            b = Div("b", inner);
            c = Div("c");
            return Div(a, b, c);
        }));
        int[] order = new int[4];

        DocumentOrder([c.Id, inner.Id, a.Id, b.Id], order);

        Assert.Equal([2, 3, 1, 0], order);   // a, then b before what is inside it, then c
    }

    [Fact]
    public void DocumentOrder_leaves_nodes_that_are_gone_or_detached_where_they_are()
    {
        var show = new Signal<bool>(true);
        Element a = null!, b = null!, detached = null!;
        int goneId = 0;
        using var r = TestRenderer.Render(new Host(() =>
        {
            a = Div("a");
            b = Div("b");
            detached = Div("detached");
            detached.Remove();
            return Div(When(() => show.Value, () =>
            {
                var gone = Div("gone");
                goneId = gone.Id;
                return gone;
            }), a, b);
        }));
        show.Value = false;   // the node is released
        int[] order = new int[5];

        DocumentOrder([b.Id, a.Id, goneId, detached.Id, 99999], order);

        Assert.Equal([1, 0, 2, 3, 4], order);   // a before b; the others can't be placed and stay
    }

    [Fact]
    public void DocumentOrder_on_one_node_or_none_asks_nothing()
    {
        Element a = null!;
        using var r = TestRenderer.Render(new Host(() => a = Div("a")));
        int[] one = new int[1];

        DocumentOrder([a.Id], one);
        DocumentOrder([], []);

        Assert.Equal([0], one);
    }

    [Fact]
    public void DocumentOrder_needs_an_order_as_long_as_the_ids()
    {
        using var r = TestRenderer.Render(new Host(() => Div()));

        Assert.Throws<ArgumentException>(() => DocumentOrder([1, 2], new int[1]));
    }

    [Fact]
    public void DocumentOrder_is_refused_inside_a_computation()
    {
        Element a = null!;
        using var r = TestRenderer.Render(new Host(() => a = Div("a")));

        var computed = new Computed<int>(() =>
        {
            DocumentOrder([a.Id], new int[1]);
            return 0;
        });

        Assert.Throws<InvalidOperationException>(() => computed.Value);
    }

    [Fact]
    public async Task DocumentOrder_is_refused_while_building_in_a_server_render_too()
    {
        // The server's host can't tell the order, and the call is still refused, as GetRect is.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ServerRenderer.RenderAsync(() => new Host(() =>
        {
            var a = Div("a");
            DocumentOrder([a.Id], new int[1]);
            return a;
        })).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Contains("DocumentOrder", error.Message);
    }

    // ---- Tabs ----

    private static Tabs KeyedTabs(Signal<IReadOnlyList<string>> values, Signal<bool>? showX = null, Func<string, bool>? disabled = null, bool vertical = false) => new()
    {
        Vertical = vertical,
        ChildContent = new Slot(() => new TabList
        {
            ChildContent = new Slot(() => new Content[]
            {
                new Tab { Value = "first", ChildContent = new Slot(() => Text("first")) },
                Each(values, v => v, v => new Tab
                {
                    Value = v,
                    Disabled = disabled?.Invoke(v) ?? false,
                    ChildContent = new Slot(() => Div(
                        Text(v),
                        // Nested in each item: an @if whose content has no tab, so it must not disturb the order.
                        When(() => showX?.Value == true, () => Span("x")))),
                }.Render()),
                When(() => showX?.Value == true, () => new Tab { Value = "x", ChildContent = new Slot(() => Text("x")) }.Render()),
                new Tab { Value = "last", ChildContent = new Slot(() => Text("last")) },
            }),
        }),
    };

    private static string ValueOf(TestElement tab)
    {
        var id = tab.GetAttribute("id")!;
        return id.Substring(id.LastIndexOf("-tab-", StringComparison.Ordinal) + 5);
    }

    private static string[] WalkTabs(TestRenderer r, string key, int steps)
    {
        var visited = new List<string>();
        var tab = r.Find("[role=tab][aria-selected=true]");
        for (var i = 0; i < steps; i++)
        {
            r.KeyDown(tab, key);
            tab = r.Focused!;
            visited.Add(ValueOf(tab));
        }

        return visited.ToArray();
    }

    [Fact]
    public void Tabs_keys_follow_a_keyed_reorder()
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b", "c"]);
        using var r = TestRenderer.Render(KeyedTabs(values));

        values.Value = ["c", "a", "b"];

        Assert.Equal(["first", "c", "a", "b", "last"], r.FindAll("[role=tab]").Select(ValueOf));
        Assert.Equal(["c", "a", "b", "last", "first"], WalkTabs(r, "ArrowRight", 5));
        Assert.Equal(["last", "b", "a", "c", "first"], WalkTabs(r, "ArrowLeft", 5));
    }

    [Fact]
    public void Tabs_keys_follow_an_item_inserted_by_a_conditional_and_one_added_to_the_list()
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b"]);
        var showX = new Signal<bool>(false);
        using var r = TestRenderer.Render(KeyedTabs(values, showX));

        showX.Value = true;               // x goes between the list and "last"
        values.Value = ["z", "a", "b"];   // z goes first in the list, after "first"

        Assert.Equal(["first", "z", "a", "b", "x", "last"], r.FindAll("[role=tab]").Select(ValueOf));
        Assert.Equal(["z", "a", "b", "x", "last", "first"], WalkTabs(r, "ArrowRight", 6));
        r.KeyDown(r.Focused!, "End");
        Assert.Equal("last", ValueOf(r.Focused!));
    }

    [Fact]
    public void Tabs_keys_follow_a_removal_and_skip_a_disabled_tab_that_moved()
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b", "c", "d"]);
        using var r = TestRenderer.Render(KeyedTabs(values, disabled: v => v == "b"));

        values.Value = ["d", "b", "a"];   // c leaves, d moves to the front, b (disabled) moves between them

        Assert.Equal(["d", "a", "last", "first"], WalkTabs(r, "ArrowRight", 4));
        Assert.Equal(["last", "a", "d", "first"], WalkTabs(r, "ArrowLeft", 4));
    }

    [Fact]
    public void Tabs_still_in_build_order_keep_it()
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b"]);
        using var r = TestRenderer.Render(KeyedTabs(values));

        Assert.Equal(["a", "b", "last", "first"], WalkTabs(r, "ArrowRight", 4));
    }

    // Every key that navigates, for each orientation, with each modifier that makes it the browser's.
    public static TheoryData<bool, string, EventModifiers> ModifiedKeys()
    {
        var data = new TheoryData<bool, string, EventModifiers>();
        foreach (var vertical in new[] { false, true })
        {
            foreach (var key in vertical ? new[] { "ArrowUp", "ArrowDown", "Home", "End" } : ["ArrowLeft", "ArrowRight", "Home", "End"])
            {
                foreach (var modifiers in new[] { EventModifiers.Ctrl, EventModifiers.Alt, EventModifiers.Meta, EventModifiers.Ctrl | EventModifiers.Shift })
                {
                    data.Add(vertical, key, modifiers);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModifiedKeys))]
    public void Tabs_leave_keys_with_ctrl_alt_or_meta_to_the_browser(bool vertical, string key, EventModifiers modifiers)
    {
        using var r = TestRenderer.Render(KeyedTabs(new Signal<IReadOnlyList<string>>(["a", "b"]), vertical: vertical));
        r.Click(r.FindAll("[role=tab]")[1]);   // a tab in the middle, which each of the keys would leave
        var tab = r.Find("[role=tab][aria-selected=true]");
        r.Focus(tab);

        r.KeyDown(tab, key, modifiers);

        Assert.Equal("a", ValueOf(r.Find("[role=tab][aria-selected=true]")));
        Assert.Equal("a", ValueOf(r.Focused!));
    }

    [Theory]
    [InlineData(false, "ArrowRight")]
    [InlineData(true, "ArrowDown")]
    public void Tabs_keys_still_move_with_shift(bool vertical, string key)
    {
        using var r = TestRenderer.Render(KeyedTabs(new Signal<IReadOnlyList<string>>(["a", "b"]), vertical: vertical));

        r.KeyDown(r.Find("[role=tab][aria-selected=true]"), key, EventModifiers.Shift);

        Assert.Equal("a", ValueOf(r.Focused!));
    }

    // ---- Accordion ----

    private static Accordion KeyedAccordion(Signal<IReadOnlyList<string>> values, Signal<bool>? showX = null, bool vertical = true, string? dir = null, Func<string, bool>? disabled = null)
    {
        AccordionItem Item(string value) => new()
        {
            Value = value,
            Disabled = disabled?.Invoke(value) ?? false,
            ChildContent = new Slot(() => new AccordionTrigger { ChildContent = new Slot(() => Text(value)) }),
        };

        return new()
        {
            Vertical = vertical,
            Dir = dir,
            ChildContent = new Slot(() => new Content[]
            {
                Item("first"),
                Each(values, v => v, v => Item(v).Render()),
                When(() => showX?.Value == true, () => Item("x").Render()),
                Item("last"),
            }),
        };
    }

    private static string[] WalkAccordion(TestRenderer r, string key, int steps)
    {
        var visited = new List<string>();
        var trigger = r.Focused ?? r.FindAll("button")[0];
        for (var i = 0; i < steps; i++)
        {
            r.KeyDown(trigger, key);
            trigger = r.Focused!;
            visited.Add(trigger.Text);
        }

        return visited.ToArray();
    }

    [Fact]
    public void Accordion_keys_follow_a_keyed_reorder()
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b", "c"]);
        using var r = TestRenderer.Render(KeyedAccordion(values));

        values.Value = ["b", "a", "c"];

        Assert.Equal(["first", "b", "a", "c", "last"], r.FindAll("button").Select(b => b.Text));
        Assert.Equal(["b", "a", "c", "last", "first"], WalkAccordion(r, "ArrowDown", 5));
        Assert.Equal(["last", "c", "a", "b", "first"], WalkAccordion(r, "ArrowUp", 5));
    }

    [Fact]
    public void Accordion_keys_follow_a_keyed_reorder_right_to_left()
    {
        var values = new Signal<IReadOnlyList<string>>(["א", "ב", "ג"]);
        using var r = TestRenderer.Render(KeyedAccordion(values, vertical: false, dir: "rtl"));

        values.Value = ["ב", "א", "ג"];

        Assert.Equal(["ב", "א", "ג", "last", "first"], WalkAccordion(r, "ArrowLeft", 5));
        Assert.Equal(["last", "ג", "א", "ב", "first"], WalkAccordion(r, "ArrowRight", 5));
        r.KeyDown(r.Focused!, "ArrowLeft", EventModifiers.Alt);
        Assert.Equal("first", r.Focused!.Text);
    }

    [Fact]
    public void Accordion_keys_follow_items_added_and_removed()
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b"]);
        var showX = new Signal<bool>(false);
        using var r = TestRenderer.Render(KeyedAccordion(values, showX));

        showX.Value = true;               // x goes between the list and "last"
        values.Value = ["z", "a", "b"];   // z goes first in the list, after "first"
        Assert.Equal(["z", "a", "b", "x", "last", "first"], WalkAccordion(r, "ArrowDown", 6));

        values.Value = ["b", "z"];        // the triggers are sorted by now: the right one leaves
        Assert.Equal(["b", "z", "x", "last", "first"], WalkAccordion(r, "ArrowDown", 5));
        Assert.Equal(["last"], WalkAccordion(r, "End", 1));
    }

    [Theory]
    [InlineData(true, "ArrowDown", "ArrowUp")]
    [InlineData(false, "ArrowRight", "ArrowLeft")]
    public void Accordion_keys_skip_disabled_items_in_the_order_shown(bool vertical, string next, string previous)
    {
        var values = new Signal<IReadOnlyList<string>>(["a", "b", "c"]);
        using var r = TestRenderer.Render(KeyedAccordion(values, vertical: vertical, disabled: v => v is "first" or "b"));
        values.Value = ["c", "b", "a"];
        r.Focus(r.FindAll("button")[1]);

        Assert.Equal(["a", "last", "c"], WalkAccordion(r, next, 3));
        Assert.Equal(["last", "a", "c"], WalkAccordion(r, previous, 3));
        Assert.Equal(["last"], WalkAccordion(r, "End", 1));
        Assert.Equal(["c"], WalkAccordion(r, "Home", 1));
    }

    [Theory]
    [MemberData(nameof(ModifiedKeys))]
    public void Accordion_leaves_keys_with_ctrl_alt_or_meta_to_the_browser(bool vertical, string key, EventModifiers modifiers)
    {
        using var r = TestRenderer.Render(KeyedAccordion(new Signal<IReadOnlyList<string>>(["a", "b"]), vertical: vertical));
        var middle = r.FindAll("button")[1];
        r.Focus(middle);

        r.KeyDown(middle, key, modifiers);

        Assert.Equal("a", r.Focused!.Text);
    }

    [Theory]
    [InlineData(false, "ArrowRight")]
    [InlineData(true, "ArrowDown")]
    public void Accordion_keys_still_move_with_shift(bool vertical, string key)
    {
        using var r = TestRenderer.Render(KeyedAccordion(new Signal<IReadOnlyList<string>>(["a", "b"]), vertical: vertical));

        r.KeyDown(r.FindAll("button")[0], key, EventModifiers.Shift);

        Assert.Equal("a", r.Focused!.Text);
    }

    // ---- Menu ----

    private static Menu KeyedMenu(Signal<IReadOnlyList<string>> items, Signal<bool> showX, bool zebraLast = true) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new MenuTrigger { Attributes = [Class("trigger")], ChildContent = new Slot(() => Text("Actions")) },
            new MenuContent
            {
                ChildContent = new Slot(() => new Content[]
                {
                    Each(items, v => v, v => new MenuItem
                    {
                        TextValue = v,
                        Disabled = v == "disabled",
                        Attributes = [Class(v)],
                        ChildContent = new Slot(() => Text(v)),
                    }.Render()),
                    When(() => showX.Value, () => new MenuItem
                    {
                        TextValue = "xylophone",
                        Attributes = [Class("xylophone")],
                        ChildContent = new Slot(() => Text("xylophone")),
                    }.Render()),
                    zebraLast
                        ? (Content)new MenuItem { TextValue = "zebra", Attributes = [Class("zebra")], ChildContent = new Slot(() => Text("zebra")) }
                        : Spread(),
                }),
            },
        }),
    };

    private static string? FocusedClass(TestRenderer r) => r.Focused?.GetAttribute("class");

    [Fact]
    public void Menu_keys_and_typeahead_follow_a_keyed_reorder_and_an_inserted_item()
    {
        var items = new Signal<IReadOnlyList<string>>(["apple", "disabled", "banana"]);
        var showX = new Signal<bool>(false);
        using var r = TestRenderer.Render(KeyedMenu(items, showX));

        items.Value = ["banana", "disabled", "apple"];
        showX.Value = true;
        var trigger = r.Find(".trigger");
        r.KeyDown(trigger, "ArrowDown");   // opens on the first item shown

        Assert.Equal("banana", FocusedClass(r));
        var visited = new List<string?>();
        for (var i = 0; i < 4; i++)
        {
            r.KeyDown(r.Focused!, "ArrowDown");
            visited.Add(FocusedClass(r));
        }

        Assert.Equal(["apple", "xylophone", "zebra", "banana"], visited);

        r.KeyDown(r.Focused!, "End");
        Assert.Equal("zebra", FocusedClass(r));
        r.KeyDown(r.Focused!, "ArrowUp");
        Assert.Equal("xylophone", FocusedClass(r));

        r.KeyDown(r.Focused!, "a");   // typeahead goes on from x, in the order shown: past zebra and banana to apple
        Assert.Equal("apple", FocusedClass(r));
    }

    [Fact]
    public void Menu_ArrowUp_on_the_trigger_opens_on_the_last_enabled_item_shown()
    {
        var items = new Signal<IReadOnlyList<string>>(["apple", "banana", "disabled"]);
        using var r = TestRenderer.Render(KeyedMenu(items, new Signal<bool>(false), zebraLast: false));

        items.Value = ["banana", "apple", "disabled"];   // the last enabled item built is banana, the last shown apple
        r.KeyDown(r.Find(".trigger"), "ArrowUp");

        Assert.Equal("apple", FocusedClass(r));
        r.KeyDown(r.Focused!, "ArrowUp");
        Assert.Equal("banana", FocusedClass(r));
    }

    // ---- Select ----

    private static Select KeyedSelect(Signal<IReadOnlyList<string>> fruits, Signal<bool> showKiwi) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new SelectTrigger { Attributes = [Attr("aria-label", "Fruit")] },
            new SelectContent
            {
                ChildContent = new Slot(() => new Content[]
                {
                    Each(fruits, f => f, f => new SelectItem { Value = f, Disabled = f == "banana" }.Render()),
                    When(() => showKiwi.Value, () => new SelectItem { Value = "kiwi" }.Render()),
                    new SelectItem { Value = "lime" },
                }),
            },
        }),
    };

    private static string? HighlightedValue(TestRenderer r) =>
        r.FindAll("[role=option][data-highlighted]").SingleOrDefault()?.Text;

    [Fact]
    public void Select_keys_follow_a_keyed_reorder_an_inserted_option_and_skip_a_disabled_one()
    {
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "banana", "cherry"]);
        var showKiwi = new Signal<bool>(false);
        using var r = TestRenderer.Render(KeyedSelect(fruits, showKiwi));

        fruits.Value = ["cherry", "banana", "apple"];
        showKiwi.Value = true;
        r.Click(r.Find("[role=combobox]"));

        Assert.Equal("cherry", HighlightedValue(r));   // nothing selected: the first enabled option shown
        var visited = new List<string?>();
        for (var i = 0; i < 4; i++)
        {
            r.KeyDown(r.Focused!, "ArrowDown");
            visited.Add(HighlightedValue(r));
        }

        Assert.Equal(["apple", "kiwi", "lime", "lime"], visited);   // the list does not loop
        r.KeyDown(r.Focused!, "Home");
        Assert.Equal("cherry", HighlightedValue(r));
        r.KeyDown(r.Focused!, "k");
        Assert.Equal("kiwi", HighlightedValue(r));
    }

    [Fact]
    public void Select_trigger_typeahead_follows_the_order_shown()
    {
        var fruits = new Signal<IReadOnlyList<string>>(["cranberry", "cherry"]);
        var showKiwi = new Signal<bool>(false);
        var changes = new List<string>();
        var select = KeyedSelect(fruits, showKiwi);
        select.OnValueChange = changes.Add;
        using var r = TestRenderer.Render(select);

        fruits.Value = ["cherry", "cranberry"];
        var trigger = r.Find("[role=combobox]");
        r.KeyDown(trigger, "c");
        r.AdvanceTime(1000);
        r.KeyDown(trigger, "c");

        Assert.Equal(["cherry", "cranberry"], changes);
    }

    [Fact]
    public void Select_keys_follow_a_removed_option()
    {
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "cherry", "date"]);
        var showKiwi = new Signal<bool>(false);
        using var r = TestRenderer.Render(KeyedSelect(fruits, showKiwi));

        fruits.Value = ["date", "apple"];
        r.Click(r.Find("[role=combobox]"));
        r.KeyDown(r.Focused!, "ArrowDown");
        Assert.Equal("apple", HighlightedValue(r));
        r.KeyDown(r.Focused!, "ArrowDown");
        Assert.Equal("lime", HighlightedValue(r));
    }

    // ---- Combobox (shares the Select's option list) ----

    [Fact]
    public void Combobox_keys_follow_a_keyed_reorder()
    {
        var items = new Signal<IReadOnlyList<string>>(["one", "two", "three"]);
        using var r = TestRenderer.Render(new Combobox
        {
            ChildContent = new Slot(() => new Content[]
            {
                new ComboboxInput { Attributes = [Class("input")] },
                new ComboboxContent
                {
                    ChildContent = new Slot(() => Each(items, v => v, v => new ComboboxItem { Value = v }.Render())),
                },
            }),
        });

        items.Value = ["three", "one", "two"];
        var input = r.Find(".input");
        r.KeyDown(input, "ArrowDown");
        var first = r.FindAll("[role=option][data-highlighted]").Single().Text;
        r.KeyDown(input, "ArrowDown");
        var second = r.FindAll("[role=option][data-highlighted]").Single().Text;

        Assert.Equal(["three", "one"], new[] { first, second });
    }

    // Two keyed groups; the fruit group has a keyed list, an option from a conditional and a fixed option after them.
    private static Combobox GroupedCombobox(
        Signal<IReadOnlyList<string>> groups, Signal<IReadOnlyList<string>> fruits, Signal<bool> showKiwi) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new ComboboxInput(),
            new ComboboxContent
            {
                ChildContent = new Slot(() => Each(groups, g => g, g => new ComboboxGroup
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        new ComboboxGroupLabel { ChildContent = new Slot(() => Text(g)) },
                        g == "fruit"
                            ? (Content)Each(fruits, f => f, f => new ComboboxItem { Value = f, Disabled = f == "banana" }.Render())
                            : new ComboboxItem { Value = "leek" },
                        When(() => g == "fruit" && showKiwi.Value, () => new ComboboxItem { Value = "kiwi" }.Render()),
                        new ComboboxItem { Value = g + " mix" },
                    }),
                }.Render())),
            },
        }),
    };

    private static List<string?> WalkOptions(TestRenderer r, params string[] keys)
    {
        var input = r.Find("input[role=combobox]");
        return keys.Select(key =>
        {
            r.KeyDown(input, key);
            return ActiveOption(r);
        }).ToList();
    }

    [Fact]
    public void Combobox_keys_follow_an_option_inserted_by_a_conditional_and_skip_a_disabled_one()
    {
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "banana", "cherry"]);
        var showKiwi = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Combobox
        {
            ChildContent = new Slot(() => new Content[]
            {
                new ComboboxInput(),
                new ComboboxContent
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        Each(fruits, f => f, f => new ComboboxItem { Value = f, Disabled = f == "banana" }.Render()),
                        When(() => showKiwi.Value, () => new ComboboxItem { Value = "kiwi" }.Render()),
                        new ComboboxItem { Value = "lime" },
                    }),
                },
            }),
        });

        fruits.Value = ["banana", "cherry", "apple"];
        showKiwi.Value = true;   // built last, shown before lime

        // Opens past the disabled option shown first; the list does not loop.
        Assert.Equal(["cherry", "apple", "kiwi", "lime", "lime"], WalkOptions(r, "ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown"));
        Assert.Equal(["kiwi", "cherry", "lime"], WalkOptions(r, "ArrowUp", "Home", "End"));
    }

    [Fact]
    public void Combobox_keys_move_across_groups_in_the_order_shown()
    {
        var groups = new Signal<IReadOnlyList<string>>(["fruit", "vegetable"]);
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "banana", "cherry"]);
        var showKiwi = new Signal<bool>(false);
        using var r = TestRenderer.Render(GroupedCombobox(groups, fruits, showKiwi));

        groups.Value = ["vegetable", "fruit"];
        fruits.Value = ["cherry", "banana", "apple"];
        showKiwi.Value = true;

        Assert.Equal(
            ["leek", "vegetable mix", "cherry", "apple", "kiwi", "fruit mix"],
            WalkOptions(r, "ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown"));
        Assert.Equal(["leek", "fruit mix", "kiwi"], WalkOptions(r, "Home", "End", "ArrowUp"));
    }

    [Fact]
    public void Typing_into_a_closed_combobox_highlights_the_first_enabled_option_shown_across_groups()
    {
        var groups = new Signal<IReadOnlyList<string>>(["vegetable", "fruit"]);
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "cherry", "banana"]);
        using var r = TestRenderer.Render(GroupedCombobox(groups, fruits, new Signal<bool>(false)));
        groups.Value = ["fruit", "vegetable"];
        fruits.Value = ["banana", "cherry", "apple"];   // all while the list is closed

        r.Input(r.Find("input[role=combobox]"), "e");

        Assert.Equal("cherry", ActiveOption(r));   // built first: leek; shown first: banana, which is disabled
    }

    [Fact]
    public void An_option_a_conditional_inserts_first_while_typing_is_highlighted()
    {
        var showNew = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Combobox
        {
            ChildContent = new Slot(() => new Content[]
            {
                new ComboboxInput(),
                new ComboboxContent
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        When(() => showNew.Value, () => new ComboboxItem { Value = "new" }.Render()),
                        new ComboboxItem { Value = "apple" },
                    }),
                },
            }),
        });
        r.Input(r.Find("input[role=combobox]"), "n");
        Assert.Equal("apple", ActiveOption(r));

        showNew.Value = true;

        Assert.Equal("new", ActiveOption(r));
    }

    // ---- MultiCombobox ----

    [Fact]
    public void MultiCombobox_opens_on_the_first_option_shown_and_keys_follow_a_keyed_reorder()
    {
        var items = new Signal<IReadOnlyList<string>>(["one", "two", "three"]);
        using var r = TestRenderer.Render(new MultiCombobox
        {
            ChildContent = new Slot(() => new Content[]
            {
                new MultiComboboxChips { ChildContent = new Slot(() => new MultiComboboxInput()) },
                new MultiComboboxContent
                {
                    ChildContent = new Slot(() => Each(items, v => v, v => new MultiComboboxItem { Value = v }.Render())),
                },
            }),
        });

        items.Value = ["three", "one", "two"];   // registered one, two, three; shown three, one, two
        var input = r.Find("input[role=combobox]");
        r.Focus(input);
        var visited = new List<string?>();
        r.KeyDown(input, "ArrowDown");   // opens on the first option shown, not the first built
        visited.Add(HighlightedValue(r));
        r.KeyDown(input, "ArrowDown");
        visited.Add(HighlightedValue(r));
        r.KeyDown(input, "End");
        visited.Add(HighlightedValue(r));
        r.KeyDown(input, "Home");
        visited.Add(HighlightedValue(r));

        Assert.Equal(["three", "one", "two", "three"], visited);
    }

    // ---- Command ----

    [Fact]
    public void Command_keys_follow_a_keyed_reorder()
    {
        var items = new Signal<IReadOnlyList<string>>(["one", "two", "three"]);
        using var r = TestRenderer.Render(new Command
        {
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                new CommandList
                {
                    ChildContent = new Slot(() => Each(items, v => v, v => new CommandItem { Value = v }.Render())),
                },
            }),
        });

        items.Value = ["three", "one", "two"];   // registered one, two, three; shown three, one, two
        var input = r.Find("input[role=combobox]");
        r.Focus(input);
        var visited = new List<string?>();
        foreach (var key in new[] { "Home", "ArrowDown", "ArrowDown", "ArrowDown", "End", "ArrowUp" })
        {
            r.KeyDown(input, key);
            visited.Add(input.GetAttribute("aria-activedescendant") is { } id ? r.Find("#" + id).Text : null);
        }

        // The list does not loop: ArrowDown on the last item shown stays there.
        Assert.Equal(["three", "one", "two", "two", "two", "one"], visited);
    }

    // ---- The option highlighted while typing (Combobox, MultiCombobox, Command with the caller's own filter) ----

    private static Component Filterable(
        string kind, Signal<IReadOnlyList<string>> items, Func<string, bool>? disabled = null, Func<string, string>? key = null) => kind switch
    {
        "combobox" => new Combobox
        {
            ChildContent = new Slot(() => new Content[]
            {
                new ComboboxInput(),
                new ComboboxContent
                {
                    ChildContent = new Slot(() => Each(items, key ?? (v => v), v => new ComboboxItem { Value = v, Disabled = disabled?.Invoke(v) ?? false }.Render())),
                },
            }),
        },
        "multi" => new MultiCombobox
        {
            ChildContent = new Slot(() => new Content[]
            {
                new MultiComboboxChips { ChildContent = new Slot(() => new MultiComboboxInput()) },
                new MultiComboboxContent
                {
                    ChildContent = new Slot(() => Each(items, key ?? (v => v), v => new MultiComboboxItem { Value = v, Disabled = disabled?.Invoke(v) ?? false }.Render())),
                },
            }),
        },
        _ => new Command
        {
            ShouldFilter = false,
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                new CommandList
                {
                    ChildContent = new Slot(() => Each(items, key ?? (v => v), v => new CommandItem { Value = v, Disabled = disabled?.Invoke(v) ?? false }.Render())),
                },
            }),
        },
    };

    // What a screen reader is pointed at, which has to be the option that looks highlighted.
    private static string? ActiveOption(TestRenderer r)
    {
        var id = r.Find("input[role=combobox]").GetAttribute("aria-activedescendant");
        var highlighted = r.FindAll("[role=option][data-highlighted]");
        if (id is null)
        {
            Assert.Empty(highlighted);
            return null;
        }

        Assert.Equal(id, Assert.Single(highlighted).GetAttribute("id"));
        return highlighted[0].GetAttribute("data-value") ?? r.Find("#" + id).Text;
    }

    [Theory]
    [InlineData("combobox")]
    [InlineData("multi")]
    [InlineData("command")]
    public void Typing_highlights_the_first_option_shown_when_kept_rows_were_built_first(string kind)
    {
        var items = new Signal<IReadOnlyList<string>>(["東京", "東北", "İstanbul"]);
        using var r = TestRenderer.Render(Filterable(kind, items));
        var input = r.Find("input[role=combobox]");
        r.Focus(input);

        r.Input(input, "İ");
        items.Value = ["İstanbul"];
        Assert.Equal("İstanbul", ActiveOption(r));

        r.Input(input, "");
        items.Value = ["東京", "東北", "İstanbul"];   // the last row was kept, the others are built after it
        Assert.Equal("東京", ActiveOption(r));

        r.KeyDown(input, "ArrowDown");
        Assert.Equal("東北", ActiveOption(r));
    }

    [Theory]
    [InlineData("combobox")]
    [InlineData("multi")]
    [InlineData("command")]
    public void Typing_highlights_the_first_enabled_option_shown_after_the_query_reorders_the_rows(string kind)
    {
        var items = new Signal<IReadOnlyList<string>>(["one", "two", "three"]);
        using var r = TestRenderer.Render(Filterable(kind, items, v => v == "three"));
        var input = r.Find("input[role=combobox]");
        r.Focus(input);
        r.Input(input, "t");

        Scheduler.Batch(() =>
        {
            items.Value = ["three", "two", "one"];   // a ranking: no option comes or goes
            r.Input(input, "tw");
        });

        Assert.Equal("two", ActiveOption(r));
    }

    [Theory]
    [InlineData("combobox")]
    [InlineData("multi")]
    [InlineData("command")]
    public void An_option_the_user_moved_to_stays_highlighted_when_more_options_arrive(string kind)
    {
        var items = new Signal<IReadOnlyList<string>>(["b", "c"]);
        using var r = TestRenderer.Render(Filterable(kind, items));
        var input = r.Find("input[role=combobox]");
        r.Focus(input);
        r.Input(input, "x");
        r.KeyDown(input, "ArrowDown");
        Assert.Equal("c", ActiveOption(r));

        items.Value = ["a", "b", "c"];

        Assert.Equal("c", ActiveOption(r));
    }

    [Theory]
    [InlineData("combobox")]
    [InlineData("multi")]
    [InlineData("command")]
    public void Results_that_arrive_later_in_a_new_order_highlight_the_first_when_keyed_by_the_result(string kind)
    {
        var result = 0;
        var items = new Signal<IReadOnlyList<string>>(["Java", "JavaScript", "Deno"]);
        using var r = TestRenderer.Render(Filterable(kind, items, key: v => result + ":" + v));
        var input = r.Find("input[role=combobox]");
        r.Focus(input);
        r.Input(input, "javas");
        Assert.Equal("Java", ActiveOption(r));

        result++;
        items.Value = ["JavaScript", "Java", "Deno"];   // the server's answer: the same options, ranked again

        Assert.Equal("JavaScript", ActiveOption(r));
    }
}

/// <summary>How many host calls <see cref="Html.DocumentOrder"/> takes: one per item in order, n·log2(n) at most.</summary>
public sealed class DocumentOrderCostTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private Element[] Mount(int count)
    {
        var items = new Element[count];
        App.Mount(new Lambda(() =>
        {
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = Div(i.ToString());
            }

            return Div([.. items]);
        }), "#app");
        return items;
    }

    [Fact]
    public void Items_in_order_take_one_host_call_each()
    {
        var items = Mount(100);
        var ids = items.Select(e => e.Id).ToArray();
        var order = new int[ids.Length];
        var reads = Dom.Reads;

        DocumentOrder(ids, order);

        Assert.Equal(Enumerable.Range(0, 100), order);
        Assert.Equal(reads + 99, Dom.Reads);
    }

    [Fact]
    public void Mounting_a_Command_sorts_its_items_once()
    {
        var reads = Dom.Reads;

        App.Mount(new Command
        {
            ChildContent = new Slot(() => new CommandList
            {
                ChildContent = new Slot(() => Enumerable.Range(0, 100)
                    .Select(i => (Content)new CommandItem { Value = "item " + i }).ToArray()),
            }),
        }, "#app");

        Assert.Equal(reads + 99, Dom.Reads);
    }

    [Fact]
    public void One_item_or_none_takes_no_host_call()
    {
        var items = Mount(1);
        var one = new int[1];
        var reads = Dom.Reads;

        DocumentOrder([items[0].Id], one);
        DocumentOrder([], []);

        Assert.Equal([0], one);
        Assert.Equal(reads, Dom.Reads);
    }

    // Renders, but can't tell the document order, as the server's host.
    private sealed class OrderlessHost(IDomHost inner) : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops) => inner.ApplyBatch(ops);
    }

    [Fact]
    public void A_host_that_cannot_tell_the_order_keeps_the_order_given()
    {
        Renderer.Reset();
        Renderer.Initialize(new OrderlessHost(Dom));
        var ids = Mount(3).Select(e => e.Id).Reverse().ToArray();
        Assert.True(Dom.ComparePosition(ids[0], ids[1]) > 0);   // the page has them the other way around
        int[] order = [7, 7, 7];
        var reads = Dom.Reads;

        DocumentOrder(ids, order);

        Assert.Equal([0, 1, 2], order);
        Assert.Equal(reads, Dom.Reads);
    }

    [Fact]
    public void Items_in_reverse_take_at_most_n_log_n_host_calls()
    {
        var items = Mount(128);
        var ids = items.Select(e => e.Id).Reverse().ToArray();
        var order = new int[ids.Length];
        var reads = Dom.Reads;

        DocumentOrder(ids, order);

        Assert.Equal(Enumerable.Range(0, 128).Reverse(), order);
        Assert.True(Dom.Reads - reads <= 128 * 7, $"{Dom.Reads - reads} host calls");
    }

    [Fact]
    public void Shuffled_items_come_out_in_document_order()
    {
        var items = Mount(70);   // past the stack buffer
        var shuffled = Enumerable.Range(0, 70).Select(i => i * 37 % 70).ToArray();
        var order = new int[shuffled.Length];

        DocumentOrder(shuffled.Select(i => items[i].Id).ToArray(), order);

        Assert.Equal(Enumerable.Range(0, 70), order.Select(i => shuffled[i]));
    }
}
