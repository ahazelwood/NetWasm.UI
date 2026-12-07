using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The Menu compound component (dropdown menu) in NwUi.Primitives.</summary>
public class MenuTests
{
    private sealed class Options
    {
        public Signal<bool>? Open { get; init; }
        public List<bool> OpenChanges { get; } = new();
        public List<string> Selected { get; } = new();
        public bool KeepOpen { get; init; }
        public Signal<bool>? Wrap { get; init; }
        public List<bool> WrapChanges { get; } = new();
        public Signal<string>? Size { get; init; }
        public List<string> SizeChanges { get; } = new();
    }

    private static Menu NewMenu(Options o) => new()
    {
        Open = o.Open,
        OnOpenChange = o.OpenChanges.Add,
        Attributes = [Class("menu")],
        ChildContent = new Slot(() => new Content[]
        {
            new MenuTrigger { Attributes = [Class("trigger")], ChildContent = new Slot(() => Text("Actions")) },
            new MenuContent
            {
                Attributes = [Class("content")],
                ChildContent = new Slot(() => new Content[]
                {
                    new MenuLabel { Attributes = [Class("label")], ChildContent = new Slot(() => Text("File")) },
                    Item("new", "New", o),
                    Item("open", "Open", o, disabled: true),
                    Item("save", "Save", o),
                    Item("share", "Share", o),
                    new MenuSeparator(),
                    new MenuCheckboxItem
                    {
                        Checked = o.Wrap,
                        OnCheckedChange = o.WrapChanges.Add,
                        TextValue = "Wrap",
                        Attributes = [Class("wrap")],
                        ChildContent = new Slot(() => new Content[]
                        {
                            new MenuItemIndicator { Attributes = [Class("check")], ChildContent = new Slot(() => Text("✓")) },
                            Text("Wrap lines"),
                        }),
                    },
                    new MenuRadioGroup
                    {
                        Value = o.Size,
                        DefaultValue = "small",
                        OnValueChange = o.SizeChanges.Add,
                        Attributes = [Attr("aria-label", "Size")],
                        ChildContent = new Slot(() => new Content[]
                        {
                            new MenuRadioItem { Value = "small", TextValue = "Small", Attributes = [Class("small")], ChildContent = new Slot(() => Text("Small")) },
                            new MenuRadioItem { Value = "large", TextValue = "Large", Attributes = [Class("large")], ChildContent = new Slot(() => Text("Large")) },
                        }),
                    },
                }),
            },
        }),
    };

    private static MenuItem Item(string name, string text, Options o, bool disabled = false) => new()
    {
        TextValue = text,
        Disabled = disabled,
        OnSelect = e =>
        {
            o.Selected.Add(name);
            e.KeepOpen = o.KeepOpen;
        },
        Attributes = [Class(name)],
        ChildContent = new Slot(() => Text(text)),
    };

    private static (TestElement Trigger, TestElement Content) Parts(TestRenderer r) =>
        (r.Find(".trigger"), r.Find("[role=menu]"));

    private static string? FocusedClass(TestRenderer r) => r.Focused?.GetAttribute("class");

    [Fact]
    public void Menu_renders_the_menu_button_pattern()
    {
        using var r = TestRenderer.Render(NewMenu(new Options()));
        var (trigger, content) = Parts(r);

        Assert.Equal("display:contents", r.Find(".menu").GetAttribute("style"));
        Assert.Equal("button", trigger.GetAttribute("type"));
        Assert.Equal("menu", trigger.GetAttribute("aria-haspopup"));
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("aria-controls"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("popovertarget"));
        Assert.Equal(trigger.GetAttribute("id"), content.GetAttribute("aria-labelledby"));
        Assert.Equal("auto", content.GetAttribute("popover"));
        Assert.Equal("content", content.GetAttribute("class"));
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal("start", content.GetAttribute("data-align"));

        Assert.Equal(4, r.FindAll("[role=menuitem]").Count);
        Assert.Equal(7, r.FindAll("[role=menu] [tabindex]").Count);
        Assert.All(r.FindAll("[role=menu] [tabindex]"), item => Assert.Equal("-1", item.GetAttribute("tabindex")));
        Assert.Equal("true", r.Find(".open").GetAttribute("aria-disabled"));
        Assert.Equal("", r.Find(".open").GetAttribute("data-disabled"));
        Assert.Null(r.Find(".new").GetAttribute("aria-disabled"));
        Assert.Null(r.Find(".label").GetAttribute("role"));
        Assert.Equal("separator", r.Find("[role=separator]").GetAttribute("role"));

        var wrap = r.Find(".wrap");
        Assert.Equal("menuitemcheckbox", wrap.GetAttribute("role"));
        Assert.Equal("false", wrap.GetAttribute("aria-checked"));
        Assert.Equal("unchecked", wrap.GetAttribute("data-state"));
        Assert.Equal("", r.Find(".check").GetAttribute("hidden"));
        Assert.Equal("true", r.Find(".check").GetAttribute("aria-hidden"));

        Assert.Equal("group", r.Find("[aria-label=Size]").GetAttribute("role"));
        Assert.Equal("menuitemradio", r.Find(".small").GetAttribute("role"));
        Assert.Equal("true", r.Find(".small").GetAttribute("aria-checked"));
        Assert.Equal("false", r.Find(".large").GetAttribute("aria-checked"));
    }

    [Fact]
    public void Enter_or_Space_on_the_trigger_opens_the_menu_on_its_first_item()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);

        // Enter and Space on a button fire a click with no pointerdown before it.
        r.Click(trigger);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Equal("new", FocusedClass(r));
        Assert.Equal("0", r.Find(".new").GetAttribute("tabindex"));
        Assert.Equal("", r.Find(".new").GetAttribute("data-highlighted"));
        Assert.Equal([true], o.OpenChanges);

        r.Click(trigger);

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("-1", r.Find(".new").GetAttribute("tabindex"));
        Assert.Equal([true, false], o.OpenChanges);
    }

    [Fact]
    public void A_pointer_opens_the_menu_with_the_menu_itself_focused()
    {
        using var r = TestRenderer.Render(NewMenu(new Options()));
        var (trigger, content) = Parts(r);

        r.Dispatch(trigger, new DomEvent("pointerdown") { PointerType = "mouse" });
        r.Click(trigger);

        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Equal("content", FocusedClass(r));
        Assert.Empty(r.FindAll("[data-highlighted]"));

        // The first arrow key goes to the first item.
        r.KeyDown(content, "ArrowDown");
        Assert.Equal("new", FocusedClass(r));
    }

    [Fact]
    public void ArrowDown_and_ArrowUp_on_the_trigger_open_on_the_first_and_last_item()
    {
        using var r = TestRenderer.Render(NewMenu(new Options()));
        var (trigger, content) = Parts(r);

        r.KeyDown(trigger, "ArrowUp");

        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Equal("large", FocusedClass(r));

        r.KeyDown(trigger, "ArrowDown");

        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Equal("new", FocusedClass(r));
    }

    [Fact]
    public void Arrow_keys_Home_and_End_move_between_the_items_wrapping_and_skipping_disabled_ones()
    {
        using var r = TestRenderer.Render(NewMenu(new Options()));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.KeyDown(r.Find(".new"), "ArrowDown");
        Assert.Equal("save", FocusedClass(r));
        Assert.Equal("0", r.Find(".save").GetAttribute("tabindex"));
        Assert.Equal("-1", r.Find(".new").GetAttribute("tabindex"));
        Assert.Null(r.Find(".new").GetAttribute("data-highlighted"));

        r.KeyDown(r.Find(".save"), "ArrowUp");
        Assert.Equal("new", FocusedClass(r));

        r.KeyDown(r.Find(".new"), "ArrowUp");
        Assert.Equal("large", FocusedClass(r));

        r.KeyDown(r.Find(".large"), "ArrowDown");
        Assert.Equal("new", FocusedClass(r));

        r.KeyDown(r.Find(".new"), "End");
        Assert.Equal("large", FocusedClass(r));

        r.KeyDown(r.Find(".large"), "Home");
        Assert.Equal("new", FocusedClass(r));
        Assert.Equal("open", content.GetAttribute("data-state"));
    }

    [Fact]
    public void Typing_moves_to_the_next_item_whose_text_value_matches()
    {
        using var r = TestRenderer.Render(NewMenu(new Options()));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        // "Open" is disabled, so nothing matches and the focus stays.
        r.KeyDown(content, "o");
        Assert.Equal("new", FocusedClass(r));
        r.KeyDown(content, "Escape");
        r.Click(trigger);

        r.KeyDown(content, "s");
        Assert.Equal("save", FocusedClass(r));

        // The same letter again cycles; "Small" comes after "Share".
        r.KeyDown(content, "s");
        Assert.Equal("share", FocusedClass(r));

        r.KeyDown(content, "s");
        Assert.Equal("small", FocusedClass(r));

        // Shortcuts are not typeahead.
        r.KeyDown(content, "w", EventModifiers.Ctrl);
        Assert.Equal("small", FocusedClass(r));
    }

    [Fact]
    public void Space_after_typed_text_is_typeahead_and_not_a_selection()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.KeyDown(content, "w");
        r.KeyDown(content, " ");

        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Empty(o.WrapChanges);
    }

    [Fact]
    public void Enter_selects_the_item_and_closes_the_menu()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);
        r.KeyDown(r.Find(".new"), "ArrowDown");

        r.KeyDown(r.Find(".save"), "Enter");

        Assert.Equal(["save"], o.Selected);
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal([true, false], o.OpenChanges);
    }

    [Fact]
    public void Space_and_a_click_select_too()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.KeyDown(r.Find(".new"), " ");
        Assert.Equal("closed", content.GetAttribute("data-state"));

        r.Click(trigger);
        r.Click(r.Find(".share"));

        Assert.Equal(["new", "share"], o.Selected);
        Assert.Equal("closed", content.GetAttribute("data-state"));
    }

    [Fact]
    public void OnSelect_can_keep_the_menu_open()
    {
        var o = new Options { KeepOpen = true };
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.KeyDown(r.Find(".new"), "Enter");

        Assert.Equal(["new"], o.Selected);
        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Equal([true], o.OpenChanges);
    }

    [Fact]
    public void A_disabled_item_cannot_be_selected()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.Click(r.Find(".open"));

        Assert.Empty(o.Selected);
        Assert.Equal("open", content.GetAttribute("data-state"));
    }

    [Fact]
    public void A_checkbox_item_toggles_and_closes_the_menu()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        var wrap = r.Find(".wrap");
        r.Click(trigger);

        r.Click(wrap);

        Assert.Equal("true", wrap.GetAttribute("aria-checked"));
        Assert.Equal("checked", wrap.GetAttribute("data-state"));
        Assert.Null(r.Find(".check").GetAttribute("hidden"));
        Assert.Equal("checked", r.Find(".check").GetAttribute("data-state"));
        Assert.Equal([true], o.WrapChanges);
        Assert.Equal("closed", content.GetAttribute("data-state"));

        r.Click(trigger);
        r.KeyDown(trigger, "ArrowUp");
        r.KeyDown(r.Find(".large"), "ArrowUp");
        r.KeyDown(r.Find(".small"), "ArrowUp");
        r.KeyDown(wrap, "Enter");

        Assert.Equal("false", wrap.GetAttribute("aria-checked"));
        Assert.Equal([true, false], o.WrapChanges);
    }

    [Fact]
    public void A_controlled_checkbox_item_follows_the_callers_signal_without_reporting_it()
    {
        var wrapSignal = new Signal<bool>(true);
        var o = new Options { Wrap = wrapSignal };
        using var r = TestRenderer.Render(NewMenu(o));
        var wrap = r.Find(".wrap");
        Assert.Equal("true", wrap.GetAttribute("aria-checked"));

        wrapSignal.Value = false;

        Assert.Equal("false", wrap.GetAttribute("aria-checked"));
        Assert.Empty(o.WrapChanges);

        r.Click(r.Find(".trigger"));
        r.Click(wrap);

        Assert.True(wrapSignal.Value);
        Assert.Equal([true], o.WrapChanges);
    }

    [Fact]
    public void A_radio_item_checks_its_value_in_the_group()
    {
        var size = new Signal<string>("small");
        var o = new Options { Size = size };
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.Click(r.Find(".large"));

        Assert.Equal("large", size.Value);
        Assert.Equal("true", r.Find(".large").GetAttribute("aria-checked"));
        Assert.Equal("checked", r.Find(".large").GetAttribute("data-state"));
        Assert.Equal("false", r.Find(".small").GetAttribute("aria-checked"));
        Assert.Equal(["large"], o.SizeChanges);
        Assert.Equal("closed", content.GetAttribute("data-state"));

        // Checking the checked item again is no change.
        r.Click(trigger);
        r.Click(r.Find(".large"));
        Assert.Equal(["large"], o.SizeChanges);

        size.Value = "small";
        Assert.Equal("true", r.Find(".small").GetAttribute("aria-checked"));
        Assert.Equal(["large"], o.SizeChanges);
    }

    [Theory]
    [InlineData("Escape")]
    [InlineData("Tab")]
    public void Escape_and_Tab_close_the_menu_and_return_focus_to_the_trigger(string key)
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);
        r.Focus(r.Find(".new"));

        r.KeyDown(r.Find(".new"), key);

        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal([true, false], o.OpenChanges);

        // What the browser fires after hidePopover().
        r.Dispatch(content, new DomEvent("beforetoggle") { NewState = "closed" });
        Assert.Equal("trigger", FocusedClass(r));
        Assert.Empty(r.FindAll("[data-highlighted]"));
    }

    [Fact]
    public void A_light_dismiss_writes_the_state_back()
    {
        var o = new Options();
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.Dispatch(content, new DomEvent("beforetoggle") { NewState = "closed" });

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal([true, false], o.OpenChanges);
    }

    [Fact]
    public void The_pointer_highlights_the_enabled_item_under_it()
    {
        using var r = TestRenderer.Render(NewMenu(new Options()));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.Dispatch(r.Find(".save"), new DomEvent("pointermove") { PointerType = "mouse" });
        Assert.Equal("save", FocusedClass(r));
        Assert.Equal("", r.Find(".save").GetAttribute("data-highlighted"));

        r.Dispatch(r.Find(".open"), new DomEvent("pointermove") { PointerType = "mouse" });
        Assert.Equal("content", FocusedClass(r));
        Assert.Empty(r.FindAll("[data-highlighted]"));

        r.Dispatch(r.Find(".share"), new DomEvent("pointermove") { PointerType = "mouse" });
        r.Dispatch(r.Find(".share"), new DomEvent("pointerleave") { PointerType = "mouse" });
        Assert.Equal("content", FocusedClass(r));
        Assert.Equal("open", content.GetAttribute("data-state"));
    }

    [Fact]
    public void A_controlled_menu_opens_fresh_after_the_caller_closes_it()
    {
        var open = new Signal<bool>(false);
        var o = new Options { Open = open };
        using var r = TestRenderer.Render(NewMenu(o));
        var (trigger, content) = Parts(r);
        r.Click(trigger);
        r.KeyDown(r.Find(".new"), "End");

        open.Value = false;

        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Empty(r.FindAll("[data-highlighted]"));
        Assert.Equal([true], o.OpenChanges);

        open.Value = true;

        Assert.Equal("content", FocusedClass(r));
    }
}
