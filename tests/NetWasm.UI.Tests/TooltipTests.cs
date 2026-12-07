using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The Tooltip compound component in NwUi.Primitives, on the fake clock of <see cref="TestRenderer.AdvanceTime"/>.</summary>
public class TooltipTests
{
    private static Tooltip NewTooltip(string name, Signal<bool>? open = null, Action<bool>? onChange = null, int? delayMs = null) => new()
    {
        Open = open,
        OnOpenChange = onChange,
        DelayMs = delayMs,
        Attributes = [Class("tip-" + name)],
        ChildContent = new Slot(() => new Content[]
        {
            new TooltipTrigger { Attributes = [Class("trigger-" + name), Attr("aria-label", "Add")], ChildContent = new Slot(() => Text("+")) },
            new TooltipContent { Attributes = [Class("content-" + name)], ChildContent = new Slot(() => Text("Add to library")) },
        }),
    };

    private static TooltipProvider NewProvider(params Tooltip[] tooltips) => new()
    {
        DelayMs = 500,
        SkipDelayMs = 300,
        ChildContent = new Slot(() => Array.ConvertAll(tooltips, t => (Content)t)),
    };

    private static (TestElement Trigger, TestElement Content) Parts(TestRenderer r, string name = "a") =>
        (r.Find(".trigger-" + name), r.Find(".content-" + name));

    private static DomEvent Enter(string pointerType = "mouse") => new("pointerenter") { PointerType = pointerType };

    private static DomEvent Leave() => new("pointerleave") { PointerType = "mouse" };

    [Fact]
    public void Tooltip_wires_the_trigger_and_the_content()
    {
        using var r = TestRenderer.Render(NewTooltip("a"));
        var (trigger, content) = Parts(r);

        Assert.Equal("display:contents", r.Find(".tip-a").GetAttribute("style"));
        Assert.Equal("button", trigger.GetAttribute("type"));
        Assert.Null(trigger.GetAttribute("aria-describedby"));
        Assert.Equal("closed", trigger.GetAttribute("data-state"));
        Assert.Equal("tooltip", content.GetAttribute("role"));
        Assert.Equal("manual", content.GetAttribute("popover"));
        Assert.Null(content.GetAttribute("tabindex"));
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal("top", content.GetAttribute("data-side"));

        r.Focus(trigger);

        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("aria-describedby"));
        Assert.Equal("instant-open", trigger.GetAttribute("data-state"));
        Assert.Equal("instant-open", content.GetAttribute("data-state"));
        Assert.Equal("instant-open", r.Find(".tip-a").GetAttribute("data-state"));

        // It never takes the focus.
        Assert.Equal("trigger-a", r.Focused?.GetAttribute("class"));
    }

    [Fact]
    public void Hovering_opens_after_the_delay_and_leaving_closes_after_the_grace()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewTooltip("a", onChange: changes.Add));
        var (trigger, content) = Parts(r);

        r.Dispatch(trigger, Enter());
        r.AdvanceTime(699);
        Assert.Equal("closed", content.GetAttribute("data-state"));

        r.AdvanceTime(1);
        Assert.Equal("delayed-open", content.GetAttribute("data-state"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("aria-describedby"));

        r.Dispatch(trigger, Leave());
        r.AdvanceTime(TooltipState.CloseGraceMs - 1);
        Assert.Equal("delayed-open", content.GetAttribute("data-state"));

        r.AdvanceTime(1);
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Null(trigger.GetAttribute("aria-describedby"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Leaving_before_the_delay_cancels_the_opening()
    {
        using var r = TestRenderer.Render(NewTooltip("a", delayMs: 200));
        var (trigger, content) = Parts(r);

        r.Dispatch(trigger, Enter("pen"));
        r.AdvanceTime(150);
        r.Dispatch(trigger, Leave());
        r.AdvanceTime(500);

        Assert.Equal("closed", content.GetAttribute("data-state"));
    }

    [Fact]
    public void Touch_does_not_open_it()
    {
        using var r = TestRenderer.Render(NewTooltip("a"));
        var (trigger, content) = Parts(r);

        r.Dispatch(trigger, Enter("touch"));
        r.AdvanceTime(1000);
        Assert.Equal("closed", content.GetAttribute("data-state"));

        // A tap: the focus that follows the press is not keyboard focus.
        r.Dispatch(trigger, new DomEvent("pointerdown") { PointerType = "touch" });
        r.Focus(trigger);
        r.Click(trigger);
        Assert.Equal("closed", content.GetAttribute("data-state"));
    }

    [Fact]
    public void Keyboard_focus_opens_it_at_once_and_blur_closes_it()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewTooltip("a", onChange: changes.Add));
        var (trigger, content) = Parts(r);

        r.Focus(trigger);
        Assert.Equal("instant-open", content.GetAttribute("data-state"));

        r.Dispatch(trigger, new DomEvent("focusout"));
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Focus_from_a_click_does_not_open_it_until_the_keyboard_is_used()
    {
        using var r = TestRenderer.Render(NewTooltip("a"));
        var (trigger, content) = Parts(r);

        r.Dispatch(trigger, new DomEvent("pointerdown") { PointerType = "mouse" });
        r.Focus(trigger);
        Assert.Equal("closed", content.GetAttribute("data-state"));

        // Tab away and back.
        r.DispatchDocument(new DomEvent("keydown", key: "Tab"));
        r.Focus(trigger);
        Assert.Equal("instant-open", content.GetAttribute("data-state"));
    }

    [Fact]
    public void Escape_and_a_click_on_the_trigger_close_it()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewTooltip("a", onChange: changes.Add));
        var (trigger, content) = Parts(r);

        r.Focus(trigger);
        r.KeyDown(trigger, "Escape");
        Assert.Equal("closed", content.GetAttribute("data-state"));

        // Past the skip window, so the hover waits for the delay again.
        r.AdvanceTime(300);
        r.Dispatch(trigger, Enter());
        r.AdvanceTime(700);
        Assert.Equal("delayed-open", content.GetAttribute("data-state"));

        r.Click(trigger);
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal([true, false, true, false], changes);

        // Escape is only listened for while open.
        r.KeyDown(trigger, "Escape");
        Assert.Equal([true, false, true, false], changes);
    }

    [Fact]
    public void Moving_the_pointer_into_the_content_keeps_it_open()
    {
        using var r = TestRenderer.Render(NewTooltip("a"));
        var (trigger, content) = Parts(r);
        r.Dispatch(trigger, Enter());
        r.AdvanceTime(700);

        r.Dispatch(trigger, Leave());
        r.AdvanceTime(50);
        r.Dispatch(content, Enter());
        r.AdvanceTime(1000);
        Assert.Equal("delayed-open", content.GetAttribute("data-state"));

        r.Dispatch(content, Leave());
        r.AdvanceTime(TooltipState.CloseGraceMs);
        Assert.Equal("closed", content.GetAttribute("data-state"));
    }

    [Fact]
    public void The_provider_skips_the_delay_right_after_a_tooltip_closed()
    {
        using var r = TestRenderer.Render(NewProvider(NewTooltip("a"), NewTooltip("b"), NewTooltip("c")));
        var (a, contentA) = Parts(r, "a");
        var (b, contentB) = Parts(r, "b");
        var (c, contentC) = Parts(r, "c");

        // The provider's delay.
        r.Dispatch(a, Enter());
        r.AdvanceTime(499);
        Assert.Equal("closed", contentA.GetAttribute("data-state"));
        r.AdvanceTime(1);
        Assert.Equal("delayed-open", contentA.GetAttribute("data-state"));

        // Straight on to the next trigger: it opens at once.
        r.Dispatch(a, Leave());
        r.AdvanceTime(TooltipState.CloseGraceMs);
        r.AdvanceTime(299 - TooltipState.CloseGraceMs);
        r.Dispatch(b, Enter());
        Assert.Equal("closed", contentA.GetAttribute("data-state"));
        Assert.Equal("instant-open", contentB.GetAttribute("data-state"));

        // Past the skip delay the delay is back.
        r.Dispatch(b, Leave());
        r.AdvanceTime(TooltipState.CloseGraceMs + 300);
        r.Dispatch(c, Enter());
        Assert.Equal("closed", contentC.GetAttribute("data-state"));
        r.AdvanceTime(500);
        Assert.Equal("delayed-open", contentC.GetAttribute("data-state"));
    }

    [Fact]
    public void Opening_one_tooltip_closes_the_other_in_the_same_provider()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewProvider(NewTooltip("a", onChange: changes.Add), NewTooltip("b")));
        var (a, contentA) = Parts(r, "a");
        var (b, contentB) = Parts(r, "b");

        r.Focus(a);
        r.Dispatch(b, Enter());

        // Within the skip window: no delay.
        Assert.Equal("closed", contentA.GetAttribute("data-state"));
        Assert.Equal("instant-open", contentB.GetAttribute("data-state"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Tooltips_without_a_provider_do_not_share_the_skip_window()
    {
        using var r = TestRenderer.Render(new Lambda(() => Div(NewTooltip("a"), NewTooltip("b"))));
        var (a, contentA) = Parts(r, "a");
        var (b, contentB) = Parts(r, "b");

        r.Focus(a);
        r.Dispatch(b, Enter());

        Assert.Equal("instant-open", contentA.GetAttribute("data-state"));
        Assert.Equal("closed", contentB.GetAttribute("data-state"));
    }

    [Fact]
    public void Controlled_tooltip_follows_the_callers_signal_without_reporting_it()
    {
        var open = new Signal<bool>(false);
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewTooltip("a", open, changes.Add));
        var (trigger, content) = Parts(r);

        open.Value = true;
        Assert.Equal("instant-open", content.GetAttribute("data-state"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("aria-describedby"));

        open.Value = false;
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Empty(changes);

        r.Focus(trigger);
        Assert.True(open.Value);
        Assert.Equal([true], changes);
    }

    [Fact]
    public void Default_open_starts_open()
    {
        using var r = TestRenderer.Render(new Tooltip
        {
            DefaultOpen = true,
            ChildContent = new Slot(() => new Content[]
            {
                new TooltipTrigger { ChildContent = new Slot(() => Text("?")) },
                new TooltipContent { Side = "right", ChildContent = new Slot(() => Text("Help")) },
            }),
        });

        Assert.Equal("instant-open", r.Find("[role=tooltip]").GetAttribute("data-state"));
        Assert.Equal("right", r.Find("[role=tooltip]").GetAttribute("data-side"));
    }

    [Fact]
    public void A_removed_tooltip_cancels_its_timers()
    {
        var show = new Signal<bool>(true);
        var changes = new List<bool>();
        using var r = TestRenderer.Render(new TooltipProvider
        {
            ChildContent = new Slot(() => Div(When(() => show.Value, () => Div(NewTooltip("a", onChange: changes.Add))))),
        });
        var (trigger, _) = Parts(r);

        r.Dispatch(trigger, Enter());
        show.Value = false;
        r.AdvanceTime(1000);

        Assert.Empty(changes);
    }
}
