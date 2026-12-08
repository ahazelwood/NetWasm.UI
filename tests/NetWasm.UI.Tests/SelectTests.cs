using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The Select compound component (the APG select-only combobox) in NwUi.Primitives.</summary>
public class SelectTests
{
    private static Select NewSelect(
        Signal<string?>? value = null, string? defaultValue = null, Action<string>? onValueChange = null,
        Action<bool>? onOpenChange = null, Prop<bool> disabled = default, string? name = null, bool required = false) => new()
    {
        Value = value,
        DefaultValue = defaultValue,
        OnValueChange = onValueChange,
        OnOpenChange = onOpenChange,
        Disabled = disabled,
        Name = name,
        Required = required,
        Attributes = [Class("fruit")],
        ChildContent = new Slot(() => new Content[]
        {
            new SelectTrigger
            {
                Attributes = [Attr("aria-label", "Fruit")],
                ChildContent = new Slot(() => new SelectValue { Placeholder = "Pick a fruit" }),
            },
            new SelectContent
            {
                Attributes = [Class("list")],
                ChildContent = new Slot(() => new Content[]
                {
                    new SelectGroup
                    {
                        ChildContent = new Slot(() => new Content[]
                        {
                            new SelectLabel { ChildContent = new Slot(() => Text("Fruit")) },
                            new SelectItem { Value = "apple", ChildContent = new Slot(() => Text("🍎 Apple")), TextValue = "Apple" },
                            new SelectItem { Value = "banana", TextValue = "Banana", Disabled = true },
                            new SelectItem { Value = "blueberry", TextValue = "Blueberry" },
                        }),
                    },
                    new SelectSeparator(),
                    new SelectItem { Value = "cherry" },
                }),
            },
        }),
    };

    private static (TestElement Trigger, TestElement List, IReadOnlyList<TestElement> Options) Parts(TestRenderer r) =>
        (r.Find("[role=combobox]"), r.Find("[role=listbox]"), r.FindAll("[role=option]"));

    private static string[] Highlighted(TestRenderer r) =>
        r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();

    [Fact]
    public void Select_renders_the_aria_of_a_select_only_combobox()
    {
        using var r = TestRenderer.Render(NewSelect());
        var (trigger, list, options) = Parts(r);

        Assert.Equal("display:contents", r.Find(".fruit").GetAttribute("style"));
        Assert.Equal("button", trigger.GetAttribute("type"));
        Assert.Equal("listbox", trigger.GetAttribute("aria-haspopup"));
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("none", trigger.GetAttribute("aria-autocomplete"));
        Assert.Equal(list.GetAttribute("id"), trigger.GetAttribute("aria-controls"));
        Assert.Equal(list.GetAttribute("id"), trigger.GetAttribute("popovertarget"));
        Assert.Equal(trigger.GetAttribute("id"), list.GetAttribute("aria-labelledby"));
        Assert.Equal("closed", trigger.GetAttribute("data-state"));
        Assert.Equal("closed", list.GetAttribute("data-state"));
        Assert.Equal("auto", list.GetAttribute("popover"));
        Assert.Equal("start", list.GetAttribute("data-align"));
        Assert.Equal(
            "position:fixed;inset:auto;margin:0;top:0;left:0;min-width:var(--nwui-anchor-width);max-height:var(--nwui-available-height)",
            list.GetAttribute("style"));
        Assert.False(trigger.HasAttribute("aria-required"));

        Assert.Equal(4, options.Count);
        Assert.All(options, o => Assert.Equal("false", o.GetAttribute("aria-selected")));
        Assert.All(options, o => Assert.Equal("unchecked", o.GetAttribute("data-state")));
        Assert.Equal("🍎 Apple", options[0].Text);
        Assert.Equal("cherry", options[3].Text);
        Assert.Equal("true", options[1].GetAttribute("aria-disabled"));
        Assert.True(options[1].HasAttribute("data-disabled"));
        Assert.False(options[0].HasAttribute("aria-disabled"));

        // The first enabled option is the one focus goes to.
        Assert.Equal(["0", "-1", "-1", "-1"], options.Select(o => o.GetAttribute("tabindex")));

        var group = r.Find("[role=group]");
        Assert.Equal(r.Find("[role=group] div").GetAttribute("id"), group.GetAttribute("aria-labelledby"));
        Assert.Equal("true", r.Find("[aria-hidden=true]").GetAttribute("aria-hidden"));
    }

    [Fact]
    public void Without_a_value_the_trigger_shows_the_placeholder()
    {
        var value = new Signal<string?>(null);
        using var r = TestRenderer.Render(NewSelect(value));
        var (trigger, _, _) = Parts(r);

        Assert.Equal("Pick a fruit", trigger.Text);
        Assert.True(trigger.HasAttribute("data-placeholder"));

        value.Value = "apple";

        // The TextValue, not the option's content.
        Assert.Equal("Apple", trigger.Text);
        Assert.False(trigger.HasAttribute("data-placeholder"));

        value.Value = "cherry";
        Assert.Equal("cherry", trigger.Text);

        value.Value = "";
        Assert.Equal("Pick a fruit", trigger.Text);
        Assert.True(trigger.HasAttribute("data-placeholder"));
    }

    [Fact]
    public void Uncontrolled_select_opens_on_the_selected_option_and_picks_with_the_keyboard()
    {
        var values = new List<string>();
        var opens = new List<bool>();
        using var r = TestRenderer.Render(NewSelect(defaultValue: "blueberry", onValueChange: values.Add, onOpenChange: opens.Add));
        var (trigger, list, options) = Parts(r);
        Assert.Equal("Blueberry", trigger.Text);
        Assert.Equal("true", options[2].GetAttribute("aria-selected"));
        Assert.Equal("checked", options[2].GetAttribute("data-state"));

        r.Click(trigger);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("open", list.GetAttribute("data-state"));
        Assert.Equal(options[2], r.Focused);
        Assert.True(options[2].HasAttribute("data-highlighted"));

        // Up skips the disabled banana.
        r.KeyDown(options[2], "ArrowUp");
        Assert.Equal(options[0], r.Focused);
        Assert.True(options[0].HasAttribute("data-highlighted"));
        Assert.False(options[2].HasAttribute("data-highlighted"));
        Assert.Equal(["0", "-1", "-1", "-1"], options.Select(o => o.GetAttribute("tabindex")));

        r.KeyDown(options[0], "Enter");

        Assert.Equal("Apple", trigger.Text);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(trigger, r.Focused);
        Assert.Equal(["apple"], values);
        Assert.Equal([true, false], opens);
        Assert.False(options[0].HasAttribute("data-highlighted"));
    }

    [Fact]
    public void Arrow_keys_on_the_closed_trigger_open_the_list()
    {
        using var r = TestRenderer.Render(NewSelect());
        var (trigger, _, options) = Parts(r);

        r.KeyDown(trigger, "ArrowDown");

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(options[0], r.Focused);

        r.KeyDown(options[0], "Escape");
        r.KeyDown(trigger, "ArrowUp");

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void The_list_moves_with_home_end_and_the_page_keys_and_stops_at_the_ends()
    {
        using var r = TestRenderer.Render(NewSelect());
        var (trigger, _, options) = Parts(r);
        r.Click(trigger);

        r.KeyDown(options[0], "End");
        Assert.Equal(options[3], r.Focused);

        r.KeyDown(options[3], "ArrowDown");
        Assert.Equal(options[3], r.Focused);

        r.KeyDown(options[3], "Home");
        Assert.Equal(options[0], r.Focused);

        r.KeyDown(options[0], "ArrowUp");
        Assert.Equal(options[0], r.Focused);

        r.KeyDown(options[0], "PageDown");
        Assert.Equal(options[3], r.Focused);

        r.KeyDown(options[3], "PageUp");
        Assert.Equal(options[0], r.Focused);
        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Escape_closes_without_changing_and_tab_picks_the_focused_option()
    {
        var values = new List<string>();
        using var r = TestRenderer.Render(NewSelect(defaultValue: "apple", onValueChange: values.Add));
        var (trigger, _, options) = Parts(r);

        r.Click(trigger);
        r.KeyDown(options[0], "ArrowDown");
        r.KeyDown(options[2], "Escape");

        Assert.Equal("Apple", trigger.Text);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(trigger, r.Focused);

        // Opening again starts on the selected option, not the one left highlighted.
        r.Click(trigger);
        Assert.Equal(options[0], r.Focused);
        r.KeyDown(options[0], "End");
        r.KeyDown(options[3], "Tab", EventModifiers.Shift);

        Assert.Equal("cherry", trigger.Text);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(trigger, r.Focused);
        Assert.Equal(["cherry"], values);
    }

    [Fact]
    public void Space_picks_unless_it_is_part_of_typeahead_and_typeahead_moves_in_the_list()
    {
        using var r = TestRenderer.Render(NewSelect());
        var (trigger, _, options) = Parts(r);
        r.Click(trigger);

        // "b" skips the disabled banana.
        r.KeyDown(options[0], "b");
        Assert.Equal(options[2], r.Focused);

        r.KeyDown(options[2], "c");
        Assert.Equal(options[2], r.Focused);

        // "bc " is still typeahead, so it does not pick.
        r.KeyDown(options[2], " ");
        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));

        r.KeyDown(options[2], "Escape");
        r.Click(trigger);
        r.KeyDown(options[0], " ");

        Assert.Equal("Apple", trigger.Text);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Typeahead_on_the_closed_trigger_changes_the_value_without_opening()
    {
        var values = new List<string>();
        using var r = TestRenderer.Render(NewSelect(onValueChange: values.Add));
        var (trigger, _, _) = Parts(r);

        r.KeyDown(trigger, "b");
        Assert.Equal("Blueberry", trigger.Text);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));

        r.KeyDown(trigger, "C", EventModifiers.Shift);
        Assert.Equal("Blueberry", trigger.Text);

        r.AdvanceTime(0);
        r.KeyDown(trigger, "x");
        Assert.Equal("Blueberry", trigger.Text);

        // A shortcut is not text.
        r.KeyDown(trigger, "a", EventModifiers.Ctrl);
        Assert.Equal("Blueberry", trigger.Text);
        Assert.Equal(["blueberry"], values);
    }

    [Fact]
    public void A_space_typed_on_the_trigger_does_not_open_the_list_with_its_click()
    {
        using var r = TestRenderer.Render(NewSelect());
        var (trigger, _, _) = Parts(r);

        r.KeyDown(trigger, "b");
        r.KeyDown(trigger, " ");
        r.Click(trigger);   // what the browser does on the Space keyup

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));

        // The next click is the user's again.
        r.Click(trigger);
        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Controlled_select_follows_the_callers_signal_without_reporting_it()
    {
        var value = new Signal<string?>("apple");
        var values = new List<string>();
        using var r = TestRenderer.Render(NewSelect(value, onValueChange: values.Add));
        var (trigger, _, options) = Parts(r);

        value.Value = "cherry";

        Assert.Equal("cherry", trigger.Text);
        Assert.Equal("true", options[3].GetAttribute("aria-selected"));
        Assert.Equal("false", options[0].GetAttribute("aria-selected"));
        Assert.Empty(values);

        r.Click(trigger);
        Assert.Equal(options[3], r.Focused);
        r.Click(options[0]);

        Assert.Equal("apple", value.Value);
        Assert.Equal(["apple"], values);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Disabled_options_cannot_be_picked_and_the_pointer_highlights_enabled_ones()
    {
        using var r = TestRenderer.Render(NewSelect(defaultValue: "apple"));
        var (trigger, _, options) = Parts(r);
        r.Click(trigger);

        r.Click(options[1]);
        Assert.Equal("Apple", trigger.Text);
        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));

        r.Dispatch(options[1], new DomEvent("pointermove"));
        Assert.Equal(options[0], r.Focused);

        r.Dispatch(options[2], new DomEvent("pointermove"));
        Assert.Equal(options[2], r.Focused);
        Assert.True(options[2].HasAttribute("data-highlighted"));
        Assert.False(options[0].HasAttribute("data-highlighted"));
    }

    [Fact]
    public void Disabled_select_does_not_open_or_change()
    {
        var disabled = new Signal<bool>(true);
        using var r = TestRenderer.Render(NewSelect(disabled: disabled));
        var (trigger, _, _) = Parts(r);

        Assert.True(trigger.HasAttribute("disabled"));
        Assert.True(trigger.HasAttribute("data-disabled"));
        Assert.True(r.Find(".fruit").HasAttribute("data-disabled"));

        r.Click(trigger);
        r.KeyDown(trigger, "ArrowDown");
        r.KeyDown(trigger, "b");

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("Pick a fruit", trigger.Text);

        disabled.Value = false;
        Assert.False(trigger.HasAttribute("disabled"));
        r.Click(trigger);
        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void A_light_dismiss_writes_the_state_back()
    {
        var opens = new List<bool>();
        using var r = TestRenderer.Render(NewSelect(onOpenChange: opens.Add));
        var (trigger, list, options) = Parts(r);
        r.Click(trigger);
        r.Focus(options[0]);

        // What the browser fires on Escape or a click outside.
        r.Dispatch(list, new DomEvent("beforetoggle") { NewState = "closed" });

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(trigger, r.Focused);
        Assert.Equal([true, false], opens);
    }

    [Fact]
    public void With_a_name_a_form_input_carries_the_value_and_the_required_state()
    {
        using var r = TestRenderer.Render(NewSelect(defaultValue: "apple", name: "fruit", required: true));
        var (trigger, _, options) = Parts(r);
        var input = r.Find("input[name=fruit]");

        Assert.Equal("apple", input.Value);
        Assert.True(input.HasAttribute("required"));
        Assert.Equal("true", input.GetAttribute("aria-hidden"));
        Assert.Equal("-1", input.GetAttribute("tabindex"));
        Assert.Null(input.GetAttribute("type"));
        Assert.Equal("true", trigger.GetAttribute("aria-required"));

        r.Click(trigger);
        r.Click(options[3]);
        Assert.Equal("cherry", input.Value);

        // The browser focuses an invalid input on submit; the focus goes on to the trigger a tick later, after
        // Firefox has started listening for the blur that hides its bubble.
        r.Focus(input);
        Assert.NotEqual(trigger, r.Focused);
        r.AdvanceTime(1);
        Assert.Equal(trigger, r.Focused);
    }

    [Fact]
    public void Without_a_name_there_is_no_form_input_and_a_disabled_select_disables_it()
    {
        using (var r = TestRenderer.Render(NewSelect()))
        {
            Assert.Empty(r.FindAll("input"));
        }

        var disabled = new Signal<bool>(false);
        using var r2 = TestRenderer.Render(NewSelect(name: "fruit", disabled: disabled));
        var input = r2.Find("input[name=fruit]");
        Assert.Equal("", input.Value);
        Assert.False(input.HasAttribute("required"));

        disabled.Value = true;
        Assert.True(input.HasAttribute("disabled"));
    }

    // What the browser does on a form reset: the inputs take their value attribute, then (a tick later, after the
    // reset event) the check's checkValidity() fires invalid on a form input that holds the reset marker.
    internal static void ResetForm(TestRenderer r, params TestElement[] reset)
    {
        foreach (var input in reset)
        {
            input.Node.Properties["value"] = input.GetAttribute("value") ?? "";
        }

        r.DispatchDocument(new DomEvent("reset"));
        r.AdvanceTime(1);
    }

    [Fact]
    public void A_form_reset_puts_the_initial_value_back_and_reports_it()
    {
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewSelect(defaultValue: "apple", onValueChange: changes.Add, name: "fruit"));
        var (trigger, _, options) = Parts(r);
        var input = r.Find("input[name=fruit]");

        // The value attribute is a marker that only the pattern rejects, so the browser can tell a reset of this form.
        Assert.Equal("\uFDD0", input.GetAttribute("value"));
        Assert.Equal("[^\\uFDD0]*", input.GetAttribute("pattern"));

        r.Click(trigger);
        r.Click(options[3]);
        Assert.Equal("cherry", input.Value);

        // The check after the reset writes the value again, so the marker is never left in the input.
        ResetForm(r, input);
        Assert.Equal("cherry", input.Value);
        Assert.Equal("cherry", trigger.Text);

        r.Dispatch(input, new DomEvent("invalid"));
        Assert.Equal("Apple", trigger.Text);
        Assert.Equal("apple", input.Value);
        Assert.Equal(["cherry", "apple"], changes);

        // Reset again: the value is already the initial one, nothing is reported.
        ResetForm(r, input);
        r.Dispatch(input, new DomEvent("invalid"));
        Assert.Equal("apple", input.Value);
        Assert.Equal(["cherry", "apple"], changes);
    }

    [Fact]
    public void A_form_reset_of_a_controlled_select_without_a_start_value_shows_the_placeholder()
    {
        var value = new Signal<string?>(null);
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewSelect(value: value, onValueChange: changes.Add, name: "fruit", required: true));
        var (trigger, _, _) = Parts(r);
        var input = r.Find("input[name=fruit]");

        value.Value = "blueberry";
        ResetForm(r, input);
        r.Dispatch(input, new DomEvent("invalid"));

        Assert.Null(value.Value);
        Assert.Equal("Pick a fruit", trigger.Text);
        Assert.Equal("", input.Value);
        Assert.Equal([""], changes);
        Assert.True(input.HasAttribute("required"));
    }

    [Fact]
    public void Invalid_from_a_submit_or_after_a_reset_of_another_form_changes_nothing()
    {
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewSelect(onValueChange: changes.Add, name: "fruit", required: true));
        var (trigger, _, options) = Parts(r);
        var input = r.Find("input[name=fruit]");

        // A required, empty value fails a real submit: that invalid is not a reset.
        r.Dispatch(input, new DomEvent("invalid"));
        Assert.Equal("", input.Value);
        Assert.Empty(changes);

        r.Click(trigger);
        r.Click(options[2]);
        // Another form was reset: this input keeps its value, so the check fires no invalid; a later one is a submit's.
        ResetForm(r);
        r.AdvanceTime(1);
        r.Dispatch(input, new DomEvent("invalid"));
        Assert.Equal("blueberry", input.Value);
        Assert.Equal("Blueberry", trigger.Text);
        Assert.Equal(["blueberry"], changes);
    }

    [Fact]
    public void Default_open_select_opens_on_the_first_enabled_option()
    {
        var select = NewSelect();
        select.DefaultOpen = true;
        using var r = TestRenderer.Render(select);
        var (trigger, _, options) = Parts(r);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(options[0], r.Focused);
        Assert.Equal(["🍎 Apple"], Highlighted(r));
    }
}
