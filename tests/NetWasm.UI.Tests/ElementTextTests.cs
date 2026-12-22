using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Element.GetText (issue #83), Slot(string), and their use for typeahead in Menu and Select.</summary>
public class ElementTextTests : RendererTest
{
    private string ReadFromOnMount(Func<Element> build, Action<Element>? change = null)
    {
        var text = "";
        App.Mount(new Lambda(() =>
        {
            var element = build();
            OnMount(() =>
            {
                change?.Invoke(element);
                text = element.GetText();
            });
            return element;
        }), "#app");
        return text;
    }

    [Fact]
    public void GetText_reads_nested_markup_in_order()
    {
        var text = ReadFromOnMount(() => Div(Text("Save "), Strong(Text("as")), Span(Text(" copy"), Em(Text("…")))));

        Assert.Equal("Save as copy…", text);
    }

    [Fact]
    public void GetText_collapses_white_space_and_trims_the_ends()
    {
        var text = ReadFromOnMount(() => Div(Text("\n    Word\t\t"), Span(Text("\n wrap  ")), Text("  \r\n")));

        Assert.Equal("Word wrap", text);
    }

    [Fact]
    public void GetText_skips_aria_hidden_parts_but_not_other_hidden_ones()
    {
        var text = ReadFromOnMount(() => Div(
            Span(Attr("aria-hidden", "true"), Text("✓")),
            Span(Attr("aria-hidden", "false"), Text("100")),
            Span(Attr("hidden", ""), Text("%")),
            Span(Attr("aria-hidden", "true"), Span(Text("nested icon"))),
            Span(Attr("aria-hidden", "TRUE"), Text("any case"))));

        Assert.Equal("100%", text);
    }

    [Fact]
    public void GetText_is_empty_for_an_empty_element_or_only_white_space()
    {
        string empty = "x", blank = "x";
        App.Mount(new Lambda(() =>
        {
            var a = Div();
            var b = Div(Text(" \n\t "), Span());
            OnMount(() =>
            {
                empty = a.GetText();
                blank = b.GetText();
            });
            return Div(a, b);
        }), "#app");

        Assert.Equal("", empty);
        Assert.Equal("", blank);
    }

    [Fact]
    public void GetText_flushes_first_and_reads_text_that_changed_after_the_first_render()
    {
        var label = new Signal<string>("Open");
        Element? element = null;
        App.Mount(new Lambda(() => element = Div(Text(() => label.Value))), "#app");

        label.Value = "Close";   // not flushed yet

        Assert.Equal("Close", element!.GetText());
    }

    [Fact]
    public void GetText_is_refused_while_building()
    {
        InvalidOperationException? error = null;
        App.Mount(new Lambda(() =>
        {
            var div = Div(Text("x"));
            error = Assert.Throws<InvalidOperationException>(() => div.GetText());
            return div;
        }), "#app");

        Assert.NotNull(error);
        Assert.Contains("GetText", error!.Message);
        Assert.Equal(0, Dom.Reads);
    }

    [Fact]
    public void GetText_needs_a_host_that_reads_text()
    {
        Renderer.Reset();
        Renderer.Initialize(new QueriesOnlyHost());

        Assert.Throws<NotSupportedException>(() => Div().GetText());
    }

    [Fact]
    public void A_text_slot_renders_its_text_and_gives_it_back()
    {
        var slot = new Slot("  Light ");
        App.Mount(new Lambda(() => Div(slot)), "#app");

        Assert.Equal("  Light ", slot.Text);
        Assert.Equal("<div>  Light </div>", Dom.Html);
        Assert.Null(new Slot(() => Text("x")).Text);
        Assert.Throws<ArgumentNullException>(() => new Slot((string)null!));
    }

    [Fact]
    public void A_text_slot_renders_again_each_time()
    {
        var slot = new Slot("Hi");
        App.Mount(new Lambda(() => Div(slot, slot)), "#app");

        Assert.Equal("<div>HiHi</div>", Dom.Html);
    }

    // A host that answers IDomQueries but not IDomTextQueries, as a custom host written before it may.
    private sealed class QueriesOnlyHost : IDomHost, IDomQueries
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }

        public Rect GetRect(int id) => default;

        public int ActiveElementId() => 0;

        public bool Contains(int parentId, int childId) => false;

        public Rect Viewport() => default;
    }
}

/// <summary>Menu typeahead without TextValue: the item's content when it is only text, else its rendered text.</summary>
public class MenuTextTests
{
    private static Menu NewMenu(Signal<string> renamed, Signal<bool> wrap) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new MenuTrigger { Attributes = [Class("trigger")], ChildContent = new Slot("Actions") },
            new MenuContent
            {
                ChildContent = new Slot(() => new Content[]
                {
                    // Only text, as a template passes it.
                    new MenuItem { Attributes = [Class("new")], ChildContent = new Slot("New") },

                    // Nested markup with an icon that is aria-hidden.
                    new MenuItem
                    {
                        Attributes = [Class("open")],
                        ChildContent = new Slot(() => new Content[] { Span(Attr("aria-hidden", "true"), Text("📂")), Strong(Text("Open")), Text("…") }),
                    },

                    // Text that changes after the first render.
                    new MenuItem { Attributes = [Class("renamed")], ChildContent = new Slot(() => Text(() => renamed.Value)) },

                    // No text at all: typeahead skips it.
                    new MenuItem { Attributes = [Class("empty")], ChildContent = new Slot(() => Span(Attr("aria-hidden", "true"), Text("⋯"))) },

                    // TextValue still wins over the content.
                    new MenuItem { Attributes = [Class("print")], TextValue = "Print", ChildContent = new Slot("Export as PDF") },

                    // The check mark is aria-hidden (MenuItemIndicator), so a checked item still starts with its label.
                    new MenuCheckboxItem
                    {
                        Checked = wrap,
                        Attributes = [Class("wrap")],
                        ChildContent = new Slot(() => new Content[]
                        {
                            new MenuItemIndicator { ChildContent = new Slot("✓") },
                            Text("Word wrap"),
                        }),
                    },
                }),
            },
        }),
    };

    private static string? FocusedClass(TestRenderer r) => r.Focused?.GetAttribute("class");

    private static (TestRenderer R, TestElement Content) Open(Signal<string>? renamed = null, Signal<bool>? wrap = null)
    {
        var r = TestRenderer.Render(NewMenu(renamed ?? new("Rename"), wrap ?? new(false)));
        r.Click(r.Find(".trigger"));
        return (r, r.Find("[role=menu]"));
    }

    private static void Reopen(TestRenderer r)
    {
        r.KeyDown(r.Find("[role=menu]"), "Escape");
        r.Click(r.Find(".trigger"));
    }

    [Fact]
    public void Typing_matches_an_item_whose_content_is_only_text()
    {
        var (r, content) = Open();
        using var _ = r;

        r.KeyDown(content, "o");
        Assert.Equal("open", FocusedClass(r));

        Reopen(r);
        r.KeyDown(content, "n");
        r.KeyDown(content, "e");
        r.KeyDown(content, "w");
        Assert.Equal("new", FocusedClass(r));
    }

    [Fact]
    public void Typing_matches_rendered_text_without_its_aria_hidden_icon()
    {
        var (r, content) = Open();
        using var _ = r;

        r.KeyDown(content, "O", EventModifiers.Shift);
        r.KeyDown(content, "p");
        r.KeyDown(content, "e");
        r.KeyDown(content, "n");
        r.KeyDown(content, "…");

        Assert.Equal("open", FocusedClass(r));
    }

    [Fact]
    public void Typing_matches_text_that_changed_after_the_first_render()
    {
        var renamed = new Signal<string>("Rename");
        var (r, content) = Open(renamed);
        using var _ = r;

        renamed.Value = "Duplicate";
        r.KeyDown(content, "d");
        Assert.Equal("renamed", FocusedClass(r));

        Reopen(r);
        r.KeyDown(content, "r");
        Assert.NotEqual("renamed", FocusedClass(r));
    }

    [Fact]
    public void A_key_that_matches_nothing_reads_each_rendered_text_once_per_opening()
    {
        var (r, content) = Open();
        using var _ = r;

        // "Open…", "Rename", the empty item and "Word wrap" are read from the DOM; "New" and "Print" are not.
        var before = r.Dom.TextReads;
        r.KeyDown(content, "z");
        Assert.Equal(4, r.Dom.TextReads - before);

        // The same opening: the texts are kept, so another miss reads nothing.
        before = r.Dom.TextReads;
        r.KeyDown(content, "q");
        Assert.Equal(0, r.Dom.TextReads - before);

        // The next opening reads them again.
        Reopen(r);
        before = r.Dom.TextReads;
        r.KeyDown(content, "z");
        Assert.Equal(4, r.Dom.TextReads - before);
    }

    private static Menu KeyedMenu(Signal<IReadOnlyList<string>> items) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new MenuTrigger { Attributes = [Class("trigger")], ChildContent = new Slot("Actions") },
            new MenuContent
            {
                // Rich content and no TextValue, so typeahead reads each item's rendered text.
                ChildContent = new Slot(() => Each(items, v => v, v => new MenuItem
                {
                    Attributes = [Class(v)],
                    ChildContent = new Slot(() => Strong(Text(v))),
                }.Render())),
            },
        }),
    };

    [Fact]
    public void Texts_read_before_a_keyed_reorder_while_open_stay_with_their_items()
    {
        var items = new Signal<IReadOnlyList<string>>(["apple", "banana", "cherry", "coconut"]);
        using var r = TestRenderer.Render(KeyedMenu(items));
        r.Click(r.Find(".trigger"));
        var content = r.Find("[role=menu]");
        Assert.Equal("apple", FocusedClass(r));   // TestRenderer's click has no pointerdown, so it opens on the first item, as a key would

        // "c" moves on from apple: it reads and keeps banana and cherry, and stops at cherry.
        r.KeyDown(content, "c");
        Assert.Equal("cherry", FocusedClass(r));
        items.Value = ["coconut", "cherry", "apple", "banana"];

        // "c" again moves on from cherry, in the order shown now: apple (read now), banana (kept), then coconut (read).
        // Texts kept by position would have matched "cherry" at apple's new place.
        var before = r.Dom.TextReads;
        r.KeyDown(content, "c");
        Assert.Equal("coconut", FocusedClass(r));
        Assert.Equal(2, r.Dom.TextReads - before);
    }

    [Fact]
    public void An_item_without_text_is_skipped_and_TextValue_overrides_the_content()
    {
        var (r, content) = Open();
        using var _ = r;

        r.KeyDown(content, "e");   // "Export as PDF" is the content, but TextValue is "Print"
        Assert.Equal("new", FocusedClass(r));

        Reopen(r);
        r.KeyDown(content, "p");
        Assert.Equal("print", FocusedClass(r));

        Reopen(r);
        r.KeyDown(content, "⋯");
        Assert.Equal("new", FocusedClass(r));
    }

    [Fact]
    public void A_checked_item_matches_its_label_and_not_its_check_mark()
    {
        var (r, content) = Open(wrap: new Signal<bool>(true));
        using var _ = r;

        r.KeyDown(content, "w");
        Assert.Equal("wrap", FocusedClass(r));

        Reopen(r);
        r.KeyDown(content, "✓");
        Assert.Equal("new", FocusedClass(r));
    }
}

/// <summary>Select without TextValue: content that is only text is the option's text; other content is read for typeahead.</summary>
public class SelectTextTests
{
    private static Select NewSelect(Signal<string?> value, Signal<string> renamed) => new()
    {
        Value = value,
        ChildContent = new Slot(() => new Content[]
        {
            new SelectTrigger
            {
                Attributes = [Attr("aria-label", "Country")],
                ChildContent = new Slot(() => new SelectValue { Placeholder = "Pick one" }),
            },
            new SelectContent
            {
                ChildContent = new Slot(() => new Content[]
                {
                    // Only text, with the white space a template keeps around it.
                    new SelectItem { Value = "fr", ChildContent = new Slot("\n    France\n  ") },

                    // Rich content: read for typeahead; SelectValue shows the Value.
                    new SelectItem
                    {
                        Value = "dk",
                        ChildContent = new Slot(() => new Content[] { Span(Attr("aria-hidden", "true"), Text("🇩🇰")), Text(" Denmark") }),
                    },

                    // Rich content with a TextValue: the TextValue everywhere.
                    new SelectItem { Value = "fi", TextValue = "Finland", ChildContent = new Slot(() => new Content[] { Text("🇫🇮 "), Em(Text("Suomi")) }) },

                    // Text that changes after the first render.
                    new SelectItem { Value = "xx", ChildContent = new Slot(() => Text(() => renamed.Value)) },

                    // No content: the Value is its text, as before.
                    new SelectItem { Value = "germany" },
                }),
            },
        }),
    };

    private static TestRenderer Render(Signal<string?>? value = null, Signal<string>? renamed = null) =>
        TestRenderer.Render(NewSelect(value ?? new(null), renamed ?? new("Sweden")));

    private static TestElement Trigger(TestRenderer r) => r.Find("[role=combobox]");

    [Fact]
    public void SelectValue_shows_content_that_is_only_text_trimmed()
    {
        using var r = Render(new Signal<string?>("fr"));

        Assert.Equal("France", Trigger(r).Text);
    }

    [Fact]
    public void SelectValue_shows_the_Value_for_rich_content_and_the_TextValue_when_set()
    {
        var value = new Signal<string?>("dk");
        using var r = Render(value);
        Assert.Equal("dk", Trigger(r).Text);

        value.Value = "fi";
        Assert.Equal("Finland", Trigger(r).Text);

        value.Value = "germany";
        Assert.Equal("germany", Trigger(r).Text);
    }

    [Fact]
    public void Typeahead_on_the_closed_trigger_matches_text_and_rendered_content()
    {
        var value = new Signal<string?>(null);
        using var r = Render(value);

        r.KeyDown(Trigger(r), "f");
        Assert.Equal("fr", value.Value);

        r.KeyDown(Trigger(r), "f");
        Assert.Equal("fi", value.Value);   // "Finland" (TextValue), not "🇫🇮 Suomi"
    }

    [Fact]
    public void Typeahead_matches_rendered_content_without_its_aria_hidden_flag()
    {
        var value = new Signal<string?>(null);
        using var r = Render(value);

        r.KeyDown(Trigger(r), "d");

        Assert.Equal("dk", value.Value);   // " Denmark", read from the DOM
    }

    [Fact]
    public void Typeahead_in_the_open_list_matches_rendered_text_that_changed()
    {
        var renamed = new Signal<string>("Sweden");
        using var r = Render(renamed: renamed);
        r.Click(Trigger(r));
        var list = r.Find("[role=listbox]");

        renamed.Value = "Norway";
        r.KeyDown(list, "n");

        Assert.Equal("Norway", r.Focused?.Text);
    }

    [Fact]
    public void A_key_that_matches_nothing_in_the_open_list_reads_each_rendered_text_once_per_opening()
    {
        var renamed = new Signal<string>("Sweden");
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(Opened(NewSelect(new(null), renamed), open));
        r.Click(Trigger(r));
        var list = r.Find("[role=listbox]");

        // Denmark and the renamed option are read from the DOM; the others have their text.
        var before = r.Dom.TextReads;
        r.KeyDown(list, "z");
        Assert.Equal(2, r.Dom.TextReads - before);

        before = r.Dom.TextReads;
        r.KeyDown(list, "q");
        Assert.Equal(0, r.Dom.TextReads - before);

        // Closed by the caller and opened again: the text that changed meanwhile is read afresh.
        open.Value = false;
        renamed.Value = "Norway";
        r.Click(Trigger(r));
        r.KeyDown(r.Find("[role=listbox]"), "n");
        Assert.Equal("Norway", r.Focused?.Text);
    }

    private static Select KeyedSelect(Signal<IReadOnlyList<string>> fruits) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new SelectTrigger { Attributes = [Attr("aria-label", "Fruit")] },
            new SelectContent
            {
                // Rich content and no TextValue, so the open list's typeahead reads each option's rendered text.
                ChildContent = new Slot(() => Each(fruits, f => f, f => new SelectItem
                {
                    Value = f,
                    ChildContent = new Slot(() => Strong(Text(f))),
                }.Render())),
            },
        }),
    };

    private static string? HighlightedText(TestRenderer r) =>
        r.FindAll("[role=option][data-highlighted]").SingleOrDefault()?.Text;

    [Fact]
    public void Texts_read_before_a_keyed_reorder_in_the_open_list_stay_with_their_options()
    {
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "banana", "cherry", "coconut"]);
        using var r = TestRenderer.Render(KeyedSelect(fruits));
        r.Click(r.Find("[role=combobox]"));
        var list = r.Find("[role=listbox]");
        Assert.Equal("apple", HighlightedText(r));

        // "c" moves on from apple: it reads and keeps banana and cherry, and stops at cherry.
        r.KeyDown(list, "c");
        Assert.Equal("cherry", HighlightedText(r));
        fruits.Value = ["coconut", "cherry", "apple", "banana"];

        // "c" again moves on from cherry, in the order shown now: apple (read now), banana (kept), then coconut (read).
        // Texts kept by position would have matched "cherry" at apple's new place.
        var before = r.Dom.TextReads;
        r.KeyDown(list, "c");
        Assert.Equal("coconut", HighlightedText(r));
        Assert.Equal(2, r.Dom.TextReads - before);
    }

    [Fact]
    public void Typeahead_on_the_closed_trigger_reads_each_rendered_text_once_per_typed_search()
    {
        var fruits = new Signal<IReadOnlyList<string>>(["apple", "banana", "cherry"]);
        var select = KeyedSelect(fruits);
        var value = new Signal<string?>(null);
        select.Value = value;
        using var r = TestRenderer.Render(select);
        var trigger = r.Find("[role=combobox]");

        // A miss reads each option once; the next keys of the same search read nothing.
        var before = r.Dom.TextReads;
        r.KeyDown(trigger, "z");
        Assert.Equal(3, r.Dom.TextReads - before);
        before = r.Dom.TextReads;
        r.KeyDown(trigger, "z");
        r.KeyDown(trigger, "q");
        Assert.Equal(0, r.Dom.TextReads - before);
        Assert.Null(value.Value);

        // A new search, once the typeahead has timed out (its clock is the real one), reads afresh and still follows
        // a keyed reorder.
        fruits.Value = ["cherry", "banana", "apple"];
        Thread.Sleep(600);
        before = r.Dom.TextReads;
        r.KeyDown(trigger, "b");
        Assert.Equal("banana", value.Value);
        Assert.Equal(2, r.Dom.TextReads - before);   // cherry, then banana
    }

    private static Select Opened(Select select, Signal<bool> open)
    {
        select.Open = open;
        return select;
    }

    [Fact]
    public void Typeahead_does_not_match_an_aria_hidden_flag()
    {
        var value = new Signal<string?>(null);
        using var r = Render(value);

        // The first regional indicator of 🇩🇰: one character, as a key press gives it.
        r.KeyDown(Trigger(r), "\U0001F1E9");

        Assert.Null(value.Value);
    }
}
