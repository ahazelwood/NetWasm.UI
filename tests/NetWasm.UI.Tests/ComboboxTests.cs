using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The Combobox compound component (the APG editable combobox with list autocomplete) in NwUi.Primitives.</summary>
public class ComboboxTests
{
    private static readonly (string Value, string Text)[] Languages =
    [
        ("cs", "C#"),
        ("fs", "F#"),
        ("go", "Go"),
        ("rs", "Rust"),
        ("ts", "TypeScript"),
    ];

    // The caller filters: the items are the languages whose text contains the query (ASCII case-insensitive).
    private static Combobox NewCombobox(
        Signal<string>? query = null, Signal<string?>? value = null, string? defaultValue = null,
        Action<string>? onValueChange = null, Action<bool>? onOpenChange = null, Prop<bool> disabled = default,
        bool allowCustomValue = false, string? name = null, bool required = false, bool label = true)
    {
        query ??= new Signal<string>("");
        var q = query;
        return new Combobox
        {
            Query = q,
            Value = value,
            DefaultValue = defaultValue,
            OnValueChange = onValueChange,
            OnOpenChange = onOpenChange,
            Disabled = disabled,
            AllowCustomValue = allowCustomValue,
            Name = name,
            Required = required,
            Attributes = [Class("language")],
            ChildContent = new Slot(() => new Content[]
            {
                label ? new ComboboxLabel { ChildContent = new Slot(() => Text("Language")) } : Spread(),
                new ComboboxInput { Attributes = [Class("input")] },
                new ComboboxContent
                {
                    Attributes = [Class("list")],
                    ChildContent = new Slot(() => new Content[]
                    {
                        Each(
                            () => Languages.Where(l => l.Text.Contains(q.Value, StringComparison.OrdinalIgnoreCase)).ToList(),
                            l => (q.Value, l.Value),
                            l => new ComboboxItem { Value = l.Value, TextValue = l.Text, Disabled = l.Value == "fs" }.Render()),
                        new ComboboxEmpty { Attributes = [Class("empty")], ChildContent = new Slot(() => Text("No languages")) },
                    }),
                },
            }),
        };
    }

    private static (TestElement Input, TestElement List) Parts(TestRenderer r) =>
        (r.Find("input[role=combobox]"), r.Find("[role=listbox]"));

    private static string[] Options(TestRenderer r) => r.FindAll("[role=option]").Select(o => o.Text).ToArray();

    private static string[] Highlighted(TestRenderer r) =>
        r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();

    private static string? ActiveText(TestRenderer r, TestElement input) =>
        input.GetAttribute("aria-activedescendant") is { } id ? r.Find("#" + id).Text : null;

    [Fact]
    public void Combobox_renders_the_aria_of_an_editable_combobox()
    {
        using var r = TestRenderer.Render(NewCombobox());
        var (input, list) = Parts(r);
        var label = r.Find("label");

        Assert.Equal("display:contents", r.Find(".language").GetAttribute("style"));
        Assert.Equal("text", input.GetAttribute("type"));
        Assert.Equal("list", input.GetAttribute("aria-autocomplete"));
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal("off", input.GetAttribute("autocomplete"));
        Assert.Equal(list.GetAttribute("id"), input.GetAttribute("aria-controls"));
        Assert.False(input.HasAttribute("aria-activedescendant"));
        Assert.False(input.HasAttribute("aria-haspopup"));
        Assert.Equal(input.GetAttribute("id"), label.GetAttribute("for"));
        Assert.Equal(label.GetAttribute("id"), list.GetAttribute("aria-labelledby"));
        Assert.Equal("closed", input.GetAttribute("data-state"));
        Assert.Equal("manual", list.GetAttribute("popover"));
        Assert.Null(list.GetAttribute("tabindex"));
        Assert.Equal("start", list.GetAttribute("data-align"));
        Assert.Equal(
            "position:fixed;inset:auto;margin:0;top:0;left:0;min-width:var(--nwui-anchor-width);max-height:var(--nwui-available-height)",
            list.GetAttribute("style"));

        var options = r.FindAll("[role=option]");
        Assert.Equal(["C#", "F#", "Go", "Rust", "TypeScript"], Options(r));
        Assert.All(options, o => Assert.NotNull(o.GetAttribute("id")));
        Assert.All(options, o => Assert.Null(o.GetAttribute("tabindex")));
        Assert.All(options, o => Assert.Equal("false", o.GetAttribute("aria-selected")));
        Assert.Equal("true", options[1].GetAttribute("aria-disabled"));
        Assert.True(options[1].HasAttribute("data-disabled"));
        Assert.True(r.Find(".empty").HasAttribute("hidden"));
    }

    [Fact]
    public void Without_a_label_the_list_has_no_aria_labelledby()
    {
        using var r = TestRenderer.Render(NewCombobox(label: false));
        Assert.False(Parts(r).List.HasAttribute("aria-labelledby"));
    }

    [Fact]
    public void Typing_opens_the_list_filters_it_and_highlights_the_first_option_while_focus_stays_in_the_input()
    {
        var query = new Signal<string>("");
        var opened = new List<bool>();
        using var r = TestRenderer.Render(NewCombobox(query, onOpenChange: opened.Add));
        var (input, list) = Parts(r);
        r.Focus(input);

        r.Input(input, "t");

        Assert.Equal("t", query.Value);
        Assert.Equal([true], opened);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Equal("open", list.GetAttribute("data-state"));
        Assert.Equal(["Rust", "TypeScript"], Options(r));
        Assert.Equal(["Rust"], Highlighted(r));
        Assert.Equal("Rust", ActiveText(r, input));
        Assert.Equal(input, r.Focused);

        r.Input(input, "ty");
        Assert.Equal(["TypeScript"], Highlighted(r));
        Assert.Equal("TypeScript", ActiveText(r, input));

        r.Input(input, "x");
        Assert.Empty(Options(r));
        Assert.False(input.HasAttribute("aria-activedescendant"));
        Assert.False(r.Find(".empty").HasAttribute("hidden"));
        Assert.Equal("No languages", r.Find(".empty").Text);
    }

    [Fact]
    public void Arrow_keys_open_on_the_selected_option_move_without_focus_and_enter_picks()
    {
        var changes = new List<string>();
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(NewCombobox(query, defaultValue: "go", onValueChange: changes.Add));
        var (input, _) = Parts(r);
        r.Focus(input);

        // The selected option's text is put in the input once the option is built.
        Assert.Equal("Go", query.Value);
        Assert.Equal("Go", input.Value);

        // Clear the filter, then open on the selected option.
        r.Input(input, "");
        r.KeyDown(input, "Escape");
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        r.KeyDown(input, "ArrowDown");
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Equal(["Go"], Highlighted(r));
        Assert.Equal("Go", ActiveText(r, input));
        Assert.Equal(input, r.Focused);

        r.KeyDown(input, "ArrowUp");   // skips the disabled F#
        Assert.Equal(["C#"], Highlighted(r));
        Assert.Equal("C#", ActiveText(r, input));
        Assert.Equal(input, r.Focused);

        r.KeyDown(input, "End");
        Assert.Equal(["TypeScript"], Highlighted(r));
        r.KeyDown(input, "ArrowDown");   // stops at the end
        Assert.Equal(["TypeScript"], Highlighted(r));
        r.KeyDown(input, "Home");
        Assert.Equal(["C#"], Highlighted(r));
        r.KeyDown(input, "PageDown");
        Assert.Equal(["TypeScript"], Highlighted(r));
        r.KeyDown(input, "ArrowUp");

        r.KeyDown(input, "Enter");
        Assert.Equal(["rs"], changes);
        Assert.Equal("Rust", query.Value);
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal(input, r.Focused);

        // Reopening starts on the selected option.
        r.Input(input, "");
        r.KeyDown(input, "Escape");
        r.KeyDown(input, "ArrowDown");
        Assert.Equal(["Rust"], Highlighted(r));
        Assert.Equal("true", r.Find("[role=option][data-highlighted]").GetAttribute("aria-selected"));
        Assert.Equal("checked", r.Find("[role=option][data-highlighted]").GetAttribute("data-state"));
    }

    [Fact]
    public void Arrow_up_opens_on_the_last_option_and_alt_arrows_open_without_a_highlight_and_close()
    {
        using var r = TestRenderer.Render(NewCombobox());
        var (input, _) = Parts(r);

        r.KeyDown(input, "ArrowUp");
        Assert.Equal(["TypeScript"], Highlighted(r));

        r.KeyDown(input, "ArrowUp", EventModifiers.Alt);
        Assert.Equal("false", input.GetAttribute("aria-expanded"));

        r.KeyDown(input, "ArrowDown", EventModifiers.Alt);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        Assert.Empty(Highlighted(r));
        Assert.False(input.HasAttribute("aria-activedescendant"));

        r.KeyDown(input, "ArrowDown");
        Assert.Equal(["C#"], Highlighted(r));
    }

    [Fact]
    public void Escape_closes_and_a_second_escape_clears_the_input_and_the_value()
    {
        var value = new Signal<string?>("rs");
        var query = new Signal<string>("");
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewCombobox(query, value, onValueChange: changes.Add));
        var (input, _) = Parts(r);
        Assert.Equal("Rust", query.Value);

        r.Input(input, "Rus");
        r.KeyDown(input, "Escape");
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal("Rus", query.Value);
        Assert.Equal("rs", value.Value);

        r.KeyDown(input, "Escape");
        Assert.Equal("", query.Value);
        Assert.Equal("", input.Value);
        Assert.Equal("", value.Value);
        Assert.Equal([""], changes);
    }

    [Fact]
    public void Leaving_the_input_restores_the_selected_text_or_picks_an_exact_match()
    {
        var query = new Signal<string>("");
        var value = new Signal<string?>("go");
        using var r = TestRenderer.Render(NewCombobox(query, value));
        var (input, _) = Parts(r);

        r.Input(input, "ru");
        r.Dispatch(input, new DomEvent("focusout"));
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal("Go", query.Value);
        Assert.Equal("go", value.Value);

        // Typing the whole text of an option picks it.
        r.Input(input, "Rust");
        r.Dispatch(input, new DomEvent("focusout"));
        Assert.Equal("rs", value.Value);
        Assert.Equal("Rust", query.Value);

        // An emptied input clears the value.
        r.Input(input, "");
        r.Dispatch(input, new DomEvent("focusout"));
        Assert.Equal("", value.Value);
        Assert.Equal("", query.Value);
    }

    [Fact]
    public void With_allow_custom_value_unmatched_text_becomes_the_value()
    {
        var query = new Signal<string>("");
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewCombobox(query, onValueChange: changes.Add, allowCustomValue: true));
        var (input, _) = Parts(r);

        r.Input(input, "Zig");
        Assert.Empty(Highlighted(r));
        r.KeyDown(input, "Enter");
        Assert.Equal(["Zig"], changes);
        Assert.Equal("Zig", query.Value);
        Assert.Equal("false", input.GetAttribute("aria-expanded"));

        r.Input(input, "Elm");
        r.Dispatch(input, new DomEvent("focusout"));
        Assert.Equal(["Zig", "Elm"], changes);
        Assert.Equal("Elm", query.Value);
    }

    [Fact]
    public void Clicks_pick_enabled_options_and_the_pointer_highlights_without_focus()
    {
        var query = new Signal<string>("");
        var value = new Signal<string?>(null);
        using var r = TestRenderer.Render(NewCombobox(query, value));
        var (input, _) = Parts(r);
        r.Focus(input);

        r.Click(input);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));
        var options = r.FindAll("[role=option]");

        r.Dispatch(options[1], new DomEvent("pointermove"));
        Assert.Equal(["C#"], Highlighted(r));
        r.Dispatch(options[2], new DomEvent("pointermove"));
        Assert.Equal(["Go"], Highlighted(r));
        Assert.Equal(input, r.Focused);

        r.Click(options[1]);
        Assert.Null(value.Value);
        Assert.Equal("true", input.GetAttribute("aria-expanded"));

        r.Click(options[2]);
        Assert.Equal("go", value.Value);
        Assert.Equal("Go", query.Value);
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
        Assert.Equal(input, r.Focused);
    }

    [Fact]
    public void A_value_set_from_outside_updates_the_input_text()
    {
        var query = new Signal<string>("");
        var value = new Signal<string?>(null);
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewCombobox(query, value, onValueChange: changes.Add));
        var (input, _) = Parts(r);
        Assert.Equal("", input.Value);

        value.Value = "ts";
        Assert.Equal("TypeScript", input.Value);

        value.Value = null;
        Assert.Equal("", input.Value);

        // The text "Rust" filters TypeScript out: a value set to it empties the query so its option is built.
        value.Value = "rs";
        Assert.Equal("Rust", input.Value);
        value.Value = "ts";
        Assert.Equal("TypeScript", query.Value);
        Assert.Empty(changes);
    }

    [Fact]
    public void Disabled_combobox_does_not_open()
    {
        var disabled = new Signal<bool>(true);
        using var r = TestRenderer.Render(NewCombobox(disabled: disabled, name: "language"));
        var (input, _) = Parts(r);

        Assert.True(input.HasAttribute("disabled"));
        Assert.True(input.HasAttribute("data-disabled"));
        Assert.True(r.Find("input[name=language]").HasAttribute("disabled"));

        r.KeyDown(input, "ArrowDown");
        r.Click(input);
        Assert.Equal("false", input.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void With_a_name_a_form_input_carries_the_value_not_the_text()
    {
        using var r = TestRenderer.Render(NewCombobox(defaultValue: "cs", name: "language", required: true));
        var (input, _) = Parts(r);
        var form = r.Find("input[name=language]");

        Assert.Equal("cs", form.Value);
        Assert.True(form.HasAttribute("required"));
        Assert.Equal("true", input.GetAttribute("aria-required"));
        Assert.Null(input.GetAttribute("name"));

        r.Input(input, "Go");
        r.KeyDown(input, "Enter");
        Assert.Equal("go", form.Value);

        r.Focus(form);
        r.AdvanceTime(1);
        Assert.Equal(input, r.Focused);
    }

    [Fact]
    public void A_form_reset_puts_the_initial_value_and_its_text_back()
    {
        var changes = new List<string>();
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(NewCombobox(query, defaultValue: "cs", onValueChange: changes.Add, name: "language"));
        var (input, _) = Parts(r);
        var form = r.Find("input[name=language]");
        Assert.Equal("C#", input.Value);

        r.Input(input, "Go");
        r.KeyDown(input, "Enter");
        Assert.Equal("go", form.Value);

        // The reset empties the text input too (it has no value attribute); the check writes both back.
        SelectTests.ResetForm(r, input, form);
        Assert.Equal("Go", input.Value);
        Assert.Equal("go", form.Value);

        r.Dispatch(form, new DomEvent("invalid"));
        Assert.Equal("C#", input.Value);
        Assert.Equal("C#", query.Value);
        Assert.Equal("cs", form.Value);
        Assert.Equal(["go", "cs"], changes);

        // Text typed over the initial value goes back to its text, with nothing to report.
        r.Input(input, "Ru");
        SelectTests.ResetForm(r, input, form);
        r.Dispatch(form, new DomEvent("invalid"));
        Assert.Equal("C#", input.Value);
        Assert.Equal("cs", form.Value);
        Assert.Equal(["go", "cs"], changes);
    }

    [Fact]
    public void A_form_reset_of_a_custom_value_without_a_start_value_empties_the_input()
    {
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewCombobox(onValueChange: changes.Add, allowCustomValue: true, name: "language"));
        var (input, _) = Parts(r);
        var form = r.Find("input[name=language]");

        r.Input(input, "Zig");
        r.Dispatch(input, new DomEvent("focusout"));
        Assert.Equal("Zig", form.Value);

        SelectTests.ResetForm(r, input, form);
        r.Dispatch(form, new DomEvent("invalid"));
        Assert.Equal("", input.Value);
        Assert.Equal("", form.Value);
        Assert.Equal(["Zig", ""], changes);
    }

    // Languages in two groups, keyed by the query so each query builds the groups and their options in order.
    private static Combobox NewGroupedCombobox(Signal<string> query, bool labels = true) => new()
    {
        Query = query,
        ChildContent = new Slot(() => new Content[]
        {
            new ComboboxInput { Attributes = [Attr("aria-label", "Language")] },
            new ComboboxContent
            {
                ChildContent = new Slot(() => new Content[]
                {
                    Each(
                        () => new[] { ("Functional", new[] { "F#", "Haskell" }), ("Systems", new[] { "Go", "Rust" }) }.ToList(),
                        g => (query.Value, g.Item1),
                        g => new ComboboxGroup
                        {
                            Attributes = [Class(g.Item1)],
                            ChildContent = new Slot(() => new Content[]
                            {
                                labels ? new ComboboxGroupLabel { ChildContent = new Slot(() => Text(g.Item1)) } : Spread(),
                                Each(
                                    () => g.Item2.Where(t => t.Contains(query.Value, StringComparison.OrdinalIgnoreCase)).ToList(),
                                    t => t,
                                    t => new ComboboxItem { Value = t }.Render()),
                            }),
                        }.Render()),
                }),
            },
        }),
    };

    [Fact]
    public void A_group_is_labelled_by_its_label_and_hidden_while_it_has_no_options()
    {
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(NewGroupedCombobox(query));
        var input = r.Find("input[role=combobox]");
        TestElement Group(string name) => r.Find("." + name);

        var functional = Group("Functional");
        Assert.Equal("group", functional.GetAttribute("role"));
        var label = r.Find("#" + functional.GetAttribute("aria-labelledby"));
        Assert.Equal("Functional", label.Text);
        Assert.Null(label.GetAttribute("role"));
        Assert.NotEqual(functional.GetAttribute("aria-labelledby"), Group("Systems").GetAttribute("aria-labelledby"));
        Assert.False(functional.HasAttribute("hidden"));

        // The keys move across the groups in order, and skip the labels.
        r.Focus(input);
        r.KeyDown(input, "ArrowDown");
        Assert.Equal(["F#"], Highlighted(r));
        r.KeyDown(input, "ArrowDown");
        r.KeyDown(input, "ArrowDown");
        Assert.Equal(["Go"], Highlighted(r));
        r.KeyDown(input, "End");
        Assert.Equal(["Rust"], Highlighted(r));

        // A group the query filters out is hidden, with its label; it shows again with options.
        r.Input(input, "r");
        Assert.Equal(["Rust"], Options(r));
        Assert.True(Group("Functional").HasAttribute("hidden"));
        Assert.False(Group("Systems").HasAttribute("hidden"));
        Assert.Equal(["Rust"], Highlighted(r));

        r.Input(input, "a");
        Assert.Equal(["Haskell"], Options(r));
        Assert.False(Group("Functional").HasAttribute("hidden"));
        Assert.True(Group("Systems").HasAttribute("hidden"));

        r.Input(input, "");
        Assert.Equal(["F#", "Haskell", "Go", "Rust"], Options(r));
        Assert.False(Group("Systems").HasAttribute("hidden"));
    }

    [Fact]
    public void A_group_without_a_label_has_no_aria_labelledby_and_a_label_outside_a_group_is_plain()
    {
        using (var r = TestRenderer.Render(NewGroupedCombobox(new Signal<string>(""), labels: false)))
        {
            Assert.False(r.Find(".Functional").HasAttribute("aria-labelledby"));
        }

        using var plain = TestRenderer.Render(new ComboboxGroupLabel { Attributes = [Class("heading")], ChildContent = new Slot(() => Text("Fruit")) });
        Assert.Null(plain.Find(".heading").GetAttribute("id"));
    }
}
