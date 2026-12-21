using NetWasm.UI.Dom;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// DomEvent members that read or act on the live browser event through IEventHost: valid while the
/// handler runs, "too late" otherwise (and a throw when the Debug-build switch is on).
/// </summary>
public class LiveEventTests : RendererTest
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
    public void PreventDefault_in_the_handler_cancels_the_event()
    {
        var result = false;
        var div = Mount(OnClick(e => result = e.PreventDefault()));

        Fire(div, "click");

        Assert.True(result);
        Assert.Equal(1, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void PreventDefault_on_an_event_that_cannot_be_cancelled_returns_false()
    {
        var result = true;
        var div = Mount(OnClick(e => result = e.PreventDefault()));
        Dom.LiveCancelable = false;

        Fire(div, "click");

        Assert.False(result);
        Assert.Equal(0, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void Members_read_what_the_event_holds()
    {
        Dom.LiveStrings[EventStrings.DataTransfer] = new[] { "application/x-row", "text/plain" };
        Dom.LiveText[EventStrings.DataTransfer] = "row 7";
        Dom.LiveStrings[EventStrings.Clipboard] = new[] { "text/plain" };
        Dom.LiveText[EventStrings.Clipboard] = "pasted";
        Dom.LiveNumbers[EventNumbers.TargetScroll] = new double[] { 100, 5, 40, 300, 30, 60 };
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 10.5, 20 };
        Dom.LiveNumbers[EventNumbers.Page] = new[] { 110.5, 520.25 };
        Dom.LiveNumbers[EventNumbers.Wheel] = new double[] { 1, 42, 1 };
        Dom.LiveNumbers[EventNumbers.Touches] = new[] { 7, 1, 2, 3, 4.5, 8, 10, 20, 30, 40 };
        Dom.LiveNumbers[EventNumbers.ChangedTouches] = new[] { 8, 10, 20, 30, 40.0 };
        DomEvent seen = default;
        ScrollInfo scroll = default;
        IReadOnlyList<TouchPoint> touches = Array.Empty<TouchPoint>(), changed = Array.Empty<TouchPoint>();
        string dragText = "", clipText = "";
        IReadOnlyList<string> dragTypes = Array.Empty<string>(), clipTypes = Array.Empty<string>();
        (double, double) offset = default, page = default;
        (double, double, int) wheel = default;
        var div = Mount(On("x", e =>
        {
            seen = e;
            dragTypes = e.DataTransferTypes;
            dragText = e.DataTransferText;
            clipTypes = e.ClipboardTypes;
            clipText = e.ClipboardText;
            scroll = e.TargetScroll;
            offset = e.Offset;
            page = e.Page;
            wheel = e.WheelDelta;
            touches = e.Touches;
            changed = e.ChangedTouches;
        }));

        Fire(div, "x");

        Assert.Equal(new[] { "application/x-row", "text/plain" }, dragTypes);
        Assert.Equal("row 7", dragText);
        Assert.Equal(new[] { "text/plain" }, clipTypes);
        Assert.Equal("pasted", clipText);
        Assert.Equal((100.0, 5.0, 40.0, 300.0, 30.0, 60.0), (scroll.Top, scroll.Left, scroll.Width, scroll.Height, scroll.ClientWidth, scroll.ClientHeight));
        Assert.Equal(140, scroll.Remaining); // scrollHeight 300 - clientHeight 60 - scrollTop 100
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
        Dom.LiveStrings[EventStrings.DataTransfer] = new[] { "text/plain" };
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 1.0, 2.0 };

        Fire(div, "click");

        // Every member, so each one's "too late" path is exercised.
        Assert.False(kept.PreventDefault());
        Assert.Empty(kept.DataTransferTypes);
        Assert.Empty(kept.DataTransferText);
        Assert.Empty(kept.ClipboardTypes);
        Assert.Empty(kept.ClipboardText);
        Assert.Equal(default, kept.TargetScroll);
        Assert.Equal((0.0, 0.0), kept.Offset);
        Assert.Equal((0.0, 0.0), kept.Page);
        Assert.Equal((0.0, 0.0, 0), kept.WheelDelta);
        Assert.Empty(kept.Touches);
        Assert.Empty(kept.ChangedTouches);
        Assert.Empty(kept.Code);
        Assert.False(kept.IsTrusted);
        Assert.Empty(kept.ReadClipboardText(5));
        Assert.Empty(kept.ReadDataTransferText(5));
        Assert.Equal(0, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void A_copy_used_in_a_later_event_s_handler_is_too_late()
    {
        DomEvent kept = default;
        var keptResult = true;
        var first = true;
        var div = Mount(OnClick(e =>
        {
            if (first)
            {
                kept = e;
                first = false;
                return;
            }

            // The later event is live, but the kept one belongs to an earlier dispatch: it must not answer for it.
            keptResult = kept.PreventDefault();
        }));

        Fire(div, "click");
        Fire(div, "click");

        Assert.False(keptResult);
        Assert.Equal(0, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void With_the_debug_switch_a_late_call_throws()
    {
        DomEvent kept = default;
        var div = Mount(OnClick(e => kept = e));
        Fire(div, "click");
        DomEvent.ThrowWhenStale = true;

        var error = Assert.Throws<InvalidOperationException>(() => kept.PreventDefault());
        Assert.Contains("PreventDefault", error.Message);
        Assert.Throws<InvalidOperationException>(() => kept.TargetScroll);
    }

    [Fact]
    public void An_event_built_in_code_never_throws_and_has_no_live_data()
    {
        DomEvent.ThrowWhenStale = true;
        var e = new DomEvent("click");

        Assert.False(e.PreventDefault());
        Assert.Empty(e.ClipboardText);
        Assert.Empty(e.Touches);
    }

    [Fact]
    public void A_nested_dispatch_leaves_the_outer_event_live()
    {
        var outerResult = false;
        var innerResult = false;
        App.Mount(new Lambda(() => Div(
            Div(Attr("id", "outer"), OnClick(e =>
            {
                // A handler can cause another dispatch before it returns (focus() fires focus events synchronously).
                Fire(Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "inner")!, "focus");
                outerResult = e.PreventDefault();
            })),
            Div(Attr("id", "inner"), On("focus", e => innerResult = e.PreventDefault())))), "#app");

        Fire(Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "outer")!, "click");

        Assert.True(innerResult);
        Assert.True(outerResult);
        Assert.Equal(2, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void Under_a_host_without_live_events_the_members_are_too_late_without_throwing()
    {
        DomEvent seen = default;
        var result = true;
        var div = Mount(OnClick(e =>
        {
            seen = e;
            result = e.PreventDefault();
        }));
        var handler = Dom.HandlerFor(div, "click");
        Renderer.Initialize(new PlainHost());
        DomEvent.ThrowWhenStale = true;

        Renderer.Dispatch(handler, new DomEvent("click").Encode());

        Assert.False(result);
        Assert.Equal("click", seen.Type);
    }

    [Fact]
    public void Flags_survive_encode_decode_and_with()
    {
        var e = new DomEvent("keydown", key: "a", isChecked: true, modifiers: EventModifiers.Ctrl | EventModifiers.Meta, repeat: true)
        {
            Inside = true,
        };
        var back = DomEvent.Decode("keydown", e.Encode());

        Assert.True(back.Checked);
        Assert.True(back.Repeat);
        Assert.True(back.Inside);
        Assert.False(back.RelatedInside);
        Assert.Equal(EventModifiers.Ctrl | EventModifiers.Meta, back.Modifiers);
        Assert.False((e with { Inside = false }).Inside);
        Assert.True((e with { RelatedInside = true }).RelatedInside);
        Assert.True((e with { RelatedInside = true }).Inside);
    }

    private FakeDomHost.FakeNode ById(string id) =>
        Dom.Query("div", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    [Fact]
    public void A_template_row_listener_gets_the_live_event()
    {
        var view = new NetWasm.UI.Tests.Templates.LiveRows();
        App.Mount(view, "#app");
        Update(() => view.Entries.Value = new[] { new NetWasm.UI.Tests.Templates.LiveRows.Entry(1, "a"), new(2, "b") });
        var links = Dom.QueryAll("a", n => n.Attributes.GetValueOrDefault("class") == "drop");
        Dom.LiveStrings[EventStrings.DataTransfer] = new[] { "application/x-row" };

        Fire(links[1], new DomEvent("dragover"));
        Dom.LiveStrings[EventStrings.DataTransfer] = new[] { "text/plain" };
        Fire(links[0], new DomEvent("dragover"));

        Assert.Equal(new[] { "b:True", "a:False" }, view.Seen);
        Assert.Equal(1, Dom.PreventDefaultCalls);
        Assert.False(view.Kept.PreventDefault()); // the row's copy is stale once its handler returned
    }

    [Theory]
    [InlineData("pen")]
    [InlineData("touch")]
    [InlineData("mouse")]
    public void Pointer_events_of_every_pointer_type_read_live_coordinates(string pointerType)
    {
        Dom.LiveNumbers[EventNumbers.Offset] = new[] { 3.25, 4.5 };
        Dom.LiveNumbers[EventNumbers.Page] = new[] { 103.25, 504.5 };
        var seen = "";
        var div = Mount(On("pointerdown", e => seen = $"{e.PointerType} {e.Offset} {e.Page} {e.PreventDefault()}"));

        Fire(div, new DomEvent("pointerdown") { PointerType = pointerType });

        Assert.Equal($"{pointerType} (3.25, 4.5) (103.25, 504.5) True", seen);
    }

    [Fact]
    public void Code_reads_the_physical_key()
    {
        Dom.LiveText[EventStrings.Code] = "KeyA";
        var seen = "";
        var div = Mount(On("keydown", e => seen = e.Key + "/" + e.Code));

        Fire(div, new DomEvent("keydown", key: "\u0444")); // the Cyrillic letter on the A key

        Assert.Equal("\u0444/KeyA", seen);
        Assert.Empty(new DomEvent("keydown").Code);
    }

    [Fact]
    public void A_live_event_without_the_data_answers_empty()
    {
        // A click has no dataTransfer, clipboardData, scroll target numbers, wheel or touches: the host returns nothing.
        var seen = "";
        var div = Mount(OnClick(e => seen = string.Join("|",
            e.DataTransferTypes.Count, e.DataTransferText, e.ClipboardTypes.Count, e.ClipboardText,
            e.TargetScroll.Height, e.Offset, e.Page, e.WheelDelta, e.Touches.Count, e.ChangedTouches.Count)));
        DomEvent.ThrowWhenStale = true; // a live event with no data is not "too late"

        Fire(div, "click");

        Assert.Equal("0||0||0|(0, 0)|(0, 0)|(0, 0, 0)|0|0", seen);
    }

    [Fact]
    public void A_handler_that_throws_still_ends_its_dispatch()
    {
        DomEvent kept = default;
        var div = Mount(OnClick(e =>
        {
            kept = e;
            throw new InvalidOperationException("handler failed");
        }));

        try
        {
            Fire(div, "click");
        }
        catch (InvalidOperationException)
        {
            // Without an error boundary the error may reach the caller; either way the dispatch must end.
        }

        Assert.Equal(0, Renderer.ActiveDispatch);
        Assert.False(kept.PreventDefault());
    }

    [Fact]
    public void A_handler_whose_component_goes_away_can_still_cancel_its_own_event()
    {
        // The browser event is still being dispatched after the handler removes its own element, so cancelling it
        // is still meaningful (a "close" button that also stops the form from submitting).
        var show = new NetWasm.UI.Reactive.Signal<bool>(true);
        var result = false;
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(Attr("id", "gone"), OnClick(e =>
        {
            show.Value = false;
            result = e.PreventDefault();
        }))))), "#app");
        var div = ById("gone");
        var handler = Dom.HandlerFor(div, "click");

        Renderer.Dispatch(handler, new DomEvent("click").Encode());
        Assert.True(result);
        Assert.Null(Dom.Query("div", n => n.Attributes.TryGetValue("id", out var v) && v == "gone"));

        // A later event for the removed listener reaches no handler.
        result = false;
        Renderer.Dispatch(handler, new DomEvent("click").Encode());
        Assert.False(result);
        Assert.Equal(1, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void A_handler_re_entered_by_its_own_event_keeps_each_level_live()
    {
        var depth = 0;
        var results = new List<bool>();
        FakeDomHost.FakeNode? div = null;
        div = Mount(OnClick(e =>
        {
            if (++depth < 3)
            {
                Fire(div!, "click"); // bounded: three levels
            }

            results.Add(e.PreventDefault());
        }));

        Fire(div, "click");

        Assert.Equal(new[] { true, true, true }, results);
        Assert.Equal(0, Renderer.ActiveDispatch);
    }

    [Fact]
    public void The_dispatch_number_wraps_without_reaching_zero()
    {
        // 0 means "no live event", so the counter must skip it when it wraps after int.MaxValue dispatches.
        RenderState.Current.Renderer.NextDispatch = int.MaxValue - 1;
        DomEvent last = default;
        var results = new List<bool>();
        var div = Mount(OnClick(e =>
        {
            last = e;
            results.Add(e.PreventDefault());
        }));

        Fire(div, "click"); // int.MaxValue
        var atMax = last;
        Fire(div, "click"); // wraps to 1

        Assert.Equal(new[] { true, true }, results);
        Assert.Equal(1, RenderState.Current.Renderer.NextDispatch);
        Assert.False(atMax.PreventDefault());
    }

    private static void Update(Action change)
    {
        change();
        NetWasm.UI.Reactive.Scheduler.Flush();
    }

    [Fact]
    public void An_event_built_in_code_answers_with_its_given_values()
    {
        var e = new DomEvent("paste")
        {
            ClipboardTypes = new[] { "text/plain" },
            ClipboardText = "hello world",
            DataTransferTypes = new[] { "application/x-row" },
            DataTransferText = "row 3",
            Code = "KeyV",
            IsTrusted = true,
            TargetScroll = new ScrollInfo(10, 0, 0, 100, 0, 40),
            Offset = (1.5, 2),
            Page = (3, 4.25),
            WheelDelta = (0, 3, 1),
            Touches = new[] { new TouchPoint(4, 1, 2, 3, 4) },
            ChangedTouches = new[] { new TouchPoint(5, 6, 7, 8, 9) },
            Files = Array.Empty<BrowserFile>(),
        };

        Assert.Equal(new[] { "text/plain" }, e.ClipboardTypes);
        Assert.Equal("hello world", e.ClipboardText);
        Assert.Equal("hello", e.ReadClipboardText(5));
        Assert.Equal(new[] { "application/x-row" }, e.DataTransferTypes);
        Assert.Equal("row", e.ReadDataTransferText(3));
        Assert.Equal("row 3", e.ReadDataTransferText(50));
        Assert.Equal("KeyV", e.Code);
        Assert.True(e.IsTrusted);
        Assert.Equal(50, e.TargetScroll.Remaining);
        Assert.Equal((1.5, 2.0), e.Offset);
        Assert.Equal((3.0, 4.25), e.Page);
        Assert.Equal((0.0, 3.0, 1), e.WheelDelta);
        Assert.Equal(4, Assert.Single(e.Touches).Identifier);
        Assert.Equal(9, Assert.Single(e.ChangedTouches).PageY);
        Assert.Empty(e.Files); // given values share the side object with Files without losing either
        Assert.False(e.PreventDefault()); // nothing to cancel: there's no browser event
    }

    [Fact]
    public void Missing_or_null_given_values_answer_empty()
    {
        // Null given values count as empty, not as an error.
        var nulls = new DomEvent("x")
        {
            ClipboardText = null!,
            DataTransferText = null!,
            Code = null!,
            DataTransferTypes = null!,
            Touches = null!,
            IsTrusted = false,
        };
        Assert.Empty(nulls.ClipboardText);
        Assert.Empty(nulls.DataTransferText);
        Assert.Empty(nulls.Code);
        Assert.Empty(nulls.DataTransferTypes);
        Assert.Empty(nulls.Touches);
        Assert.False(nulls.IsTrusted);

        // Input data without given values (files only), and given values without the kind asked for.
        var filesOnly = new DomEvent("drop") { Files = Array.Empty<BrowserFile>() };
        Assert.Empty(filesOnly.ClipboardText);
        Assert.Empty(filesOnly.DataTransferTypes);
        Assert.Empty(filesOnly.Touches);
        var textOnly = new DomEvent("paste") { ClipboardText = "x" };
        Assert.Empty(textOnly.ClipboardTypes);
        Assert.Empty(textOnly.Code);
        Assert.Equal((0.0, 0.0), textOnly.Offset);

        // A given value added to input data that has none yet (files first).
        var both = new DomEvent("drop") { Files = Array.Empty<BrowserFile>(), DataTransferText = "row" };
        Assert.Equal("row", both.DataTransferText);
        Assert.Empty(both.Files);
    }

    [Fact]
    public void A_copy_with_other_given_values_leaves_the_original_alone()
    {
        var original = new DomEvent("paste") { ClipboardText = "a", NewState = "open" };
        var copy = original with { ClipboardText = "b", Code = "KeyB" };

        Assert.Equal("a", original.ClipboardText);
        Assert.Empty(original.Code);
        Assert.Equal("b", copy.ClipboardText);
        Assert.Equal("KeyB", copy.Code);
        Assert.Equal("open", copy.NewState);
    }

    [Fact]
    public void Given_values_are_not_sent_on_the_wire()
    {
        // Encode is the browser's payload, which has no live data: a decoded copy has none of the given values.
        var back = DomEvent.Decode("paste", new DomEvent("paste") { ClipboardText = "x", IsTrusted = true }.Encode());

        Assert.Empty(back.ClipboardText);
        Assert.False(back.IsTrusted);
    }

    [Fact]
    public void Capped_reads_cut_the_live_text_before_it_crosses()
    {
        Dom.LiveText[EventStrings.Clipboard] = "0123456789";
        Dom.LiveText[EventStrings.DataTransfer] = "abc";
        var seen = "";
        var div = Mount(On("paste", e => seen = e.ReadClipboardText(4) + "|" + e.ReadClipboardText(0) + "|" + e.ReadDataTransferText(10)));

        Fire(div, "paste");

        Assert.Equal("0123||abc", seen);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DomEvent("paste").ReadClipboardText(-1));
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

    // A host that renders but has no IEventHost, like the prerenderer or a server render.
    private sealed class PlainHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }
}
