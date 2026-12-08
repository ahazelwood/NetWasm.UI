using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The dismiss-layer stack in NwUi.Primitives (issue #89): Escape closes only the topmost overlay. The fake DOM does
/// not close popovers or dialogs itself, so a test plays the browser's close request with the event it would fire
/// (<c>beforetoggle</c> for an auto popover, <c>cancel</c> for a modal dialog).
/// </summary>
public class DismissLayerTests
{
    private static DomEvent BrowserHides => new("beforetoggle") { NewState = "closed" };

    private static Tooltip NewTooltip(string name) => new()
    {
        ChildContent = new Slot(() => new Content[]
        {
            new TooltipTrigger { Attributes = [Class("trigger-" + name), Attr("aria-label", "Add")], ChildContent = new Slot(() => Text("+")) },
            new TooltipContent { Attributes = [Class("tip-" + name)], ChildContent = new Slot(() => Text("Add to library")) },
        }),
    };

    private static Dialog NewDialog(List<bool> changes, params Content[] content) => new()
    {
        OnOpenChange = changes.Add,
        ChildContent = new Slot(() => new Content[]
        {
            new DialogTrigger { Attributes = [Class("open-dialog")], ChildContent = new Slot(() => Text("Edit")) },
            new DialogContent { ChildContent = new Slot(() => content) },
        }),
    };

    private static Popover NewPopover(List<bool> changes, params Content[] content) => new()
    {
        OnOpenChange = changes.Add,
        ChildContent = new Slot(() => new Content[]
        {
            new PopoverTrigger { Attributes = [Class("open-popover")], ChildContent = new Slot(() => Text("More")) },
            new PopoverContent { Attributes = [Class("popover")], ChildContent = new Slot(() => content) },
        }),
    };

    private static Menu NewMenu(List<bool> changes, params Content[] items) => new()
    {
        OnOpenChange = changes.Add,
        ChildContent = new Slot(() => new Content[]
        {
            new MenuTrigger { Attributes = [Class("open-menu")], ChildContent = new Slot(() => Text("Actions")) },
            new MenuContent
            {
                Attributes = [Class("menu")],
                ChildContent = new Slot(() => new Content[] { new MenuItem { TextValue = "New" } }.Concat(items).ToArray()),
            },
        }),
    };

    private static Root Wrap(params Content[] content) => new(content);

    [Fact]
    public void A_tooltip_opens_as_an_auto_popover_nested_in_an_open_popover_and_stays_manual_outside()
    {
        var popover = new List<bool>();
        using var r = TestRenderer.Render(Wrap(NewTooltip("out"), NewPopover(popover, NewTooltip("in"))));

        r.Focus(r.Find(".trigger-out"));
        Assert.Equal("manual", r.Find(".tip-out").GetAttribute("popover"));
        r.KeyDown(r.Find(".trigger-out"), "Escape");
        Assert.Equal("closed", r.Find(".tip-out").GetAttribute("data-state"));

        r.Click(r.Find(".open-popover"));
        r.Focus(r.Find(".trigger-in"));
        var tip = r.Find(".tip-in");
        Assert.Equal("instant-open", tip.GetAttribute("data-state"));
        Assert.Equal("auto", tip.GetAttribute("popover"));

        // The browser's close request goes to the topmost auto popover, the tooltip; the stack leaves it to it.
        r.KeyDown(r.Find(".trigger-in"), "Escape");
        Assert.Equal("instant-open", tip.GetAttribute("data-state"));
        r.Dispatch(tip, BrowserHides);
        Assert.Equal("closed", tip.GetAttribute("data-state"));
        Assert.Equal("open", r.Find(".popover").GetAttribute("data-state"));
        Assert.Equal([true], popover);
    }

    [Fact]
    public void A_tooltip_moved_out_of_an_open_popover_with_a_portal_stays_manual()
    {
        var popover = new List<bool>();
        var tooltip = new Tooltip
        {
            ChildContent = new Slot(() => new Content[]
            {
                new TooltipTrigger { Attributes = [Class("trigger-p"), Attr("aria-label", "Add")], ChildContent = new Slot(() => Text("+")) },
                Html.Portal("#overlays", new TooltipContent { Attributes = [Class("tip-p")], ChildContent = new Slot(() => Text("Add")) }),
            }),
        };
        using var r = TestRenderer.Render(Wrap(NewPopover(popover, tooltip, NewTooltip("in"))));
        r.Click(r.Find(".open-popover"));

        // Shown as auto outside the popover, it would make the browser close the popover.
        r.Focus(r.Find(".trigger-p"));
        var tip = r.Find(".tip-p");
        Assert.Equal("instant-open", tip.GetAttribute("data-state"));
        Assert.Equal("manual", tip.GetAttribute("popover"));
        r.KeyDown(r.Find(".trigger-p"), "Escape");
        Assert.Equal("closed", tip.GetAttribute("data-state"));

        // A tooltip inside it still nests, and the mode is picked again on each open.
        r.Focus(r.Find(".trigger-in"));
        Assert.Equal("auto", r.Find(".tip-in").GetAttribute("popover"));
        Assert.Equal("open", r.Find(".popover").GetAttribute("data-state"));
        Assert.Equal([true], popover);
    }

    [Fact]
    public void Escape_on_a_tooltip_in_a_dialog_closes_the_tooltip_and_the_next_one_the_dialog()
    {
        var dialog = new List<bool>();
        using var r = TestRenderer.Render(NewDialog(dialog, NewTooltip("a")));
        r.Click(r.Find(".open-dialog"));
        var trigger = r.Find(".trigger-a");
        var tip = r.Find(".tip-a");

        r.Focus(trigger);
        Assert.Equal("auto", tip.GetAttribute("popover"));

        // The tooltip opened after the dialog, so it is the topmost close watcher and gets the close request.
        r.KeyDown(trigger, "Escape");
        r.Dispatch(tip, BrowserHides);
        Assert.Equal("closed", tip.GetAttribute("data-state"));
        Assert.Equal("open", r.Find("dialog").GetAttribute("data-state"));

        r.KeyDown(trigger, "Escape");
        r.Dispatch(r.Find("dialog"), new DomEvent("cancel"));
        Assert.Equal("closed", r.Find("dialog").GetAttribute("data-state"));
        Assert.Equal([true, false], dialog);
    }

    [Fact]
    public void Escape_in_a_menu_with_a_tooltip_open_on_an_item_closes_the_tooltip_first()
    {
        var menu = new List<bool>();
        using var r = TestRenderer.Render(NewMenu(menu, NewTooltip("a")));
        r.Click(r.Find(".open-menu"));
        var trigger = r.Find(".trigger-a");
        r.Focus(trigger);
        Assert.Equal("auto", r.Find(".tip-a").GetAttribute("popover"));

        // The menu cancels every keydown, so the browser closes nothing and the stack closes the top layer.
        r.KeyDown(trigger, "Escape");
        Assert.Equal("closed", r.Find(".tip-a").GetAttribute("data-state"));
        Assert.Equal("open", r.Find(".menu").GetAttribute("data-state"));

        r.KeyDown(trigger, "Escape");
        Assert.Equal("closed", r.Find(".menu").GetAttribute("data-state"));
        Assert.Equal([true, false], menu);
    }

    [Fact]
    public void Escape_in_a_menu_or_a_select_inside_a_popover_closes_only_the_menu_or_the_select()
    {
        var popover = new List<bool>();
        var menu = new List<bool>();
        var select = new List<bool>();
        using var r = TestRenderer.Render(NewPopover(
            popover,
            NewMenu(menu),
            new Select
            {
                OnOpenChange = select.Add,
                ChildContent = new Slot(() => new Content[]
                {
                    new SelectTrigger { Attributes = [Class("open-select")], ChildContent = new Slot(() => new SelectValue()) },
                    new SelectContent { Attributes = [Class("list")], ChildContent = new Slot(() => new SelectItem { Value = "apple" }) },
                }),
            }));
        r.Click(r.Find(".open-popover"));

        r.Click(r.Find(".open-menu"));
        r.KeyDown(r.Find(".menu"), "Escape");
        Assert.Equal("closed", r.Find(".menu").GetAttribute("data-state"));

        r.Click(r.Find(".open-select"));
        r.KeyDown(r.Find(".list"), "Escape");
        Assert.Equal("closed", r.Find(".list").GetAttribute("data-state"));
        Assert.Equal(r.Find(".open-select"), r.Focused);

        Assert.Equal("open", r.Find(".popover").GetAttribute("data-state"));
        Assert.Equal([true, false], menu);
        Assert.Equal([true, false], select);
        Assert.Equal([true], popover);
    }

    [Fact]
    public void Escape_in_a_combobox_in_a_dialog_closes_the_list_then_clears_then_closes_the_dialog()
    {
        var dialog = new List<bool>();
        var query = new Signal<string>("");
        using var r = TestRenderer.Render(NewDialog(dialog, new Combobox
        {
            Query = query,
            DefaultValue = "go",
            ChildContent = new Slot(() => new Content[]
            {
                new ComboboxInput { Attributes = [Class("input")] },
                new ComboboxContent
                {
                    Attributes = [Class("list")],
                    ChildContent = new Slot(() => new ComboboxItem { Value = "go", TextValue = "Go" }),
                },
            }),
        }));
        r.Click(r.Find(".open-dialog"));
        var input = r.Find(".input");
        var dialogElement = r.Find("dialog");
        r.Focus(input);
        r.KeyDown(input, "ArrowDown");
        Assert.Equal("open", r.Find(".list").GetAttribute("data-state"));

        // Each Escape is not cancelled, so the browser's cancel follows it.
        void Escape()
        {
            r.KeyDown(input, "Escape");
            r.Dispatch(dialogElement, new DomEvent("cancel"));
        }

        Escape();
        Assert.Equal("closed", r.Find(".list").GetAttribute("data-state"));
        Assert.Equal("open", dialogElement.GetAttribute("data-state"));
        Assert.Equal("Go", query.Peek());

        Escape();
        Assert.Equal("", query.Peek());
        Assert.Equal("open", dialogElement.GetAttribute("data-state"));

        Escape();
        Assert.Equal("closed", dialogElement.GetAttribute("data-state"));
        Assert.Equal([true, false], dialog);
    }

    [Fact]
    public void A_cancel_that_no_layer_took_closes_the_dialog()
    {
        var dialog = new List<bool>();
        using var r = TestRenderer.Render(NewDialog(dialog));
        r.Click(r.Find(".open-dialog"));

        // A close request without a keydown (a back gesture), and Escape on the dialog itself.
        r.Dispatch(r.Find("dialog"), new DomEvent("cancel"));
        Assert.Equal([true, false], dialog);

        r.Click(r.Find(".open-dialog"));
        r.KeyDown(r.Find("dialog"), "Escape");
        Assert.Equal("open", r.Find("dialog").GetAttribute("data-state"));
        r.Dispatch(r.Find("dialog"), new DomEvent("cancel"));
        Assert.Equal([true, false, true, false], dialog);
    }

    private sealed class Root(Content[] content) : Component
    {
        protected override Node Build() => Div(content);
    }
}
