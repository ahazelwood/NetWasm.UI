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
        string dragText = "", clipText = "";
        IReadOnlyList<string> dragTypes = Array.Empty<string>(), clipTypes = Array.Empty<string>();
        var div = Mount(On("x", e =>
        {
            dragTypes = e.DataTransferTypes;
            dragText = e.DataTransferText;
            clipTypes = e.ClipboardTypes;
            clipText = e.ClipboardText;
        }));

        Fire(div, "x");

        Assert.Equal(new[] { "application/x-row", "text/plain" }, dragTypes);
        Assert.Equal("row 7", dragText);
        Assert.Equal(new[] { "text/plain" }, clipTypes);
        Assert.Equal("pasted", clipText);
    }

    [Fact]
    public void A_copy_kept_past_the_handler_is_too_late()
    {
        DomEvent kept = default;
        var div = Mount(OnClick(e => kept = e));
        Dom.LiveStrings[EventStrings.DataTransfer] = new[] { "text/plain" };
        Dom.LiveText[EventStrings.Clipboard] = "pasted";

        Fire(div, "click");

        // Every member, so each one's "too late" path is exercised.
        Assert.False(kept.PreventDefault());
        Assert.Empty(kept.DataTransferTypes);
        Assert.Empty(kept.DataTransferText);
        Assert.Empty(kept.ClipboardTypes);
        Assert.Empty(kept.ClipboardText);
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

        // Stale during event 2's handler (a live dispatch with another number) and after it (none running): a
        // check that only compared numbers could go wrong in either if numbers were reused.
        Assert.False(keptResult);
        Assert.False(kept.PreventDefault());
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
        Assert.Throws<InvalidOperationException>(() => kept.ClipboardText);
    }

    // The usual way a copy outlives its handler: the handler awaits, and the rest of it runs after the dispatch ended.
    private static async Task<bool> PreventDefaultAfter(Task gate, DomEvent e)
    {
        await gate;
        return e.PreventDefault();
    }

    [Fact]
    public async Task PreventDefault_after_an_await_returns_false()
    {
        var gate = new TaskCompletionSource();
        Task<bool>? later = null;
        var div = Mount(OnClick(e => later = PreventDefaultAfter(gate.Task, e)));

        Fire(div, "click");
        gate.SetResult();

        Assert.False(await later!);
        Assert.Equal(0, Dom.PreventDefaultCalls);
    }

    [Fact]
    public async Task With_the_debug_switch_PreventDefault_after_an_await_throws()
    {
        var gate = new TaskCompletionSource();
        Task<bool>? later = null;
        var div = Mount(OnClick(e => later = PreventDefaultAfter(gate.Task, e)));
        DomEvent.ThrowWhenStale = true;

        Fire(div, "click");
        gate.SetResult();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => later!);
        Assert.Contains("after an await", error.Message);
        Assert.Equal(0, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void An_event_built_in_code_never_throws_and_has_no_live_data()
    {
        DomEvent.ThrowWhenStale = true;
        var e = new DomEvent("click");

        Assert.False(e.PreventDefault());
        Assert.Empty(e.ClipboardText);
        Assert.Empty(e.DataTransferTypes);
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

    [Fact]
    public void A_live_event_without_the_data_answers_empty()
    {
        // A click has no dataTransfer or clipboardData: the host returns nothing.
        var seen = "";
        var div = Mount(OnClick(e => seen = string.Join("|",
            e.DataTransferTypes.Count, e.DataTransferText, e.ClipboardTypes.Count, e.ClipboardText,
            e.ReadClipboardText(3), e.ReadDataTransferText(3))));
        DomEvent.ThrowWhenStale = true; // a live event with no data is not "too late"

        Fire(div, "click");

        Assert.Equal("0||0|||", seen);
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
            Files = Array.Empty<BrowserFile>(),
        };

        Assert.Equal(new[] { "text/plain" }, e.ClipboardTypes);
        Assert.Equal("hello world", e.ClipboardText);
        Assert.Equal("hello", e.ReadClipboardText(5));
        Assert.Equal(new[] { "application/x-row" }, e.DataTransferTypes);
        Assert.Equal("row", e.ReadDataTransferText(3));
        Assert.Equal("row 3", e.ReadDataTransferText(50));
        Assert.Empty(e.Files); // given values share the side object with Files without losing either
        Assert.False(e.PreventDefault()); // nothing to cancel: there's no browser event
    }

    [Fact]
    public void A_scroll_position_listener_gets_the_scroll_and_the_live_event()
    {
        // The scroll position rides at the end of the payload and the live members read the browser event, so one
        // handler gets both: a wheel listener that reads where it is and cancels the page's own scroll.
        Dom.LiveText[EventStrings.Clipboard] = "live";
        ScrollPosition? seen = null;
        var cancelled = false;
        var text = "";
        App.Mount(new Lambda(() => Div(On("wheel", e =>
        {
            seen = e.Scroll;
            cancelled = e.PreventDefault();
            text = e.ClipboardText;
        }, ListenerFlags.ScrollPosition))), "#app");
        var (handlerId, _) = Assert.Single(Dom.Query("div")!.Listeners);

        Renderer.Dispatch(handlerId, new DomEvent("wheel") { Scroll = new ScrollPosition(0, 40, 100, 900, 100, 300) }.Encode());

        Assert.Equal(40, seen!.Value.Top);
        Assert.True(cancelled);
        Assert.Equal("live", text);
        Assert.Equal(1, Dom.PreventDefaultCalls);
    }

    [Fact]
    public void Given_values_and_a_scroll_position_keep_each_other()
    {
        // Both live in the event's input data, so each init and each `with` copy must carry the other along.
        var at = new ScrollPosition(0, 10, 100, 500, 100, 200);
        var scrollFirst = new DomEvent("paste") { Scroll = at, ClipboardText = "a", Values = ["v"] };
        var givenFirst = new DomEvent("paste") { ClipboardText = "a", Scroll = at, IsComposing = true };

        foreach (var e in new[] { scrollFirst, givenFirst, scrollFirst with { IsComposing = true }, givenFirst with { Values = ["w"] } })
        {
            Assert.Equal(at, e.Scroll);
            Assert.Equal("a", e.ClipboardText);
        }

        // A copy given another value keeps the scroll position, and the original keeps its own value.
        var changed = scrollFirst with { ClipboardText = "b" };
        Assert.Equal(at, changed.Scroll);
        Assert.Equal("b", changed.ClipboardText);
        Assert.Equal("a", scrollFirst.ClipboardText);
    }

    [Fact]
    public void Missing_or_null_given_values_answer_empty()
    {
        // Null given values count as empty, not as an error.
        var nulls = new DomEvent("x")
        {
            ClipboardText = null!,
            DataTransferText = null!,
            DataTransferTypes = null!,
            ClipboardTypes = null!,
        };
        Assert.Empty(nulls.ClipboardText);
        Assert.Empty(nulls.DataTransferText);
        Assert.Empty(nulls.DataTransferTypes);
        Assert.Empty(nulls.ClipboardTypes);

        // Input data without given values (files only), and given values without the kind asked for.
        var filesOnly = new DomEvent("drop") { Files = Array.Empty<BrowserFile>() };
        Assert.Empty(filesOnly.ClipboardText);
        Assert.Empty(filesOnly.DataTransferTypes);
        Assert.Empty(filesOnly.DataTransferText);
        var textOnly = new DomEvent("paste") { ClipboardText = "x" };
        Assert.Empty(textOnly.ClipboardTypes);
        Assert.Empty(textOnly.DataTransferText);

        // A given value added to input data that has none yet (files first).
        var both = new DomEvent("drop") { Files = Array.Empty<BrowserFile>(), DataTransferText = "row" };
        Assert.Equal("row", both.DataTransferText);
        Assert.Empty(both.Files);
    }

    [Fact]
    public void A_copy_with_other_given_values_leaves_the_original_alone()
    {
        var original = new DomEvent("paste") { ClipboardText = "a", NewState = "open" };
        var copy = original with { ClipboardText = "b", DataTransferTypes = new[] { "text/uri-list" } };

        Assert.Equal("a", original.ClipboardText);
        Assert.Empty(original.DataTransferTypes);
        Assert.Equal("b", copy.ClipboardText);
        Assert.Equal(new[] { "text/uri-list" }, copy.DataTransferTypes);
        Assert.Equal("open", copy.NewState);
    }

    [Fact]
    public void Given_values_survive_the_other_init_setters_in_any_order()
    {
        // IsComposing and Values build new input data; given values set before them must carry over, as with Files.
        var e = new DomEvent("input")
        {
            ClipboardText = "a",
            DataTransferTypes = new[] { "text/plain" },
            IsComposing = true,
            Values = new[] { "x" },
            NewState = "open",
            Files = Array.Empty<BrowserFile>(),
        };

        Assert.Equal("a", e.ClipboardText);
        Assert.Equal(new[] { "text/plain" }, e.DataTransferTypes);
        Assert.True(e.IsComposing);
        Assert.Equal(new[] { "x" }, e.Values);
        Assert.Equal("open", e.NewState);
    }

    [Fact]
    public void Given_values_are_not_sent_on_the_wire()
    {
        // Encode is the browser's payload, which has no live data: a decoded copy has none of the given values.
        var back = DomEvent.Decode("paste", new DomEvent("paste") { ClipboardText = "x", DataTransferTypes = new[] { "y" } }.Encode());

        Assert.Empty(back.ClipboardText);
        Assert.Empty(back.DataTransferTypes);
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

    // A host that renders but has no IEventHost, like the prerenderer or a server render.
    private sealed class PlainHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }
}
