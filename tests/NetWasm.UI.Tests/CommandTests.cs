using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The Command compound component (a cmdk-style command menu) in NwUi.Primitives.</summary>
public class CommandTests
{
    private static Command NewCommand(
        List<string>? ran = null, Signal<string>? search = null, bool shouldFilter = true, string? label = "Commands",
        Prop<bool> disabledCopy = default, bool alwaysRenderSeparator = false) => new()
    {
        Search = search,
        ShouldFilter = shouldFilter,
        Label = label,
        Attributes = [Class("palette")],
        ChildContent = new Slot(() => new Content[]
        {
            new CommandInput { Attributes = [Class("input"), Attr("placeholder", "Type a command")] },
            new CommandList
            {
                Attributes = [Class("list")],
                ChildContent = new Slot(() => new Content[]
                {
                    new CommandEmpty { Attributes = [Class("empty")], ChildContent = new Slot(() => Text("No results")) },
                    new CommandGroup
                    {
                        Heading = "Suggestions",
                        Attributes = [Class("suggestions")],
                        ChildContent = new Slot(() => new Content[]
                        {
                            new CommandItem { Value = "Calendar", OnSelect = v => ran?.Add(v) },
                            new CommandItem { Value = "Search emoji", Keywords = ["smiley"], OnSelect = v => ran?.Add(v) },
                            new CommandItem { Value = "Calculator", Disabled = true, OnSelect = v => ran?.Add(v) },
                        }),
                    },
                    new CommandSeparator { AlwaysRender = alwaysRenderSeparator },
                    new CommandGroup
                    {
                        Heading = "Settings",
                        Attributes = [Class("settings")],
                        ChildContent = new Slot(() => new Content[]
                        {
                            new CommandItem
                            {
                                Value = "Profile",
                                OnSelect = v => ran?.Add(v),
                                ChildContent = new Slot(() => new Content[] { Span(Text("Profile")), Span(Text("⌘P")) }),
                            },
                            new CommandItem { Value = "Copy", Disabled = disabledCopy, OnSelect = v => ran?.Add(v) },
                            new CommandItem { Value = "Settings", OnSelect = v => ran?.Add(v) },
                        }),
                    },
                }),
            },
        }),
    };

    private static TestElement InputOf(TestRenderer r) => r.Find("input[role=combobox]");

    private static string[] Shown(TestRenderer r) =>
        r.FindAll("[role=option]").Where(o => !o.HasAttribute("hidden")).Select(o => o.Text).ToArray();

    private static string[] Highlighted(TestRenderer r) =>
        r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();

    private static string? ActiveText(TestRenderer r) =>
        InputOf(r).GetAttribute("aria-activedescendant") is { } id ? r.Find("#" + id).Text : null;

    [Fact]
    public void Command_renders_an_always_expanded_combobox_with_a_listbox_of_grouped_options()
    {
        using var r = TestRenderer.Render(NewCommand());
        var input = InputOf(r);
        var list = r.Find("[role=listbox]");

        Assert.Single(r.FindAll("div.palette"));
        Assert.Equal("text", input.GetAttribute("type"));
        Assert.Equal("list", input.GetAttribute("aria-autocomplete"));
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Equal("off", input.GetAttribute("autocomplete"));
        Assert.Equal("false", input.GetAttribute("spellcheck"));
        Assert.Equal("Type a command", input.GetAttribute("placeholder"));
        Assert.Equal("Commands", input.GetAttribute("aria-label"));
        Assert.Equal("Commands", list.GetAttribute("aria-label"));
        Assert.Equal(list.GetAttribute("id"), input.GetAttribute("aria-controls"));
        Assert.True(list.HasAttribute("class"));

        var options = r.FindAll("[role=option]");
        Assert.Equal(["Calendar", "Search emoji", "Calculator", "Profile⌘P", "Copy", "Settings"], options.Select(o => o.Text));
        Assert.All(options, o => Assert.NotNull(o.GetAttribute("id")));
        Assert.Equal("true", options[2].GetAttribute("aria-disabled"));
        Assert.True(options[2].HasAttribute("data-disabled"));
        Assert.False(options[0].HasAttribute("aria-disabled"));

        // The first enabled item is the active descendant until the user moves.
        Assert.Equal("Calendar", ActiveText(r));
        Assert.Equal(["Calendar"], Highlighted(r));
        Assert.Equal("true", options[0].GetAttribute("aria-selected"));
        Assert.Equal("false", options[1].GetAttribute("aria-selected"));

        var group = r.Find(".suggestions [role=group]");
        var heading = r.Find("#" + group.GetAttribute("aria-labelledby"));
        Assert.Equal("Suggestions", heading.Text);
        Assert.Equal("true", heading.GetAttribute("aria-hidden"));
        Assert.Equal("presentation", r.Find(".suggestions").GetAttribute("role"));
        Assert.True(r.Find(".empty").HasAttribute("hidden"));
        Assert.False(r.Find("[role=separator]").HasAttribute("hidden"));
    }

    [Fact]
    public void Without_a_label_the_input_and_list_have_no_aria_label()
    {
        using var r = TestRenderer.Render(NewCommand(label: null));
        Assert.False(InputOf(r).HasAttribute("aria-label"));
        Assert.False(r.Find("[role=listbox]").HasAttribute("aria-label"));
    }

    [Fact]
    public void Typing_filters_by_value_and_keywords_case_insensitively_and_hides_empty_groups_and_separators()
    {
        var search = new Signal<string>("");
        using var r = TestRenderer.Render(NewCommand(search: search));
        var input = InputOf(r);

        r.Input(input, "  CAL ");
        Assert.Equal("  CAL ", search.Value);
        Assert.Equal(["Calendar", "Calculator"], Shown(r));
        Assert.False(r.Find(".suggestions").HasAttribute("hidden"));
        Assert.True(r.Find(".settings").HasAttribute("hidden"));
        Assert.True(r.Find("[role=separator]").HasAttribute("hidden"));
        Assert.True(r.Find(".empty").HasAttribute("hidden"));

        r.Input(input, "smil");
        Assert.Equal(["Search emoji"], Shown(r));
        Assert.Equal("Search emoji", ActiveText(r));

        r.Input(input, "zzz");
        Assert.Empty(Shown(r));
        Assert.True(r.Find(".suggestions").HasAttribute("hidden"));
        Assert.False(r.Find(".empty").HasAttribute("hidden"));
        Assert.False(InputOf(r).HasAttribute("aria-activedescendant"));

        r.Input(input, " ");
        Assert.Equal(6, Shown(r).Length);
        Assert.False(r.Find("[role=separator]").HasAttribute("hidden"));
        Assert.True(r.Find(".empty").HasAttribute("hidden"));
    }

    [Theory]
    [InlineData("ÉCLAIR", "éclair", true)]
    [InlineData("дом", "Мой ДОМ", true)]
    [InlineData("ΩΜ", "ωμέγα", true)]
    [InlineData("  ØRE ", "øre", true)]
    [InlineData("\U00010400", "x\U00010428", true)]
    [InlineData("e", "é", false)]   // no culture: an accent is a different letter, not a case
    public void The_filter_ignores_case_in_any_script(string search, string value, bool expected)
    {
        Assert.Equal(expected, CommandFilter.Matches(search, value, null));
        Assert.Equal(expected, CommandFilter.Matches(search, "-", [value]));
    }

    [Fact]
    public void A_search_set_by_the_caller_fills_the_input_and_filters()
    {
        var search = new Signal<string>("set");
        using var r = TestRenderer.Render(NewCommand(search: search));
        Assert.Equal("set", InputOf(r).Value);
        Assert.Equal(["Settings"], Shown(r));

        search.Value = "";
        Assert.Equal("", InputOf(r).Value);
        Assert.Equal(6, Shown(r).Length);
    }

    [Fact]
    public void AlwaysRender_keeps_the_separator_while_searching()
    {
        using var r = TestRenderer.Render(NewCommand(alwaysRenderSeparator: true));
        r.Input(InputOf(r), "cal");
        Assert.False(r.Find("[role=separator]").HasAttribute("hidden"));
    }

    [Fact]
    public void Keys_move_over_enabled_shown_items_without_wrapping()
    {
        using var r = TestRenderer.Render(NewCommand());
        var input = InputOf(r);
        r.Focus(input);

        r.KeyDown(input, "ArrowDown");
        Assert.Equal("Search emoji", ActiveText(r));
        r.KeyDown(input, "ArrowDown");
        Assert.Equal("Profile⌘P", ActiveText(r)); // Calculator is disabled
        r.KeyDown(input, "End");
        Assert.Equal("Settings", ActiveText(r));
        r.KeyDown(input, "ArrowDown");
        Assert.Equal("Settings", ActiveText(r));
        r.KeyDown(input, "Home");
        Assert.Equal("Calendar", ActiveText(r));
        r.KeyDown(input, "ArrowUp");
        Assert.Equal("Calendar", ActiveText(r));
        r.KeyDown(input, "PageDown");
        Assert.Equal("Settings", ActiveText(r));
        Assert.Equal(["Settings"], Highlighted(r));
        Assert.Equal(input, r.Focused);

        // A modified key is the app's (a shortcut), not a move.
        r.KeyDown(input, "Home", EventModifiers.Ctrl);
        Assert.Equal("Settings", ActiveText(r));

        // Filtered-out items are skipped too.
        r.Input(input, "s");
        Assert.Equal(["Search emoji", "Settings"], Shown(r));
        Assert.Equal("Search emoji", ActiveText(r));
        r.KeyDown(input, "ArrowDown");
        Assert.Equal("Settings", ActiveText(r));
    }

    [Fact]
    public void Typing_moves_the_highlight_back_to_the_first_match()
    {
        using var r = TestRenderer.Render(NewCommand());
        var input = InputOf(r);
        r.KeyDown(input, "End");
        Assert.Equal("Settings", ActiveText(r));

        r.Input(input, "e");
        Assert.Equal("Calendar", ActiveText(r));
    }

    [Fact]
    public void Enter_and_a_click_run_the_item_and_disabled_items_do_not_run()
    {
        var ran = new List<string>();
        using var r = TestRenderer.Render(NewCommand(ran));
        var input = InputOf(r);

        r.KeyDown(input, "ArrowDown");
        r.KeyDown(input, "Enter");
        Assert.Equal(["Search emoji"], ran);

        var options = r.FindAll("[role=option]");
        r.Click(options[3]);
        r.Click(options[2]);
        Assert.Equal(["Search emoji", "Profile"], ran);

        r.Input(input, "zzz");
        r.KeyDown(input, "Enter");
        Assert.Equal(["Search emoji", "Profile"], ran);
    }

    [Fact]
    public void Pointer_moves_highlight_enabled_items()
    {
        using var r = TestRenderer.Render(NewCommand());
        var options = r.FindAll("[role=option]");

        r.Dispatch(options[4], new DomEvent("pointermove"));
        Assert.Equal("Copy", ActiveText(r));
        r.Dispatch(options[2], new DomEvent("pointermove"));
        Assert.Equal("Copy", ActiveText(r));
    }

    [Fact]
    public void An_item_that_becomes_disabled_while_highlighted_hands_the_highlight_to_the_first_enabled_item()
    {
        var disabled = new Signal<bool>(false);
        using var r = TestRenderer.Render(NewCommand(disabledCopy: new Prop<bool>(() => disabled.Value)));
        r.Dispatch(r.FindAll("[role=option]")[4], new DomEvent("pointermove"));
        Assert.Equal("Copy", ActiveText(r));

        disabled.Value = true;
        Assert.Equal("Calendar", ActiveText(r));
        Assert.Equal("true", r.FindAll("[role=option]")[4].GetAttribute("aria-disabled"));
    }

    [Fact]
    public void With_ShouldFilter_off_the_caller_filters_and_nothing_is_hidden()
    {
        var search = new Signal<string>("");
        var names = new[] { "Alpha", "Beta", "Gamma" };
        using var r = TestRenderer.Render(new Command
        {
            Search = search,
            ShouldFilter = false,
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                new CommandList
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        Each(
                            () => names.Where(n => n.Contains(search.Value, StringComparison.Ordinal)).ToList(),
                            n => (search.Value, n),
                            n => new CommandItem { Value = n }.Render()),
                        new CommandSeparator(),
                        new CommandEmpty { Attributes = [Class("empty")], ChildContent = new Slot(() => Text("None")) },
                    }),
                },
            }),
        });
        var input = InputOf(r);

        r.Input(input, "a");
        Assert.Equal(["Alpha", "Beta", "Gamma"], Shown(r));
        Assert.False(r.Find("[role=separator]").HasAttribute("hidden"));

        r.Input(input, "mm");
        Assert.Equal(["Gamma"], r.FindAll("[role=option]").Select(o => o.Text));
        Assert.Equal("Gamma", ActiveText(r));
        Assert.True(r.Find(".empty").HasAttribute("hidden"));

        r.Input(input, "x");
        Assert.Empty(r.FindAll("[role=option]"));
        Assert.False(r.Find(".empty").HasAttribute("hidden"));
        Assert.False(input.HasAttribute("aria-activedescendant"));
    }

    [Fact]
    public void CommandDialog_puts_a_labelled_command_in_a_modal_dialog()
    {
        var open = new Signal<bool>(false);
        var ran = new List<string>();
        using var r = TestRenderer.Render(new CommandDialog
        {
            Open = open,
            Label = "Command menu",
            Attributes = [Class("palette-dialog")],
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                new CommandList
                {
                    ChildContent = new Slot(() => new CommandItem
                    {
                        Value = "Settings",
                        OnSelect = v =>
                        {
                            ran.Add(v);
                            open.Value = false;
                        },
                    }),
                },
            }),
        });
        var dialog = r.Find("dialog");
        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal("Command menu", dialog.GetAttribute("aria-label"));
        Assert.True(dialog.HasAttribute("class"));
        Assert.Equal("Command menu", InputOf(r).GetAttribute("aria-label"));

        open.Value = true;
        Assert.Equal("open", dialog.GetAttribute("data-state"));

        r.KeyDown(InputOf(r), "Enter");
        Assert.Equal(["Settings"], ran);
        Assert.Equal("closed", dialog.GetAttribute("data-state"));
    }
}
