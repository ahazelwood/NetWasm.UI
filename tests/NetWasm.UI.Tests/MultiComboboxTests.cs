using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The MultiCombobox compound component (multi-select combobox with chips) in NwUi.Primitives.</summary>
public class MultiComboboxTests
{
    private static readonly (string Value, string Text)[] Languages =
    [
        ("cs", "C#"),
        ("fs", "F#"),
        ("go", "Go"),
        ("rs", "Rust"),
        ("ts", "TypeScript"),
    ];

    private static string TextOf(string value) => Languages.FirstOrDefault(l => l.Value == value).Text ?? value;

    // Controlled: the chips are rendered from the values, keyed by value. The caller filters by the query.
    private static MultiCombobox NewMultiCombobox(
        Signal<IReadOnlyList<string>> values, Signal<string>? query = null,
        Action<IReadOnlyList<string>>? onValuesChange = null, Action<bool>? onOpenChange = null,
        Prop<bool> disabled = default, string? name = null, bool required = false)
    {
        query ??= new Signal<string>("");
        var q = query;
        return new MultiCombobox
        {
            Values = values,
            Query = q,
            OnValuesChange = onValuesChange,
            OnOpenChange = onOpenChange,
            Disabled = disabled,
            Name = name,
            Required = required,
            Attributes = [Class("languages")],
            ChildContent = new Slot(() => new Content[]
            {
                new MultiComboboxLabel { ChildContent = new Slot(() => Text("Languages")) },
                new MultiComboboxChips
                {
                    Attributes = [Class("chips")],
                    ChildContent = new Slot(() => new Content[]
                    {
                        Each(
                            values,
                            v => v,
                            v => new MultiComboboxChip
                            {
                                Value = v,
                                Attributes = [Class("chip")],
                                ChildContent = new Slot(() => new Content[]
                                {
                                    Text(TextOf(v)),
                                    new MultiComboboxChipRemove { Attributes = [Attr("aria-label", "Remove " + TextOf(v))] },
                                }),
                            }.Render()),
                        new MultiComboboxInput(),
                    }),
                },
                new MultiComboboxContent
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        Each(
                            () => Languages.Where(l => l.Text.Contains(q.Value, StringComparison.OrdinalIgnoreCase)).ToList(),
                            l => (q.Value, l.Value),
                            l => new MultiComboboxItem { Value = l.Value, TextValue = l.Text, Disabled = l.Value == "fs" }.Render()),
                        new MultiComboboxEmpty { Attributes = [Class("empty")], ChildContent = new Slot(() => Text("No languages")) },
                    }),
                },
            }),
        };
    }

    private static (TestElement Input, TestElement List) Parts(TestRenderer r) =>
        (r.Find("input[role=combobox]"), r.Find("[role=listbox]"));

    private static string[] Options(TestRenderer r) => r.FindAll("[role=option]").Select(o => o.Text).ToArray();

    private static string[] Checked(TestRenderer r) =>
        r.FindAll("[role=option][aria-selected=true]").Select(o => o.Text).ToArray();

    private static string[] Highlighted(TestRenderer r) =>
        r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();

    private static string[] Chips(TestRenderer r) => r.FindAll(".chip").Select(c => c.GetAttribute("data-value")!).ToArray();

    private static Signal<IReadOnlyList<string>> Values(params string[] values) => new(values);

    [Fact]
    public void MultiCombobox_renders_a_multiselectable_listbox_with_the_selected_options_checked()
    {
        using var r = TestRenderer.Render(NewMultiCombobox(Values("go", "cs")));
        var (input, list) = Parts(r);
        var label = r.Find("label");

        Assert.Equal("display:contents", r.Find(".languages").GetAttribute("style"));
        Assert.Equal("true", list.GetAttribute("aria-multiselectable"));
        Assert.Equal("listbox", list.GetAttribute("role"));
        Assert.Equal("list", input.GetAttribute("aria-autocomplete"));
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal(list.GetAttribute("id"), input.GetAttribute("aria-controls"));
        Assert.Equal(input.GetAttribute("id"), label.GetAttribute("for"));
        Assert.Equal(label.GetAttribute("id"), list.GetAttribute("aria-labelledby"));
        Assert.Equal("manual", list.GetAttribute("popover"));

        Assert.Equal(["C#", "Go"], Checked(r));
        Assert.Equal("checked", r.FindAll("[role=option]")[2].GetAttribute("data-state"));
        Assert.Equal("unchecked", r.FindAll("[role=option]")[3].GetAttribute("data-state"));
        Assert.Equal(["go", "cs"], Chips(r));
        Assert.Equal("button", r.Find(".chip button").GetAttribute("type"));
    }

    [Fact]
    public void Enter_toggles_the_highlighted_option_keeps_the_list_open_and_empties_the_query()
    {
        var values = Values();
        var query = new Signal<string>("");
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewMultiCombobox(values, query, onValuesChange: v => changes.Add(string.Join(",", v))));
        var (input, list) = Parts(r);
        r.Focus(input);

        r.Input(input, "r");
        Assert.Equal(["Rust", "TypeScript"], Options(r));
        Assert.Equal(["Rust"], Highlighted(r));

        r.KeyDown(input, "Enter");
        Assert.Equal(["rs"], values.Value);
        Assert.Equal("", query.Value);
        Assert.Equal("", input.Value);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Equal("open", list.GetAttribute("data-state"));
        Assert.Equal(5, Options(r).Length);

        // The picked option stays highlighted after the options are built again.
        Assert.Equal(["Rust"], Highlighted(r));
        Assert.Equal(["Rust"], Checked(r));
        Assert.Equal(["rs"], Chips(r));
        Assert.Equal(input, r.Focused);

        r.KeyDown(input, "ArrowDown");
        r.KeyDown(input, "Enter");
        Assert.Equal(["rs", "ts"], values.Value);
        Assert.Equal(["Rust", "TypeScript"], Checked(r));

        // Picking a selected option takes it out.
        r.KeyDown(input, "ArrowUp");
        r.KeyDown(input, "Enter");
        Assert.Equal(["ts"], values.Value);
        Assert.Equal(["rs", "rs,ts", "ts"], changes);
    }

    [Fact]
    public void Arrow_keys_open_on_the_first_or_last_option_and_skip_disabled_ones()
    {
        using var r = TestRenderer.Render(NewMultiCombobox(Values()));
        var (input, _) = Parts(r);
        r.Focus(input);

        r.KeyDown(input, "ArrowDown");
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Equal(["C#"], Highlighted(r));
        r.KeyDown(input, "ArrowDown");   // skips the disabled F#
        Assert.Equal(["Go"], Highlighted(r));
        Assert.Equal(r.Find("[role=option][data-highlighted]").GetAttribute("id"), input.GetAttribute("aria-activedescendant"));

        r.KeyDown(input, "ArrowUp", EventModifiers.Alt);
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        r.KeyDown(input, "ArrowUp");
        Assert.Equal(["TypeScript"], Highlighted(r));
    }

    [Fact]
    public void Clicks_toggle_options_and_chip_remove_buttons_remove_values_without_moving_the_focus()
    {
        var values = Values("cs");
        using var r = TestRenderer.Render(NewMultiCombobox(values));
        var (input, _) = Parts(r);
        r.Focus(input);
        r.Click(input);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        var options = r.FindAll("[role=option]");

        r.Dispatch(options[2], new DomEvent("pointermove"));
        Assert.Equal(["Go"], Highlighted(r));

        r.Click(options[1]);   // disabled
        Assert.Equal(["cs"], values.Value);

        r.Click(options[2]);
        Assert.Equal(["cs", "go"], values.Value);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Equal(input, r.Focused);

        r.Click(r.Find(".chip[data-value=cs] button"));
        Assert.Equal(["go"], values.Value);
        Assert.Equal(["go"], Chips(r));
        Assert.Equal(["Go"], Checked(r));
        Assert.Equal(input, r.Focused);
    }

    [Fact]
    public void Backspace_in_an_empty_input_removes_the_last_value()
    {
        var values = Values("cs", "go");
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(NewMultiCombobox(values, query));
        var (input, _) = Parts(r);
        r.Focus(input);

        r.Input(input, "r");
        r.KeyDown(input, "Backspace");
        Assert.Equal(["cs", "go"], values.Value);

        r.Input(input, "");
        r.KeyDown(input, "Backspace");
        Assert.Equal(["cs"], values.Value);
        r.KeyDown(input, "Backspace");
        Assert.Empty(values.Value);
        r.KeyDown(input, "Backspace");
        Assert.Empty(values.Value);
    }

    [Fact]
    public void Escape_closes_then_empties_the_input_and_leaving_the_input_closes_and_empties_it()
    {
        var values = Values("cs");
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(NewMultiCombobox(values, query));
        var (input, _) = Parts(r);
        r.Focus(input);

        r.Input(input, "g");
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        r.KeyDown(input, "Escape");
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal("g", query.Value);
        r.KeyDown(input, "Escape");
        Assert.Equal("", query.Value);
        Assert.Equal(["cs"], values.Value);

        r.Input(input, "ru");
        r.Dispatch(input, new DomEvent("focusout"));
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal("", query.Value);
        Assert.Equal(["cs"], values.Value);
    }

    [Fact]
    public void Values_set_from_outside_update_the_options_and_chips_without_a_report()
    {
        var values = Values();
        var changes = 0;
        using var r = TestRenderer.Render(NewMultiCombobox(values, onValuesChange: _ => changes++));

        values.Value = ["ts", "rs"];
        Assert.Equal(["Rust", "TypeScript"], Checked(r));
        Assert.Equal(["ts", "rs"], Chips(r));

        values.Value = [];
        Assert.Empty(Checked(r));
        Assert.Empty(Chips(r));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Disabled_multi_combobox_does_not_open_or_change()
    {
        var values = Values("cs");
        var disabled = new Signal<bool>(true);
        using var r = TestRenderer.Render(NewMultiCombobox(values, disabled: disabled, name: "langs"));
        var (input, _) = Parts(r);

        Assert.True(input.HasAttribute("disabled"));
        Assert.True(r.Find(".chips").HasAttribute("data-disabled"));
        Assert.True(r.Find(".chip button").HasAttribute("disabled"));
        Assert.True(r.Find("input[name=langs]").HasAttribute("disabled"));

        r.KeyDown(input, "ArrowDown");
        r.Click(input);
        r.KeyDown(input, "Backspace");
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal(["cs"], values.Value);

        disabled.Value = false;
        Assert.False(r.Find("input[name=langs]").HasAttribute("disabled"));
    }

    [Fact]
    public void With_a_name_each_value_has_a_hidden_form_input_and_required_needs_one()
    {
        var values = Values("go", "cs");
        using var r = TestRenderer.Render(NewMultiCombobox(values, name: "langs", required: true));
        var (input, _) = Parts(r);
        string[] Submitted() => r.FindAll("input[name=langs]").Select(i => i.GetAttribute("value")!).ToArray();

        Assert.Equal(["go", "cs"], Submitted());
        Assert.All(r.FindAll("input[name=langs]"), i => Assert.Equal("hidden", i.GetAttribute("type")));
        Assert.Equal("true", input.GetAttribute("aria-required"));
        Assert.Null(input.GetAttribute("name"));

        // An unnamed input takes part in validation: it is empty while there are no values.
        var check = r.Find("input[required]");
        Assert.Null(check.GetAttribute("name"));
        Assert.Equal("go", check.Value);

        r.Focus(input);
        r.KeyDown(input, "ArrowDown");
        r.KeyDown(input, "ArrowDown");
        r.KeyDown(input, "Enter");   // Go
        Assert.Equal(["cs"], Submitted());

        values.Value = [];
        Assert.Empty(Submitted());
        Assert.Equal("", check.Value);

        r.Focus(check);
        r.AdvanceTime(1);
        Assert.Equal(input, r.Focused);
    }

    [Fact]
    public void A_form_reset_puts_the_initial_values_back_and_empties_the_input()
    {
        var changes = new List<string>();
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(new MultiCombobox
        {
            DefaultValues = ["cs"],
            Query = query,
            Name = "langs",
            OnValuesChange = v => changes.Add(string.Join(",", v)),
            ChildContent = new Slot(() => new Content[]
            {
                new MultiComboboxInput { Attributes = [Attr("aria-label", "Languages")] },
                new MultiComboboxContent
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        new MultiComboboxItem { Value = "cs" },
                        new MultiComboboxItem { Value = "go" },
                    }),
                },
            }),
        });
        var input = r.Find("input[role=combobox]");
        var check = r.Find("input[pattern]");
        string[] Submitted() => r.FindAll("input[name=langs]").Select(i => i.GetAttribute("value")!).ToArray();
        Assert.Equal(["cs"], Submitted());

        r.Click(r.FindAll("[role=option]")[1]);
        Assert.Equal(["cs", "go"], Submitted());
        r.Input(input, "x");

        SelectTests.ResetForm(r, input, check);
        r.Dispatch(check, new DomEvent("invalid"));
        Assert.Equal(["cs"], Submitted());
        Assert.Equal("", query.Value);
        Assert.Equal("", input.Value);
        Assert.Equal(["cs,go", "cs"], changes);

        // Nothing changed: nothing to report.
        SelectTests.ResetForm(r, input, check);
        r.Dispatch(check, new DomEvent("invalid"));
        Assert.Equal(["cs,go", "cs"], changes);
    }

    [Fact]
    public void Groups_are_labelled_and_hidden_while_they_have_no_options()
    {
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(new MultiCombobox
        {
            Query = query,
            ChildContent = new Slot(() => new Content[]
            {
                new MultiComboboxInput { Attributes = [Attr("aria-label", "Languages")] },
                new MultiComboboxContent
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        Each(
                            () => new[] { ("Functional", new[] { "F#", "Haskell" }), ("Systems", new[] { "Go", "Rust" }) }.ToList(),
                            g => (query.Value, g.Item1),
                            g => new MultiComboboxGroup
                            {
                                Attributes = [Class(g.Item1)],
                                ChildContent = new Slot(() => new Content[]
                                {
                                    new MultiComboboxGroupLabel { ChildContent = new Slot(() => Text(g.Item1)) },
                                    Each(
                                        () => g.Item2.Where(t => t.Contains(query.Value, StringComparison.OrdinalIgnoreCase)).ToList(),
                                        t => t,
                                        t => new MultiComboboxItem { Value = t }.Render()),
                                }),
                            }.Render()),
                    }),
                },
            }),
        });
        var input = r.Find("input[role=combobox]");
        var functional = r.Find(".Functional");
        Assert.Equal("group", functional.GetAttribute("role"));
        Assert.Equal("Functional", r.Find("#" + functional.GetAttribute("aria-labelledby")).Text);

        r.Focus(input);
        r.Input(input, "r");
        Assert.Equal(["Rust"], Options(r));
        Assert.True(r.Find(".Functional").HasAttribute("hidden"));
        Assert.False(r.Find(".Systems").HasAttribute("hidden"));
    }
}
