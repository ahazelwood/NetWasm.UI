using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The positioning maths (<see cref="Placement"/>) and the Popover compound component in NwUi.Primitives.</summary>
public class PopoverTests
{
    // The anchor spans x 100–180 and y 100–120; the panel is 200 × 100.
    private static readonly Rect Anchor = new(100, 100, 80, 20);
    private static readonly Rect Screen = new(0, 0, 1000, 800);

    private static PlacementResult Place(
        Rect anchor, string side, string align = "center", Rect? viewport = null, double sideOffset = 0, double alignOffset = 0,
        double padding = 0, bool avoidCollisions = true, double width = 200, double height = 100) =>
        Placement.Compute(anchor, width, height, viewport ?? Screen, side, align, sideOffset, alignOffset, padding, avoidCollisions);

    private static void AssertAt(PlacementResult r, double x, double y, string side, string align)
    {
        Assert.Equal((x, y, side, align), (r.X, r.Y, r.Side, r.Align));
    }

    [Fact]
    public void Placement_puts_the_panel_on_each_side_with_each_alignment()
    {
        AssertAt(Place(Anchor, "bottom", "start"), 100, 120, "bottom", "start");
        AssertAt(Place(Anchor, "bottom", "center"), 40, 120, "bottom", "center");
        AssertAt(Place(new Rect(400, 100, 80, 20), "bottom", "end"), 280, 120, "bottom", "end");
        AssertAt(Place(new Rect(400, 300, 80, 20), "top", "start"), 400, 200, "top", "start");
        AssertAt(Place(new Rect(400, 300, 80, 20), "right", "start"), 480, 300, "right", "start");
        AssertAt(Place(new Rect(400, 300, 80, 20), "right", "center"), 480, 260, "right", "center");
        AssertAt(Place(new Rect(400, 300, 80, 20), "left", "end"), 200, 220, "left", "end");
    }

    [Fact]
    public void Placement_applies_the_side_and_align_offsets()
    {
        var anchor = new Rect(400, 300, 80, 20);
        AssertAt(Place(anchor, "bottom", "start", sideOffset: 8, alignOffset: 10), 410, 328, "bottom", "start");
        AssertAt(Place(anchor, "bottom", "center", alignOffset: 10), 350, 320, "bottom", "center");

        // For end the offset moves the panel back towards the start, away from the aligned edge.
        AssertAt(Place(anchor, "bottom", "end", alignOffset: 10), 270, 320, "bottom", "end");
        AssertAt(Place(anchor, "top", "center", sideOffset: 8), 340, 192, "top", "center");
        AssertAt(Place(anchor, "left", "start", sideOffset: 8), 192, 300, "left", "start");
    }

    [Fact]
    public void Placement_reads_unknown_sides_and_alignments_as_bottom_and_center()
    {
        AssertAt(Place(new Rect(400, 300, 80, 20), "diagonal", "middle"), 340, 320, "bottom", "center");
        AssertAt(Placement.Compute(new Rect(400, 300, 80, 20), 200, 100, Screen, null, null), 340, 320, "bottom", "center");
    }

    [Fact]
    public void Placement_flips_to_the_opposite_side_when_only_that_one_has_room()
    {
        // 100px above, the panel needs 100 + 8.
        AssertAt(Place(Anchor, "top", "start"), 100, 0, "top", "start");
        AssertAt(Place(Anchor, "top", "start", sideOffset: 8), 100, 128, "bottom", "start");

        var nearBottom = new Rect(100, 750, 80, 20);
        AssertAt(Place(nearBottom, "bottom", "start"), 100, 650, "top", "start");

        // 100px on the left for a 200px panel: flips to the right.
        AssertAt(Place(new Rect(100, 300, 80, 20), "left", "start"), 180, 300, "right", "start");
        AssertAt(Place(new Rect(900, 300, 80, 20), "right", "start"), 700, 300, "left", "start");
    }

    [Fact]
    public void Placement_counts_the_collision_padding_as_lost_room()
    {
        var anchor = new Rect(100, 650, 80, 20);
        AssertAt(Place(anchor, "bottom", "start"), 100, 670, "bottom", "start");
        AssertAt(Place(anchor, "bottom", "start", padding: 40), 100, 550, "top", "start");
    }

    [Fact]
    public void Placement_mirrors_start_and_end_alignment_that_overflows()
    {
        AssertAt(Place(new Rect(900, 100, 80, 20), "bottom", "start"), 780, 120, "bottom", "end");
        AssertAt(Place(Anchor, "bottom", "end"), 100, 120, "bottom", "start");
        AssertAt(Place(new Rect(400, 750, 80, 20), "right", "start"), 480, 670, "right", "end");
    }

    [Fact]
    public void Placement_shifts_along_the_side_to_stay_in_the_viewport()
    {
        // Centered under an anchor at the right edge it would end at 1060.
        AssertAt(Place(new Rect(900, 100, 80, 20), "bottom", "center"), 800, 120, "bottom", "center");
        AssertAt(Place(new Rect(900, 100, 80, 20), "bottom", "center", padding: 10), 790, 120, "bottom", "center");
        AssertAt(Place(new Rect(10, 100, 40, 20), "bottom", "center", padding: 8), 8, 120, "bottom", "center");
    }

    [Fact]
    public void Placement_stays_on_the_roomier_side_and_overlaps_the_anchor_when_neither_side_fits()
    {
        var viewport = new Rect(0, 0, 1000, 300);

        // 110px below and 170px above for a 200px panel: the top, clamped into the viewport over the anchor.
        var r = Place(new Rect(100, 170, 80, 20), "bottom", "start", viewport, height: 200);
        AssertAt(r, 100, 0, "top", "start");
        Assert.Equal(170, r.AvailableHeight);
        AssertAt(Place(new Rect(100, 150, 80, 20), "top", "start", viewport, height: 200), 100, 0, "top", "start");

        // As tall as the viewport allows: pinned to the top padding.
        AssertAt(Place(new Rect(100, 10, 80, 20), "bottom", "start", new Rect(0, 0, 1000, 150), padding: 5, height: 400), 100, 5, "bottom", "start");
    }

    [Fact]
    public void Placement_follows_an_anchor_that_scrolled_out_of_the_viewport()
    {
        // Scrolled up out of view: the panel goes with it instead of sticking to the top edge.
        AssertAt(Place(new Rect(100, -200, 80, 20), "bottom", "start"), 100, -180, "bottom", "start");

        // Scrolled out on the left: shifted no further than the anchor's right edge.
        AssertAt(Place(new Rect(-500, 100, 80, 20), "bottom", "start"), -420, 120, "bottom", "start");
        AssertAt(Place(new Rect(1500, 100, 80, 20), "bottom", "start"), 1300, 120, "bottom", "end");
    }

    [Fact]
    public void Placement_without_collision_handling_keeps_the_requested_place()
    {
        AssertAt(Place(new Rect(100, 300, 80, 20), "left", "start", avoidCollisions: false), -100, 300, "left", "start");
        AssertAt(Place(Anchor, "bottom", "end", avoidCollisions: false), -20, 120, "bottom", "end");
        AssertAt(Place(new Rect(100, 750, 80, 20), "bottom", "start", avoidCollisions: false), 100, 770, "bottom", "start");
    }

    [Fact]
    public void Placement_reports_the_room_on_the_chosen_side_and_across_it()
    {
        var below = Place(Anchor, "bottom", "start", sideOffset: 8, padding: 10);
        Assert.Equal((980.0, 662.0), (below.AvailableWidth, below.AvailableHeight));

        var flipped = Place(new Rect(100, 750, 80, 20), "bottom", "start", sideOffset: 8, padding: 10);
        Assert.Equal(("top", 732.0), (flipped.Side, flipped.AvailableHeight));

        var right = Place(new Rect(400, 300, 80, 20), "right", "start", sideOffset: 4, padding: 10);
        Assert.Equal((506.0, 780.0), (right.AvailableWidth, right.AvailableHeight));

        // No room at all is zero, not negative.
        var off = Place(new Rect(100, 900, 80, 20), "bottom", "start", avoidCollisions: false);
        Assert.Equal(0, off.AvailableHeight);
    }

    private static Popover NewPopover(
        Signal<bool>? open = null, Action<bool>? onChange = null, string side = "bottom", Content[]? contentAttributes = null) => new()
    {
        Open = open,
        OnOpenChange = onChange,
        Attributes = [Class("picker")],
        ChildContent = new Slot(() => new Content[]
        {
            new PopoverTrigger { Attributes = [Class("trigger")], ChildContent = new Slot(() => Text("Open")) },
            new PopoverContent
            {
                Side = side,
                Attributes = contentAttributes ?? [Attr("aria-label", "Details")],
                ChildContent = new Slot(() => new Content[]
                {
                    P("Details"),
                    new PopoverClose { Attributes = [Class("close")], ChildContent = new Slot(() => Text("Close")) },
                }),
            },
        }),
    };

    private static (TestElement Trigger, TestElement Content) Parts(TestRenderer r) =>
        (r.Find("[aria-haspopup=dialog]"), r.Find("[role=dialog]"));

    [Fact]
    public void Popover_links_the_trigger_and_the_content()
    {
        using var r = TestRenderer.Render(NewPopover());
        var (trigger, content) = Parts(r);
        var root = r.Find(".picker");

        Assert.Equal("display:contents", root.GetAttribute("style"));
        Assert.Equal("closed", root.GetAttribute("data-state"));
        Assert.Equal("button", trigger.GetAttribute("type"));
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("aria-controls"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("popovertarget"));
        Assert.Equal("auto", content.GetAttribute("popover"));
        Assert.Equal("Details", content.GetAttribute("aria-label"));
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal("bottom", content.GetAttribute("data-side"));
        Assert.Equal("center", content.GetAttribute("data-align"));
    }

    [Fact]
    public void Clicking_the_trigger_opens_the_popover_next_to_it_and_moves_focus_in()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewPopover(onChange: changes.Add));
        var (trigger, content) = Parts(r);
        r.SetRect(trigger, new Rect(100, 100, 80, 20));
        r.SetRect(content, new Rect(0, 0, 200, 100));

        r.Click(trigger);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Equal("open", r.Find(".picker").GetAttribute("data-state"));
        Assert.Equal(
            "position:fixed;inset:auto;margin:0;top:120px;left:40px;--nwui-anchor-width:80px;--nwui-anchor-height:20px;"
            + "--nwui-available-width:1024px;--nwui-available-height:648px",
            content.GetAttribute("style"));
        Assert.Equal("close", r.Focused?.GetAttribute("class"));
        Assert.Equal([true], changes);

        r.Click(trigger);

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Popover_close_button_closes_it()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewPopover(onChange: changes.Add));
        var (trigger, content) = Parts(r);
        r.Click(trigger);

        r.Click(r.Find(".close"));

        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void A_light_dismiss_writes_the_state_back_and_returns_focus_to_the_trigger()
    {
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewPopover(onChange: changes.Add));
        var (trigger, content) = Parts(r);
        r.Click(trigger);
        r.Focus(r.Find(".close"));

        // What the browser fires on Escape or a click outside.
        r.Dispatch(content, new DomEvent("beforetoggle") { NewState = "closed" });

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("closed", content.GetAttribute("data-state"));
        Assert.Equal("trigger", r.Focused?.GetAttribute("class"));
        Assert.Equal("position:fixed;inset:auto;margin:0;top:0;left:0", content.GetAttribute("style"));
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void A_light_dismiss_with_focus_outside_leaves_the_focus_alone()
    {
        using var r = TestRenderer.Render(NewPopover(contentAttributes: []));
        var (trigger, content) = Parts(r);
        r.Click(trigger);
        r.Focus(r.Find(".picker"));

        r.Dispatch(content, new DomEvent("beforetoggle") { NewState = "closed" });

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("picker", r.Focused?.GetAttribute("class"));
    }

    [Fact]
    public void Controlled_popover_follows_the_callers_signal_without_reporting_it()
    {
        var open = new Signal<bool>(false);
        var changes = new List<bool>();
        using var r = TestRenderer.Render(NewPopover(open, changes.Add));
        var (trigger, content) = Parts(r);
        r.SetRect(trigger, new Rect(100, 100, 80, 20));
        r.SetRect(content, new Rect(0, 0, 200, 100));

        open.Value = true;

        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Contains("top:120px;left:40px", content.GetAttribute("style"));

        open.Value = false;

        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Empty(changes);

        // The browser's beforetoggle after hidePopover() is not a dismissal.
        r.Dispatch(content, new DomEvent("beforetoggle") { NewState = "closed" });
        Assert.Empty(changes);

        r.Click(trigger);
        Assert.True(open.Value);
        Assert.Equal([true], changes);
    }

    [Fact]
    public void Popover_flips_above_the_trigger_near_the_bottom_of_the_viewport()
    {
        using var r = TestRenderer.Render(NewPopover());
        var (trigger, content) = Parts(r);
        r.Viewport = new Rect(0, 0, 1024, 300);
        r.SetRect(trigger, new Rect(100, 250, 80, 20));
        r.SetRect(content, new Rect(0, 0, 200, 100));

        r.Click(trigger);

        Assert.Equal("top", content.GetAttribute("data-side"));
        Assert.Contains("top:150px;left:40px", content.GetAttribute("style"));
    }

    [Fact]
    public void Open_popover_follows_scrolling_resizing_and_its_own_size()
    {
        using var r = TestRenderer.Render(NewPopover());
        var (trigger, content) = Parts(r);
        r.SetRect(trigger, new Rect(100, 100, 80, 20));
        r.SetRect(content, new Rect(0, 0, 200, 100));
        r.Click(trigger);

        r.SetRect(trigger, new Rect(100, 60, 80, 20));
        r.DispatchWindow(new DomEvent("scroll"));
        Assert.Contains("top:80px;left:40px", content.GetAttribute("style"));

        r.SetRect(trigger, new Rect(300, 60, 80, 20));
        r.DispatchWindow(new DomEvent("resize"));
        Assert.Contains("top:80px;left:240px", content.GetAttribute("style"));

        // Its own size changes (the resize observer).
        r.SetRect(content, new Rect(0, 0, 100, 100));
        Assert.Contains("top:80px;left:290px", content.GetAttribute("style"));

        // Closed: no longer listening.
        r.Click(trigger);
        r.Dispatch(content, new DomEvent("beforetoggle") { NewState = "closed" });
        r.SetRect(trigger, new Rect(500, 60, 80, 20));
        r.DispatchWindow(new DomEvent("scroll"));
        Assert.Equal("position:fixed;inset:auto;margin:0;top:0;left:0", content.GetAttribute("style"));
    }

    [Fact]
    public void Popover_content_joins_the_callers_class_and_style_after_its_position()
    {
        using var r = TestRenderer.Render(NewPopover(contentAttributes: [Class("panel"), Style("width:10rem")]));
        var (_, content) = Parts(r);

        Assert.Equal("panel", content.GetAttribute("class"));
        Assert.Equal("position:fixed;inset:auto;margin:0;top:0;left:0;width:10rem", content.GetAttribute("style"));
    }

    [Fact]
    public void Popover_content_keeps_its_generated_id_so_the_trigger_points_at_it()
    {
        using var r = TestRenderer.Render(NewPopover(contentAttributes: [Attr("id", "mine")]));
        var (trigger, content) = Parts(r);

        Assert.NotEqual("mine", content.GetAttribute("id"));
        Assert.Equal(content.GetAttribute("id"), trigger.GetAttribute("popovertarget"));
    }

    [Fact]
    public void Default_open_popover_opens_after_mounting()
    {
        var popover = NewPopover();
        popover.DefaultOpen = true;
        using var r = TestRenderer.Render(popover);
        var (trigger, content) = Parts(r);

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("open", content.GetAttribute("data-state"));
        Assert.Contains("--nwui-anchor-width:0px", content.GetAttribute("style"));
    }
}
