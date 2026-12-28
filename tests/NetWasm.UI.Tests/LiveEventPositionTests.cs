using NetWasm.UI.Dom;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The live event's position, scroll, wheel, touch and key members (TargetScroll, Offset, Page, WheelDelta, Touches,
/// ChangedTouches, Code, IsTrusted, CapsLock), which read through IEventDataHost: like the drag and clipboard members in
/// LiveEventTests, valid while the handler runs, "too late" otherwise.
/// </summary>
public class LiveEventPositionTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private FakeDomHost.FakeNode Mount(Content listener)
    {
        App.Mount(new Lambda(() => Div(Attr("id", "target"), listener)), "#app");
        return Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "target")!;
    }

    public override void Dispose()
    {
        DomEvent.ThrowWhenStale = false;
        base.Dispose();
    }

    [Fact]
    public void Members_read_what_the_event_holds()
    {
        Dom.LiveNumbers[EventNumbers.TargetScroll] = new double[] { 5, 100, 40, 300, 30, 60 }; // left, top, …: ScrollPosition's order
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 10.5, 20 };
        Dom.LiveNumbers[EventNumbers.Page] = new[] { 110.5, 520.25 };
        Dom.LiveNumbers[EventNumbers.Wheel] = new double[] { 1, 42, 1 };
        Dom.LiveNumbers[EventNumbers.Touches] = new[] { 7, 1, 2, 3, 4.5, 8, 10, 20, 30, 40 };
        Dom.LiveNumbers[EventNumbers.ChangedTouches] = new[] { 8, 10, 20, 30, 40.0 };
        ScrollPosition scroll = default;
        ScrollPosition? sent = null;
        IReadOnlyList<TouchPoint> touches = Array.Empty<TouchPoint>(), changed = Array.Empty<TouchPoint>();
        (double, double) offset = default, page = default;
        (double, double, int) wheel = default;
        var div = Mount(On("x", e =>
        {
            scroll = e.TargetScroll;
            sent = e.Scroll;
            offset = e.Offset;
            page = e.Page;
            wheel = e.WheelDelta;
            touches = e.Touches;
            changed = e.ChangedTouches;
        }));

        Fire(div, "x");

        Assert.Equal((100.0, 5.0, 300.0, 40.0, 60.0, 30.0), (scroll.Top, scroll.Left, scroll.ScrollHeight, scroll.ScrollWidth, scroll.ClientHeight, scroll.ClientWidth));
        Assert.Equal(140, scroll.Remaining); // scrollHeight 300 - clientHeight 60 - scrollTop 100
        Assert.Null(sent); // a live read: the listener has no ListenerFlags.ScrollPosition, so nothing came with the event
        Assert.Equal((10.5, 20.0), offset);
        Assert.Equal((110.5, 520.25), page);
        Assert.Equal((1.0, 42.0, 1), wheel);
        Assert.Equal(2, touches.Count);
        Assert.Equal((7, 1.0, 2.0, 3.0, 4.5), (touches[0].Identifier, touches[0].ClientX, touches[0].ClientY, touches[0].PageX, touches[0].PageY));
        Assert.Equal(8, touches[1].Identifier);
        Assert.Equal(8, Assert.Single(changed).Identifier);
    }

    [Fact]
    public void A_copy_kept_past_the_handler_is_too_late()
    {
        DomEvent kept = default;
        var div = Mount(OnClick(e => kept = e));
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 1.0, 2.0 };
        Dom.LiveNumbers[EventNumbers.Trusted] = new[] { 1.0 };
        Dom.LiveNumbers[EventNumbers.CapsLock] = new[] { 1.0 };
        Dom.LiveCode = "KeyA";

        Fire(div, "click");

        // Every member, so each one's "too late" path is exercised.
        Assert.Equal(default, kept.TargetScroll);
        Assert.Equal((0.0, 0.0), kept.Offset);
        Assert.Equal((0.0, 0.0), kept.Page);
        Assert.Equal((0.0, 0.0, 0), kept.WheelDelta);
        Assert.Empty(kept.Touches);
        Assert.Empty(kept.ChangedTouches);
        Assert.Empty(kept.Code);
        Assert.False(kept.IsTrusted);
        Assert.False(kept.CapsLock);
    }

    [Fact]
    public void With_the_debug_switch_a_late_read_throws()
    {
        DomEvent kept = default;
        var div = Mount(OnClick(e => kept = e));
        Fire(div, "click");
        DomEvent.ThrowWhenStale = true;

        var error = Assert.Throws<InvalidOperationException>(() => kept.TargetScroll);
        Assert.Contains("TargetScroll", error.Message);

        // Every member, by its own name, so the message says which read was too late.
        foreach (var (name, read) in new (string, Func<object>)[]
        {
            ("Offset", () => kept.Offset), ("Page", () => kept.Page), ("WheelDelta", () => kept.WheelDelta),
            ("Touches", () => kept.Touches), ("ChangedTouches", () => kept.ChangedTouches), ("Code", () => kept.Code),
            ("IsTrusted", () => kept.IsTrusted), ("CapsLock", () => kept.CapsLock),
        })
        {
            Assert.Contains("DomEvent." + name + " was", Assert.Throws<InvalidOperationException>(read).Message);
        }
    }

    [Fact]
    public void An_event_built_in_code_never_throws_and_has_no_live_data()
    {
        DomEvent.ThrowWhenStale = true;
        var e = new DomEvent("click");

        Assert.Empty(e.Touches);
        Assert.Empty(e.Code);
        Assert.False(e.IsTrusted);
        Assert.Equal(default, e.TargetScroll);
    }

    [Theory]
    [InlineData("pen")]
    [InlineData("touch")]
    [InlineData("mouse")]
    public void Pointer_events_of_every_pointer_type_read_live_coordinates(string pointerType)
    {
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 3.25, 4.5 };
        Dom.LiveNumbers[EventNumbers.Page] = new[] { 103.25, 504.5 };
        (string, (double, double), (double, double), bool) seen = default; // values: their text depends on the culture
        var div = Mount(On("pointerdown", e => seen = (e.PointerType, e.Offset, e.Page, e.PreventDefault())));

        Fire(div, new DomEvent("pointerdown") { PointerType = pointerType });

        Assert.Equal((pointerType, (3.25, 4.5), (103.25, 504.5), true), seen);
    }

    [Fact]
    public void Code_reads_the_physical_key()
    {
        Dom.LiveCode = "KeyA";
        var seen = "";
        var div = Mount(On("keydown", e => seen = e.Key + "/" + e.Code));

        Fire(div, new DomEvent("keydown", key: "\u0444")); // the Cyrillic letter on the A key

        Assert.Equal("\u0444/KeyA", seen);
        Assert.Empty(new DomEvent("keydown").Code);
    }

    [Fact]
    public void A_live_event_without_the_data_answers_empty()
    {
        // A click has no scroll target numbers, wheel or touches: the host returns nothing.
        var seen = "";
        var div = Mount(OnClick(e => seen = string.Join("|",
            e.TargetScroll.ScrollHeight, e.Offset, e.Page, e.WheelDelta, e.Touches.Count, e.ChangedTouches.Count, e.Code, e.IsTrusted)));
        DomEvent.ThrowWhenStale = true; // a live event with no data is not "too late"

        Fire(div, "click");

        Assert.Equal("0|(0, 0)|(0, 0)|(0, 0, 0)|0|0||False", seen);
    }

    [Fact]
    public void IsTrusted_reads_the_live_event()
    {
        var seen = new List<bool>();
        var div = Mount(OnClick(e => seen.Add(e.IsTrusted)));

        Dom.LiveNumbers[EventNumbers.Trusted] = new[] { 1.0 };
        Fire(div, "click");
        Dom.LiveNumbers[EventNumbers.Trusted] = new[] { 0.0 };
        Fire(div, "click");

        Assert.Equal(new[] { true, false }, seen);
        Assert.False(new DomEvent("click").IsTrusted);
    }

    [Fact]
    public void CapsLock_reads_the_live_event()
    {
        var seen = new List<bool>();
        var div = Mount(On("keydown", e => seen.Add(e.CapsLock)));

        Fire(div, "keydown"); // the host has no such number, as for an event without modifier state
        Dom.LiveNumbers[EventNumbers.CapsLock] = new[] { 1.0 };
        Fire(div, "keydown");
        Dom.LiveNumbers[EventNumbers.CapsLock] = new[] { 0.0 };
        Fire(div, "keydown");

        Assert.Equal(new[] { false, true, false }, seen);
    }

    [Fact]
    public void CapsLock_of_an_event_built_in_code_is_its_given_value()
    {
        var on = new DomEvent("keydown", key: "A") { CapsLock = true, Code = "KeyA" };

        Assert.True(on.CapsLock);
        Assert.False((on with { CapsLock = false }).CapsLock);
        Assert.Equal("KeyA", on.Code);
        Assert.False(new DomEvent("keydown", modifiers: EventModifiers.Shift).CapsLock);
        Assert.False(DomEvent.Decode("keydown", on.Encode()).CapsLock); // not on the wire
    }

    [Fact]
    public void An_event_built_in_code_answers_with_its_given_values()
    {
        var e = new DomEvent("paste")
        {
            ClipboardText = "hello world",
            Code = "KeyV",
            IsTrusted = true,
            TargetScroll = new ScrollPosition(1, 10, 2, 100, 3, 40),
            Offset = (1.5, 2),
            Page = (3, 4.25),
            WheelDelta = (0, 3, 1),
            Touches = new[] { new TouchPoint(4, 1, 2, 3, 4) },
            ChangedTouches = new[] { new TouchPoint(5, 6, 7, 8, 9) },
            Files = Array.Empty<BrowserFile>(),
        };

        Assert.Equal("hello world", e.ClipboardText); // given numbers and texts share the side object
        Assert.Equal("KeyV", e.Code);
        Assert.True(e.IsTrusted);
        Assert.Equal(new ScrollPosition(1, 10, 2, 100, 3, 40), e.TargetScroll);
        Assert.Equal(50, e.TargetScroll.Remaining);
        Assert.Equal((1.5, 2.0), e.Offset);
        Assert.Equal((3.0, 4.25), e.Page);
        Assert.Equal((0.0, 3.0, 1), e.WheelDelta);
        Assert.Equal(4, Assert.Single(e.Touches).Identifier);
        Assert.Equal(9, Assert.Single(e.ChangedTouches).PageY);
        Assert.Empty(e.Files);
    }

    [Fact]
    public void Missing_or_null_given_values_answer_empty()
    {
        var nulls = new DomEvent("x") { Code = null!, Touches = null!, ChangedTouches = null!, IsTrusted = false };
        Assert.Empty(nulls.Code);
        Assert.Empty(nulls.Touches);
        Assert.Empty(nulls.ChangedTouches);
        Assert.False(nulls.IsTrusted);

        // Given values without the kind asked for.
        var textOnly = new DomEvent("paste") { ClipboardText = "x" };
        Assert.Empty(textOnly.Code);
        Assert.Equal((0.0, 0.0), textOnly.Offset);
        Assert.Empty(textOnly.Touches);
        var filesOnly = new DomEvent("drop") { Files = Array.Empty<BrowserFile>() };
        Assert.Equal(default, filesOnly.TargetScroll);
        Assert.Empty(filesOnly.Code);
    }

    [Fact]
    public void A_copy_with_other_given_values_leaves_the_original_alone()
    {
        var original = new DomEvent("keydown") { Code = "KeyA", Offset = (1, 2) };
        var copy = original with { Code = "KeyB", Offset = (3, 4) };

        Assert.Equal("KeyA", original.Code);
        Assert.Equal((1.0, 2.0), original.Offset);
        Assert.Equal("KeyB", copy.Code);
        Assert.Equal((3.0, 4.0), copy.Offset);
    }

    [Fact]
    public void Given_values_are_not_sent_on_the_wire()
    {
        var back = DomEvent.Decode("keydown", new DomEvent("keydown") { Code = "KeyA", IsTrusted = true, Page = (1, 2) }.Encode());

        Assert.Empty(back.Code);
        Assert.False(back.IsTrusted);
        Assert.Equal((0.0, 0.0), back.Page);
    }

    [Fact]
    public void Given_values_survive_the_other_init_setters_in_any_order()
    {
        // IsComposing, Values, Files and Scroll each build new input data, which must carry the given values along.
        var at = new ScrollPosition(1, 2, 3, 4, 5, 6);
        var e = new DomEvent("wheel")
        {
            Code = "KeyA",
            WheelDelta = (0, 3, 1),
            Scroll = new ScrollPosition(9, 9, 9, 9, 9, 9),
            IsComposing = true,
            Values = new[] { "x" },
            NewState = "open",
            Files = Array.Empty<BrowserFile>(),
            TargetScroll = at,
            ClipboardText = "a",
        };

        Assert.Equal("KeyA", e.Code);
        Assert.Equal((0.0, 3.0, 1), e.WheelDelta);
        Assert.Equal(at, e.TargetScroll); // apart from Scroll, which came with the event
        Assert.Equal(9, e.Scroll!.Value.Top);
        Assert.True(e.IsComposing);
        Assert.Equal(new[] { "x" }, e.Values);
        Assert.Equal("open", e.NewState);
        Assert.Equal("a", e.ClipboardText);
    }

    [Fact]
    public void A_listener_with_the_ScrollPosition_flag_reads_both_positions()
    {
        // A wheel that bubbles from a child: the target's own position, and the listener's, sent with the event.
        Dom.LiveNumbers[EventNumbers.TargetScroll] = new double[] { 0, 7, 10, 20, 10, 20 };
        ScrollPosition target = default;
        ScrollPosition? listener = null;
        DomEvent kept = default;
        var div = Mount(On("wheel", e =>
        {
            kept = e;
            target = e.TargetScroll;
            listener = e.Scroll;
        }, ListenerFlags.ScrollPosition));

        Fire(div, new DomEvent("wheel") { Scroll = new ScrollPosition(0, 40, 100, 900, 100, 300) });

        Assert.Equal(new ScrollPosition(0, 7, 10, 20, 10, 20), target);
        Assert.Equal(40, listener!.Value.Top);

        // What came with the event outlives the handler; the live read doesn't.
        Assert.Equal(40, kept.Scroll!.Value.Top);
        Assert.Equal(default, kept.TargetScroll);
    }

    [Fact]
    public void A_copy_used_in_a_later_events_handler_reads_nothing_of_that_event()
    {
        DomEvent? kept = null;
        var seen = "";
        var div = Mount(On("pointermove", e =>
        {
            if (kept is { } old)
            {
                seen = $"{old.Offset} {old.Code}|{e.Offset} {e.Code}";
            }

            kept = e;
        }));
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 1.0, 2.0 };
        Dom.LiveCode = "KeyA";

        Fire(div, "pointermove");
        Fire(div, "pointermove");

        Assert.Equal("(0, 0) |(1, 2) KeyA", seen);
    }

    [Fact]
    public void A_handler_re_entered_by_its_own_event_reads_live_at_each_level()
    {
        var depth = 0;
        var seen = new List<double>();
        DomEvent outer = default;
        FakeDomHost.FakeNode? div = null;
        div = Mount(OnClick(e =>
        {
            var level = ++depth;
            if (level == 1)
            {
                outer = e;
                Dom.LiveNumbers[EventNumbers.Offset] = new[] { 2.0, 0 };
                Fire(div!, "click");
                Dom.LiveNumbers[EventNumbers.Offset] = new[] { 1.0, 0 }; // the browser's outer event is current again
            }
            else
            {
                seen.Add(outer.Offset.X); // the outer event must not answer with the inner one's data
            }

            seen.Add(e.Offset.X);
        }));

        Fire(div, "click");

        Assert.Equal(new[] { 0.0, 2, 1 }, seen);
    }

    [Fact]
    public async Task A_read_after_an_await_is_too_late()
    {
        var gate = new TaskCompletionSource();
        Task<ScrollPosition>? later = null;
        async Task<ScrollPosition> ReadAfter(DomEvent e)
        {
            await gate.Task;
            return e.TargetScroll;
        }

        Dom.LiveNumbers[EventNumbers.TargetScroll] = new double[] { 1, 2, 3, 4, 5, 6 };
        var div = Mount(On("scroll", e => later = ReadAfter(e)));

        Fire(div, "scroll");
        gate.SetResult();

        Assert.Equal(default, await later!);
    }

    [Fact]
    public void Under_a_host_without_event_data_the_members_are_empty_without_throwing()
    {
        var seen = "";
        var div = Mount(OnClick(e => seen = string.Join("|",
            e.TargetScroll.ScrollHeight, e.Offset, e.Page, e.WheelDelta, e.Touches.Count, e.ChangedTouches.Count, e.Code, e.IsTrusted)));
        var handler = Dom.HandlerFor(div, "click");
        Renderer.Initialize(new PlainHost());
        DomEvent.ThrowWhenStale = true; // a host that can't answer is not a mistake in the handler

        Renderer.Dispatch(handler, new DomEvent("click").Encode());

        Assert.Equal("0|(0, 0)|(0, 0)|(0, 0, 0)|0|0||False", seen);
    }

    [Fact]
    public void TestRenderer_scrolls_give_TargetScroll_to_every_listener()
    {
        var seen = new List<string>();
        using var r = NetWasm.UI.Testing.TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", e => seen.Add($"window {e.TargetScroll.Top} {e.TargetScroll.Remaining}"));
            return Div(
                Id("box"),
                On("scroll", e => seen.Add($"box {e.TargetScroll.Left} {e.TargetScroll.Top} {e.TargetScroll.Remaining} {e.Scroll is null}")),
                OnClick(e => seen.Add($"click {e.TargetScroll.Top}")));
        }));
        var box = r.Find("#box");
        r.SetRect(box, new Rect(0, 0, 300, 400));

        r.Scroll(box, 20, 250, scrollHeight: 1000);
        r.ScrollWindow(0, 500, clientHeight: 700, scrollHeight: 4000);
        r.Click(box); // not a scroll: there's no layout to read a position from

        Assert.Equal(new[] { "box 20 250 350 True", "window 500 2800", "click 0" }, seen);
    }

    [Fact]
    public void A_scroll_inside_a_scrolls_handler_leaves_the_outer_position()
    {
        var seen = new List<double>();
        NetWasm.UI.Testing.TestRenderer? r = null;
        using var rendered = NetWasm.UI.Testing.TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", e => seen.Add(e.TargetScroll.Top));
            return Div(Id("box"), On("scroll", e =>
            {
                r!.ScrollWindow(0, 7, clientHeight: 700);
                seen.Add(e.TargetScroll.Top);
            }));
        }));
        r = rendered;

        r.Scroll(r.Find("#box"), 0, 250);

        Assert.Equal(new[] { 7.0, 250 }, seen);
    }

    // A host that renders but has no IEventDataHost, like the prerenderer or a server render.
    private sealed class PlainHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }
}
