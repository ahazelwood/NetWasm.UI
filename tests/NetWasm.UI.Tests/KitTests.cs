using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Primitives;
using Primitives.Theme;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The headless components in src/NetWasm.UI.Primitives (NwUi.Primitives) and the design-system wrapper in samples/Primitives.Theme.
/// Both target netstandard2.1, so this net10.0 project uses them unchanged. docs/component-library-tutorial.md
/// quotes these tests.
/// </summary>
public class KitTests
{
    private static Disclosure NewDisclosure() => new()
    {
        Trigger = new Slot(() => Text("More")),
        ChildContent = new Slot(() => P("Details")),
    };

    [Fact]
    public void Disclosure_toggles_its_panel_and_reports_the_change()
    {
        var changes = new List<bool>();
        var disclosure = NewDisclosure();
        disclosure.OnOpenChange = changes.Add;
        disclosure.Attributes = [Class("faq"), Attr("data-testid", "faq")];
        using var r = TestRenderer.Render(disclosure);

        var root = r.Find("[data-testid=faq]");
        var trigger = r.Find("button");
        var panel = r.Find("[role=region]");
        Assert.Equal("faq", root.GetAttribute("class"));
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(panel.GetAttribute("id"), trigger.GetAttribute("aria-controls"));
        Assert.True(panel.HasAttribute("hidden"));

        r.Click(trigger);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("open", root.GetAttribute("data-state"));
        Assert.False(panel.HasAttribute("hidden"));
        Assert.Equal([true], changes);
    }

    [Fact]
    public void Controlled_disclosure_follows_the_callers_signal()
    {
        var open = new Signal<bool>(true);
        var disclosure = NewDisclosure();
        disclosure.Open = open;
        disclosure.Disabled = new Prop<bool>(() => !open.Value);
        using var r = TestRenderer.Render(disclosure);
        var trigger = r.Find("button");
        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));

        r.Click(trigger);

        Assert.False(open.Value);
        Assert.True(trigger.HasAttribute("disabled"));

        open.Value = true;

        Assert.Equal("open", r.Find("[role=region]").GetAttribute("data-state"));
        Assert.False(trigger.HasAttribute("disabled"));
    }

    private static Tabs NewTabs(Action<string>? onChange = null, Prop<bool> bDisabled = default, Prop<bool> cDisabled = default) => new()
    {
        OnValueChange = onChange,
        ChildContent = new Slot(() => new Content[]
        {
            new TabList { ChildContent = new Slot(() => new Content[]
            {
                new Tab { Value = "a", ChildContent = new Slot(() => Text("A")) },
                new Tab { Value = "b", Disabled = bDisabled, ChildContent = new Slot(() => Text("B")) },
                new Tab { Value = "c", Disabled = cDisabled, ChildContent = new Slot(() => Text("C")) },
            }) },
            new TabPanel { Value = "a", ChildContent = new Slot(() => Text("Panel A")) },
            new TabPanel { Value = "b", ChildContent = new Slot(() => Text("Panel B")) },
            new TabPanel { Value = "c", ChildContent = new Slot(() => Text("Panel C")) },
        }),
    };

    [Fact]
    public void Compound_tabs_select_the_first_tab_and_link_tabs_to_panels()
    {
        using var r = TestRenderer.Render(NewTabs());
        var tabs = r.FindAll("[role=tab]");
        var panels = r.FindAll("[role=tabpanel]");

        Assert.Equal(["true", "false", "false"], tabs.Select(t => t.GetAttribute("aria-selected")));
        Assert.Equal(["0", "-1", "-1"], tabs.Select(t => t.GetAttribute("tabindex")));
        Assert.Equal(panels[1].GetAttribute("id"), tabs[1].GetAttribute("aria-controls"));
        Assert.Equal(tabs[1].GetAttribute("id"), panels[1].GetAttribute("aria-labelledby"));
        Assert.Equal([false, true, true], panels.Select(p => p.HasAttribute("hidden")));
    }

    [Fact]
    public void Compound_tabs_move_selection_and_focus_with_the_arrow_keys()
    {
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewTabs(changes.Add));
        var tabs = r.FindAll("[role=tab]");

        r.KeyDown(tabs[0], "ArrowLeft");   // wraps round to the last tab

        Assert.Equal(tabs[2], r.Focused);
        Assert.Equal("active", tabs[2].GetAttribute("data-state"));
        Assert.Equal("Panel C", r.FindAll("[role=tabpanel]").Single(p => !p.HasAttribute("hidden")).Text);

        r.KeyDown(tabs[2], "Home");
        r.Click(tabs[1]);

        Assert.Equal(["c", "a", "b"], changes);
    }

    [Fact]
    public void Disabled_tabs_are_skipped_by_the_keys_and_ignore_clicks()
    {
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewTabs(changes.Add, bDisabled: true));
        var tabs = r.FindAll("[role=tab]");
        Assert.True(tabs[1].HasAttribute("disabled"));
        Assert.True(tabs[1].HasAttribute("data-disabled"));
        Assert.False(tabs[0].HasAttribute("data-disabled"));

        r.KeyDown(tabs[0], "ArrowRight");   // over b to c

        Assert.Equal(tabs[2], r.Focused);
        r.KeyDown(tabs[2], "ArrowLeft");
        Assert.Equal(tabs[0], r.Focused);
        r.Click(tabs[1]);

        Assert.Equal("true", tabs[0].GetAttribute("aria-selected"));
        Assert.Equal(["c", "a"], changes);
    }

    [Fact]
    public void A_disabled_selected_tab_leaves_the_first_enabled_tab_in_the_tab_order()
    {
        var disabled = new Signal<bool>(false);
        using var r = TestRenderer.Render(NewTabs(cDisabled: new Prop<bool>(() => disabled.Value)));
        var tabs = r.FindAll("[role=tab]");
        r.Click(tabs[2]);
        Assert.Equal(["-1", "-1", "0"], tabs.Select(t => t.GetAttribute("tabindex")));

        disabled.Value = true;

        Assert.Equal("true", tabs[2].GetAttribute("aria-selected"));
        Assert.Equal(["0", "-1", "-1"], tabs.Select(t => t.GetAttribute("tabindex")));
    }

    [Fact]
    public void Without_a_default_the_first_enabled_tab_starts_selected()
    {
        var tabs = new Tabs
        {
            ChildContent = new Slot(() => new Content[]
            {
                new TabList { ChildContent = new Slot(() => new Content[]
                {
                    new Tab { Value = "a", Disabled = true, ChildContent = new Slot(() => Text("A")) },
                    new Tab { Value = "b", ChildContent = new Slot(() => Text("B")) },
                }) },
            }),
        };
        using var r = TestRenderer.Render(tabs);

        Assert.Equal(["false", "true"], r.FindAll("[role=tab]").Select(t => t.GetAttribute("aria-selected")));
        Assert.Equal(["-1", "0"], r.FindAll("[role=tab]").Select(t => t.GetAttribute("tabindex")));
    }

    [Fact]
    public void Rtl_tabs_render_dir_and_swap_the_left_and_right_keys()
    {
        var dir = new Signal<string?>("rtl");
        var tabs = NewTabs();
        tabs.Dir = dir;
        tabs.Attributes = [Attr("data-testid", "root")];
        using var r = TestRenderer.Render(tabs);
        var root = r.Find("[data-testid=root]");
        var buttons = r.FindAll("[role=tab]");
        Assert.Equal("rtl", root.GetAttribute("dir"));

        r.KeyDown(buttons[0], "ArrowLeft");
        Assert.Equal(buttons[1], r.Focused);
        r.KeyDown(buttons[1], "ArrowRight");
        Assert.Equal(buttons[0], r.Focused);

        dir.Value = "ltr";

        Assert.Equal("ltr", root.GetAttribute("dir"));
        r.KeyDown(buttons[0], "ArrowRight");
        Assert.Equal(buttons[1], r.Focused);
    }

    [Fact]
    public void Tabs_without_dir_render_no_dir_attribute()
    {
        var tabs = NewTabs();
        tabs.Attributes = [Attr("data-testid", "root")];
        using var r = TestRenderer.Render(tabs);

        Assert.False(r.Find("[data-testid=root]").HasAttribute("dir"));
    }

    private static Accordion NewAccordion(Action<Accordion>? configure = null, Prop<bool> bDisabled = default)
    {
        var accordion = new Accordion
        {
            Attributes = [Attr("data-testid", "root")],
            ChildContent = new Slot(() => new Content[]
            {
                Item("a", default),
                Item("b", bDisabled),
                Item("c", default),
            }),
        };
        configure?.Invoke(accordion);
        return accordion;

        static AccordionItem Item(string value, Prop<bool> disabled) => new()
        {
            Value = value,
            Disabled = disabled,
            ChildContent = new Slot(() => new Content[]
            {
                new AccordionTrigger { ChildContent = new Slot(() => Text(value.ToUpperInvariant())) },
                new AccordionContent { ChildContent = new Slot(() => P("Content " + value)) },
            }),
        };
    }

    private static bool[] Open(TestRenderer r) =>
        r.FindAll("[role=region]").Select(p => !p.HasAttribute("hidden")).ToArray();

    [Fact]
    public void Accordion_links_triggers_in_headings_to_their_regions()
    {
        using var r = TestRenderer.Render(NewAccordion(a => a.DefaultValue = "b"));
        var triggers = r.FindAll("h3 button");
        var regions = r.FindAll("[role=region]");

        Assert.Equal(3, triggers.Count);
        Assert.Equal("vertical", r.Find("[data-testid=root]").GetAttribute("data-orientation"));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(regions[i].GetAttribute("id"), triggers[i].GetAttribute("aria-controls"));
            Assert.Equal(triggers[i].GetAttribute("id"), regions[i].GetAttribute("aria-labelledby"));
            Assert.Null(triggers[i].GetAttribute("tabindex"));
        }

        Assert.Equal(["false", "true", "false"], triggers.Select(t => t.GetAttribute("aria-expanded")));
        Assert.Equal(["closed", "open", "closed"], regions.Select(p => p.GetAttribute("data-state")));
        Assert.Equal([false, true, false], Open(r));
    }

    [Fact]
    public void Single_accordion_opens_one_item_at_a_time_and_keeps_it_open_unless_collapsible()
    {
        var changes = new List<string?>();
        using var r = TestRenderer.Render(NewAccordion(a => a.OnValueChange = changes.Add));
        var triggers = r.FindAll("h3 button");
        Assert.Equal([false, false, false], Open(r));

        r.Click(triggers[0]);
        r.Click(triggers[2]);

        Assert.Equal([false, false, true], Open(r));
        Assert.Equal("true", triggers[2].GetAttribute("aria-disabled"));
        Assert.Null(triggers[0].GetAttribute("aria-disabled"));

        r.Click(triggers[2]);   // not collapsible: stays open

        Assert.Equal([false, false, true], Open(r));
        Assert.Equal(["a", "c"], changes);
    }

    [Fact]
    public void Collapsible_accordion_closes_the_open_item()
    {
        var value = new Signal<string?>("a");
        var changes = new List<string?>();
        using var r = TestRenderer.Render(NewAccordion(a =>
        {
            a.Value = value;
            a.Collapsible = true;
            a.OnValueChange = changes.Add;
        }));
        var triggers = r.FindAll("h3 button");
        Assert.Null(triggers[0].GetAttribute("aria-disabled"));

        r.Click(triggers[0]);

        Assert.Null(value.Value);
        Assert.Equal([false, false, false], Open(r));
        Assert.Equal([null], changes);

        value.Value = "c";

        Assert.Equal([false, false, true], Open(r));
    }

    [Fact]
    public void Multiple_accordion_opens_and_closes_items_independently()
    {
        var values = new Signal<IReadOnlyList<string>>(["c"]);
        var changes = new List<string>();
        using var r = TestRenderer.Render(NewAccordion(a =>
        {
            a.Multiple = true;
            a.Values = values;
            a.OnValuesChange = v => changes.Add(string.Join(",", v));
        }));
        var triggers = r.FindAll("h3 button");
        Assert.Equal([false, false, true], Open(r));

        r.Click(triggers[0]);
        r.Click(triggers[2]);
        r.Click(triggers[1]);

        Assert.Equal([true, true, false], Open(r));
        Assert.Equal(["a", "b"], values.Value);
        Assert.Equal(["c,a", "a", "a,b"], changes);
        Assert.All(triggers, t => Assert.Null(t.GetAttribute("aria-disabled")));
    }

    [Fact]
    public void Multiple_accordion_starts_from_its_default_values()
    {
        using var r = TestRenderer.Render(NewAccordion(a =>
        {
            a.Multiple = true;
            a.DefaultValues = ["a", "c"];
        }));

        Assert.Equal([true, false, true], Open(r));
    }

    [Fact]
    public void Disabled_items_and_a_disabled_accordion_ignore_clicks()
    {
        var all = new Signal<bool>(false);
        using var r = TestRenderer.Render(NewAccordion(a => a.Disabled = all, bDisabled: true));
        var triggers = r.FindAll("h3 button");
        var items = r.Find("[data-testid=root]").Children;
        Assert.True(triggers[1].HasAttribute("disabled"));
        Assert.True(triggers[1].HasAttribute("data-disabled"));
        Assert.True(items[1].HasAttribute("data-disabled"));
        Assert.False(triggers[0].HasAttribute("disabled"));

        r.Click(triggers[1]);
        Assert.Equal([false, false, false], Open(r));

        all.Value = true;

        Assert.All(triggers, t => Assert.True(t.HasAttribute("disabled")));
        Assert.True(r.Find("[data-testid=root]").HasAttribute("data-disabled"));
        r.Click(triggers[0]);
        Assert.Equal([false, false, false], Open(r));
    }

    [Fact]
    public void Arrow_keys_move_focus_between_triggers_skipping_disabled_ones()
    {
        using var r = TestRenderer.Render(NewAccordion(bDisabled: true));
        var triggers = r.FindAll("h3 button");

        r.KeyDown(triggers[0], "ArrowDown");   // over b
        Assert.Equal(triggers[2], r.Focused);
        r.KeyDown(triggers[2], "ArrowDown");   // wraps round
        Assert.Equal(triggers[0], r.Focused);
        r.KeyDown(triggers[0], "ArrowUp");
        Assert.Equal(triggers[2], r.Focused);
        r.KeyDown(triggers[2], "Home");
        Assert.Equal(triggers[0], r.Focused);
        r.KeyDown(triggers[0], "End");
        Assert.Equal(triggers[2], r.Focused);
        r.KeyDown(triggers[2], "ArrowRight");   // the other axis does nothing
        Assert.Equal(triggers[2], r.Focused);

        Assert.Equal([false, false, false], Open(r));   // moving focus opens nothing
    }

    [Fact]
    public void Horizontal_rtl_accordion_uses_the_swapped_left_and_right_keys()
    {
        using var r = TestRenderer.Render(NewAccordion(a =>
        {
            a.Vertical = false;
            a.Dir = "rtl";
        }));
        var root = r.Find("[data-testid=root]");
        var triggers = r.FindAll("h3 button");
        Assert.Equal("horizontal", root.GetAttribute("data-orientation"));
        Assert.Equal("rtl", root.GetAttribute("dir"));
        Assert.Equal("horizontal", triggers[0].GetAttribute("data-orientation"));

        r.KeyDown(triggers[0], "ArrowLeft");
        Assert.Equal(triggers[1], r.Focused);
        r.KeyDown(triggers[1], "ArrowRight");
        Assert.Equal(triggers[0], r.Focused);
    }

    [Fact]
    public void Heading_level_sets_the_trigger_heading()
    {
        using var r = TestRenderer.Render(NewAccordion(a => a.HeadingLevel = 2));

        Assert.Equal(3, r.FindAll("h2 button").Count);
        Assert.Empty(r.FindAll("h3"));
    }

    [Fact]
    public void Heading_level_outside_one_to_six_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TestRenderer.Render(NewAccordion(a => a.HeadingLevel = 7)).Dispose());
    }

    [Fact]
    public void Content_publishes_the_measured_height_and_keeps_it_while_hidden()
    {
        using var r = TestRenderer.Render(NewAccordion(a => a.Collapsible = true));
        var trigger = r.FindAll("h3 button")[0];
        var region = r.FindAll("[role=region]")[0];
        var inner = region.Children[0];
        Assert.Null(region.GetAttribute("style"));

        r.Click(trigger);
        r.SetRect(inner, new Rect(0, 0, 200, 47.5));

        Assert.Equal("--nwui-accordion-content-height: 48px", region.GetAttribute("style"));

        r.Click(trigger);
        r.SetRect(inner, new Rect(0, 0, 0, 0));

        Assert.Equal("--nwui-accordion-content-height: 48px", region.GetAttribute("style"));
    }

    [Fact]
    public void Content_open_at_mount_does_not_animate_in_until_it_is_measured()
    {
        using var r = TestRenderer.Render(NewAccordion(a => a.DefaultValue = "a"));
        var regions = r.FindAll("[role=region]");
        var inner = regions[0].Children[0];

        Assert.Equal("transition-duration: 0s; animation-name: none", regions[0].GetAttribute("style"));
        Assert.Null(regions[2].GetAttribute("style"));

        r.SetRect(inner, new Rect(0, 0, 200, 30));

        Assert.Equal("--nwui-accordion-content-height: 30px", regions[0].GetAttribute("style"));
    }

    [Fact]
    public void Themed_wrapper_adds_its_class_to_the_headless_root_and_keeps_the_callers()
    {
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Expander
        {
            Title = "Shipping",
            Open = open,
            Attributes = [Class("wide")],
            ChildContent = new Slot(() => P("Two days")),
        });
        var root = r.Find(".ui-expander");

        Assert.Equal("ui-expander wide", root.GetAttribute("class"));
        Assert.Equal("Shipping", r.Find(".ui-expander-title").Text);

        r.Click(r.Find("button"));

        Assert.True(open.Value);
        Assert.Equal("open", root.GetAttribute("data-state"));
    }

    private static Dialog NewDialog(List<bool> changes, Signal<bool>? open = null, bool parts = true, bool closeOnBackdrop = true, bool autoFocus = true) => new()
    {
        Open = open,
        OnOpenChange = changes.Add,
        Attributes = [Attr("data-testid", "root")],
        ChildContent = new Slot(() => new Content[]
        {
            new DialogTrigger { ChildContent = new Slot(() => Text("Edit")) },
            new DialogContent
            {
                CloseOnBackdrop = closeOnBackdrop,
                AutoFocus = autoFocus,
                ChildContent = new Slot(() => parts
                    ? new Content[]
                    {
                        new DialogTitle { ChildContent = new Slot(() => Text("Edit profile")) },
                        new DialogDescription { ChildContent = new Slot(() => Text("Change your name.")) },
                        new DialogClose { Attributes = [Class("close")], ChildContent = new Slot(() => Text("Done")) },
                    }
                    : new Content[] { new DialogClose { Attributes = [Class("close")], ChildContent = new Slot(() => Text("Done")) } }),
            },
        }),
    };

    [Fact]
    public void Dialog_links_the_trigger_content_title_and_description()
    {
        using var r = TestRenderer.Render(NewDialog([]));
        var trigger = r.Find("button[aria-haspopup=dialog]");
        var dialog = r.Find("dialog");

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(dialog.GetAttribute("id"), trigger.GetAttribute("aria-controls"));
        Assert.Equal(r.Find("h2").GetAttribute("id"), dialog.GetAttribute("aria-labelledby"));
        Assert.Equal(r.Find("p").GetAttribute("id"), dialog.GetAttribute("aria-describedby"));
        Assert.False(dialog.HasAttribute("role"));
        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal("closed", r.Find("[data-testid=root]").GetAttribute("data-state"));
    }

    [Fact]
    public void Dialog_without_a_title_or_description_does_not_refer_to_them()
    {
        using var r = TestRenderer.Render(NewDialog([], parts: false));
        var dialog = r.Find("dialog");

        Assert.False(dialog.HasAttribute("aria-labelledby"));
        Assert.False(dialog.HasAttribute("aria-describedby"));
    }

    [Fact]
    public void Dialog_trigger_opens_and_close_button_closes_reporting_each_change_and_refocusing_the_trigger()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewDialog(changes));
        var trigger = r.Find("button[aria-haspopup=dialog]");

        r.Click(trigger);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("open", r.Find("dialog").GetAttribute("data-state"));
        Assert.Equal("open", trigger.GetAttribute("data-state"));
        Assert.Equal([true], changes);

        r.Click(r.Find(".close"));

        Assert.Equal("closed", r.Find("dialog").GetAttribute("data-state"));
        Assert.Equal([true, false], changes);
        Assert.Equal(trigger, r.Focused);
    }

    [Fact]
    public void Dialog_closes_on_escape_and_on_a_native_close_reporting_once()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewDialog(changes));
        var dialog = r.Find("dialog");
        r.Click(r.Find("button[aria-haspopup=dialog]"));

        // Escape: cancel, and then the close event of the close() it causes.
        r.Dispatch(dialog, new DomEvent("cancel"));
        r.Dispatch(dialog, new DomEvent("close"));

        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal([true, false], changes);

        // A close the component did not ask for (form method="dialog", a cancel Chrome won't let us stop).
        r.Click(r.Find("button[aria-haspopup=dialog]"));
        r.Dispatch(dialog, new DomEvent("close"));

        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal([true, false, true, false], changes);
    }

    [Fact]
    public void Dialog_reopened_before_its_close_event_arrives_stays_open()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewDialog(changes));
        var trigger = r.Find("button[aria-haspopup=dialog]");
        var dialog = r.Find("dialog");

        // Closed and reopened twice; the browser delivers both close events afterwards.
        r.Click(trigger);
        r.Click(r.Find("button.close"));
        r.Click(trigger);
        r.Click(r.Find("button.close"));
        r.Click(trigger);
        r.Dispatch(dialog, new DomEvent("close"));
        r.Dispatch(dialog, new DomEvent("close"));

        Assert.Equal("open", dialog.GetAttribute("data-state"));
        Assert.Equal([true, false, true, false, true], changes);

        // The next one is a close the browser made.
        r.Dispatch(dialog, new DomEvent("close"));

        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal([true, false, true, false, true, false], changes);
        Assert.Equal(trigger, r.Focused);
    }

    [Fact]
    public void Controlled_dialog_follows_the_callers_signal_without_reporting_it()
    {
        var changes = new List<bool>();
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(NewDialog(changes, open));
        var dialog = r.Find("dialog");

        open.Value = true;
        Assert.Equal("open", dialog.GetAttribute("data-state"));

        open.Value = false;
        r.Dispatch(dialog, new DomEvent("close"));
        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Empty(changes);

        r.Click(r.Find("button[aria-haspopup=dialog]"));
        Assert.True(open.Value);
        Assert.Equal([true], changes);
    }

    [Fact]
    public void Uncontrolled_dialog_starts_from_DefaultOpen_and_keeps_its_own_state()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(new Dialog
        {
            DefaultOpen = true,
            OnOpenChange = changes.Add,
            ChildContent = new Slot(() => new DialogContent { ChildContent = new Slot(() => new DialogClose()) }),
        });
        var dialog = r.Find("dialog");
        Assert.Equal("open", dialog.GetAttribute("data-state"));

        r.Click(r.Find("dialog button"));

        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal([false], changes);
    }

    [Fact]
    public void Dialog_closes_on_a_press_and_click_on_the_backdrop_only()
    {
        var changes = new List<bool>();
        var open = new Signal<bool>(true);
        using var r = TestRenderer.Render(NewDialog(changes, open));
        var dialog = r.Find("dialog");
        r.SetRect(dialog, new Rect(100, 100, 400, 300));

        // The dialog's own padding: the target is the dialog, but the point is inside its box.
        r.Dispatch(dialog, new DomEvent("pointerdown", clientX: 120, clientY: 120));
        r.Dispatch(dialog, new DomEvent("click", clientX: 120, clientY: 120));
        Assert.True(open.Value);

        // A drag that starts in the dialog and ends on the backdrop.
        r.Dispatch(dialog, new DomEvent("pointerdown", clientX: 300, clientY: 200));
        r.Dispatch(dialog, new DomEvent("click", clientX: 10, clientY: 10));
        Assert.True(open.Value);

        r.Dispatch(dialog, new DomEvent("pointerdown", clientX: 10, clientY: 10));
        r.Dispatch(dialog, new DomEvent("click", clientX: 10, clientY: 10));
        Assert.False(open.Value);
        Assert.Equal([false], changes);
    }

    [Fact]
    public void Dialog_with_close_on_backdrop_off_stays_open()
    {
        var open = new Signal<bool>(true);
        using var r = TestRenderer.Render(NewDialog([], open, closeOnBackdrop: false));
        var dialog = r.Find("dialog");
        r.SetRect(dialog, new Rect(100, 100, 400, 300));

        r.Dispatch(dialog, new DomEvent("pointerdown", clientX: 10, clientY: 10));
        r.Dispatch(dialog, new DomEvent("click", clientX: 10, clientY: 10));

        Assert.True(open.Value);
    }

    [Fact]
    public void Dialog_without_auto_focus_focuses_itself_on_open()
    {
        using var r = TestRenderer.Render(NewDialog([], autoFocus: false));
        var dialog = r.Find("dialog");
        Assert.Equal("-1", dialog.GetAttribute("tabindex"));

        r.Click(r.Find("button[aria-haspopup=dialog]"));

        Assert.Equal(dialog, r.Focused);
    }

    private static AlertDialog NewAlertDialog(List<bool> changes, Action onAction) => new()
    {
        OnOpenChange = changes.Add,
        ChildContent = new Slot(() => new Content[]
        {
            new AlertDialogTrigger { ChildContent = new Slot(() => Text("Delete")) },
            new AlertDialogContent
            {
                ChildContent = new Slot(() => new Content[]
                {
                    new AlertDialogTitle { ChildContent = new Slot(() => Text("Delete the file?")) },
                    new AlertDialogDescription { ChildContent = new Slot(() => Text("This cannot be undone.")) },
                    new AlertDialogAction { Attributes = [Class("action"), OnClick(onAction)], ChildContent = new Slot(() => Text("Delete")) },
                    new AlertDialogCancel { Attributes = [Class("cancel")], ChildContent = new Slot(() => Text("Keep")) },
                }),
            },
        }),
    };

    [Fact]
    public void Alert_dialog_focuses_cancel_and_ignores_the_backdrop()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewAlertDialog(changes, () => { }));
        var dialog = r.Find("dialog");
        r.SetRect(dialog, new Rect(100, 100, 400, 300));

        Assert.Equal("alertdialog", dialog.GetAttribute("role"));
        Assert.Equal(r.Find("h2").GetAttribute("id"), dialog.GetAttribute("aria-labelledby"));
        Assert.Equal(r.Find("p").GetAttribute("id"), dialog.GetAttribute("aria-describedby"));

        r.Click(r.Find("button[aria-haspopup=dialog]"));
        Assert.Equal(r.Find(".cancel"), r.Focused);

        r.Dispatch(dialog, new DomEvent("pointerdown", clientX: 10, clientY: 10));
        r.Dispatch(dialog, new DomEvent("click", clientX: 10, clientY: 10));
        Assert.Equal("open", dialog.GetAttribute("data-state"));

        r.Dispatch(dialog, new DomEvent("cancel"));
        Assert.Equal("closed", dialog.GetAttribute("data-state"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Alert_dialog_action_runs_the_callers_handler_and_closes()
    {
        var changes = new List<bool>();
        var actions = 0;
        using var r = TestRenderer.Render(NewAlertDialog(changes, () => actions++));
        r.Click(r.Find("button[aria-haspopup=dialog]"));

        r.Click(r.Find(".action"));

        Assert.Equal(1, actions);
        Assert.Equal("closed", r.Find("dialog").GetAttribute("data-state"));
        Assert.Equal([true, false], changes);
    }

    private static Node FocusScopeHost(Signal<bool> open, Func<Element, Element?>? returnFocus)
    {
        var opener = Button(Class("opener"), On("click", () => open.Value = true), "Open");
        return Div(
            Button(Class("other"), "Other"),
            opener,
            When(() => open.Value, () => Div(new FocusScope
            {
                ReturnFocus = returnFocus is null ? null : () => returnFocus(opener),
                ChildContent = new Slot(() => new Content[]
                {
                    Button(Class("close"), On("click", () => open.Value = false), "Close"),
                }),
            })));
    }

    [Fact]
    public void Focus_scope_gives_focus_to_its_return_target_when_the_click_did_not_focus_the_opener()
    {
        // Safari does not focus a clicked button: the opener is clicked without being focused.
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Lambda(() => FocusScopeHost(open, opener => opener)));
        r.Click(r.Find(".opener"));
        Assert.Equal(r.Find(".close"), r.Focused);

        r.Click(r.Find(".close"));

        Assert.Equal(r.Find(".opener"), r.Focused);
    }

    [Fact]
    public void Focus_scope_return_target_wins_over_the_element_focused_before()
    {
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Lambda(() => FocusScopeHost(open, opener => opener)));
        r.Focus(r.Find(".other"));
        r.Click(r.Find(".opener"));

        r.Click(r.Find(".close"));

        Assert.Equal(r.Find(".opener"), r.Focused);
    }

    [Fact]
    public void Focus_scope_return_target_that_returns_null_gives_focus_back_to_the_element_focused_before()
    {
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Lambda(() => FocusScopeHost(open, _ => null)));
        r.Focus(r.Find(".other"));
        r.Click(r.Find(".opener"));

        r.Click(r.Find(".close"));

        Assert.Equal(r.Find(".other"), r.Focused);
    }
}
