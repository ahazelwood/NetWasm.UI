using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;
using Dialog = NetWasm.UI.Primitives.Dialog;
using DialogContent = NetWasm.UI.Primitives.DialogContent;
using RovingFocus = NetWasm.UI.Primitives.RovingFocus;
using Typeahead = NetWasm.UI.Primitives.Typeahead;

namespace NetWasm.UI.Tests;

public class PrimitivesTests : RendererTest
{
    [Fact]
    public void Dialog_shows_modally_once_mounted_and_is_marked_closed_before_it_closes()
    {
        var open = new Signal<bool>(true);
        App.Mount(new Dialog { Open = open, ChildContent = new Slot(() => new DialogContent()) }, "#app");
        var dialog = Dom.Query("dialog")!;
        Assert.Single(Dom.Log, l => l == ("Call", $"{dialog.Id} showModal()"));
        Dom.Log.Clear();

        open.Value = false;

        // data-state="closed" lands before close(), so a CSS exit transition starts from the closed styles.
        var closedState = Dom.Log.IndexOf(("SetAttribute", $"{dialog.Id} data-state='closed'"));
        var close = Dom.Log.IndexOf(("Call", $"{dialog.Id} close()"));
        Assert.InRange(closedState, 0, close - 1);
    }

    [Fact]
    public void RovingFocus_shipped_overload_wraps_and_ignores_the_other_axis()
    {
        Assert.Equal(0, RovingFocus.Move("ArrowRight", 2, 3));
        Assert.Equal(2, RovingFocus.Move("ArrowLeft", 0, 3));
        Assert.Equal(-1, RovingFocus.Move("ArrowDown", 0, 3));
        Assert.Equal(1, RovingFocus.Move("ArrowDown", 0, 3, vertical: true));
        Assert.Equal(-1, RovingFocus.Move("ArrowRight", 0, 3, vertical: true));
        Assert.Equal(0, RovingFocus.Move("Home", 2, 3));
        Assert.Equal(2, RovingFocus.Move("End", 0, 3));
        Assert.Equal(-1, RovingFocus.Move("Enter", 0, 3));
        Assert.Equal(-1, RovingFocus.Move("ArrowRight", 0, 0));
    }

    [Fact]
    public void RovingFocus_skips_disabled_items_and_wraps()
    {
        Func<int, bool> disabled = i => i == 0 || i == 3;   // of 0..4, 1, 2 and 4 are enabled

        Assert.Equal(2, RovingFocus.Move("ArrowRight", 1, 5, false, isDisabled: disabled));
        Assert.Equal(4, RovingFocus.Move("ArrowRight", 2, 5, false, isDisabled: disabled));
        Assert.Equal(1, RovingFocus.Move("ArrowRight", 4, 5, false, isDisabled: disabled));   // wraps past 0
        Assert.Equal(4, RovingFocus.Move("ArrowLeft", 1, 5, false, isDisabled: disabled));    // wraps past 0
        Assert.Equal(2, RovingFocus.Move("ArrowUp", 4, 5, true, isDisabled: disabled));
        Assert.Equal(1, RovingFocus.Move("Home", 4, 5, false, isDisabled: disabled));
        Assert.Equal(4, RovingFocus.Move("End", 1, 5, false, isDisabled: disabled));
        Assert.Equal(2, RovingFocus.Move("End", 1, 4, false, isDisabled: disabled));         // the last one, 3, is disabled
        Assert.Equal(1, RovingFocus.Move("ArrowRight", 1, 2, false, isDisabled: disabled));  // the only enabled item stays
    }

    [Fact]
    public void RovingFocus_with_every_item_disabled_finds_nothing()
    {
        foreach (var key in new[] { "ArrowRight", "ArrowLeft", "Home", "End" })
        {
            Assert.Equal(-1, RovingFocus.Move(key, 1, 3, false, isDisabled: _ => true));
        }
    }

    [Fact]
    public void RovingFocus_without_loop_stops_at_the_ends()
    {
        Func<int, bool> disabled = i => i == 3;

        Assert.Equal(-1, RovingFocus.Move("ArrowDown", 2, 4, true, isDisabled: disabled, loop: false));   // 3 is disabled, then the end
        Assert.Equal(-1, RovingFocus.Move("ArrowUp", 0, 4, true, loop: false));
        Assert.Equal(1, RovingFocus.Move("ArrowDown", 0, 4, true, loop: false));
        Assert.Equal(0, RovingFocus.Move("Home", 2, 4, true, loop: false));
        Assert.Equal(2, RovingFocus.Move("End", 0, 4, true, isDisabled: disabled, loop: false));
    }

    [Fact]
    public void RovingFocus_from_no_item_goes_to_the_first_or_last_enabled()
    {
        Func<int, bool> disabled = i => i == 0 || i == 3;

        Assert.Equal(1, RovingFocus.Move("ArrowDown", -1, 4, true, isDisabled: disabled, loop: false));
        Assert.Equal(2, RovingFocus.Move("ArrowUp", -1, 4, true, isDisabled: disabled, loop: false));
    }

    [Fact]
    public void RovingFocus_swaps_left_and_right_in_rtl_only_when_horizontal()
    {
        Assert.Equal(1, RovingFocus.Move("ArrowLeft", 0, 3, false, rtl: true));
        Assert.Equal(2, RovingFocus.Move("ArrowRight", 0, 3, false, rtl: true));
        Assert.Equal(-1, RovingFocus.Move("ArrowLeft", 1, 3, false, rtl: true, isDisabled: i => i == 2, loop: false));
        Assert.Equal(0, RovingFocus.Move("Home", 2, 3, false, rtl: true));

        Assert.Equal(1, RovingFocus.Move("ArrowDown", 0, 3, true, rtl: true));
        Assert.Equal(-1, RovingFocus.Move("ArrowLeft", 0, 3, true, rtl: true));
        Assert.Equal(-1, RovingFocus.Move("ArrowRight", 0, 3, true, rtl: true));
    }

    private static readonly string[] Fruit = ["Apple", "  banana", "Blueberry", "cherry", "Bob", "éclair"];

    private static string FruitAt(int i) => Fruit[i];

    [Fact]
    public void Typeahead_matches_the_typed_prefix_ignoring_case()
    {
        var typeahead = new Typeahead();

        Assert.Equal(1, typeahead.Next("B", 0, Fruit.Length, FruitAt, null, 0));      // leading space is ignored
        Assert.Equal(2, typeahead.Next("l", 1, Fruit.Length, FruitAt, null, 100));    // "bl"
        Assert.Equal(2, typeahead.Next("u", 2, Fruit.Length, FruitAt, null, 200));    // "blu" still matches: stay
        Assert.Equal("Blu", typeahead.Search);
        Assert.Equal(-1, typeahead.Next("x", 2, Fruit.Length, FruitAt, null, 300));

        typeahead.Reset();
        Assert.Equal("", typeahead.Search);
        Assert.Equal(0, typeahead.Next("a", -1, Fruit.Length, FruitAt, null, 400));   // no current item: from the top
    }

    [Fact]
    public void Typeahead_repeated_letter_cycles_through_matches_skipping_disabled()
    {
        var typeahead = new Typeahead();
        Func<int, bool> disabled = i => i == 2;

        Assert.Equal(1, typeahead.Next("b", 0, Fruit.Length, FruitAt, disabled, 0));
        Assert.Equal(4, typeahead.Next("b", 1, Fruit.Length, FruitAt, disabled, 50));
        Assert.Equal(1, typeahead.Next("b", 4, Fruit.Length, FruitAt, disabled, 100));   // wraps
        Assert.Equal(4, typeahead.Next("B", 1, Fruit.Length, FruitAt, disabled, 150));
        Assert.Equal("bbbB", typeahead.Search);
        Assert.Equal(-1, typeahead.Next("a", 0, Fruit.Length, FruitAt, _ => true, 1000));
    }

    [Fact]
    public void Typeahead_starts_over_after_the_timeout()
    {
        var typeahead = new Typeahead();
        Assert.Equal(1, typeahead.Next("b", 0, Fruit.Length, FruitAt, null, 0));
        Assert.Equal(-1, typeahead.Next("c", 1, Fruit.Length, FruitAt, null, 500));   // "bc": still within 500 ms
        Assert.Equal(3, typeahead.Next("c", 1, Fruit.Length, FruitAt, null, 1001));   // "c"
        Assert.Equal("c", typeahead.Search);

        var slow = new Typeahead { Timeout = 1000 };
        Assert.Equal(1, slow.Next("b", 0, Fruit.Length, FruitAt, null, 0));
        Assert.Equal(-1, slow.Next("c", 1, Fruit.Length, FruitAt, null, 900));
    }

    [Fact]
    public void Typeahead_takes_space_only_while_typing_and_ignores_named_keys()
    {
        string[] names = ["Jo Smith", "Jo Ann", "Joe"];
        string At(int i) => names[i];
        var typeahead = new Typeahead();

        Assert.Equal(-1, typeahead.Next(" ", 0, 3, At, null, 0));
        Assert.Equal("", typeahead.Search);
        Assert.Equal(-1, typeahead.Next("Enter", 0, 3, At, null, 0));
        Assert.Equal(-1, typeahead.Next("ArrowDown", 0, 3, At, null, 0));
        Assert.Equal("", typeahead.Search);

        Assert.Equal(0, typeahead.Next("j", -1, 3, At, null, 10));
        Assert.Equal(0, typeahead.Next("o", 0, 3, At, null, 20));
        Assert.Equal(0, typeahead.Next(" ", 0, 3, At, null, 30));
        Assert.Equal(1, typeahead.Next("a", 0, 3, At, null, 40));
        Assert.Equal("jo a", typeahead.Search);
    }

    [Fact]
    public void Typeahead_ignores_case_in_any_script()
    {
        var typeahead = new Typeahead();
        Assert.Equal(5, typeahead.Next("É", 0, Fruit.Length, FruitAt, null, 0));
        typeahead.Reset();
        Assert.Equal(5, typeahead.Next("é", 0, Fruit.Length, FruitAt, null, 0));

        // Cyrillic and Greek labels, typed in either case; a longer text keeps matching across scripts.
        string[] names = ["Дом", "дерево", "Ωμέγα", "Øre"];
        string At(int i) => names[i];
        typeahead.Reset();
        Assert.Equal(0, typeahead.Next("д", -1, names.Length, At, null, 0));
        Assert.Equal(1, typeahead.Next("Е", 0, names.Length, At, null, 10));     // "дЕ"
        typeahead.Reset();
        Assert.Equal(2, typeahead.Next("ω", -1, names.Length, At, null, 0));
        typeahead.Reset();
        Assert.Equal(3, typeahead.Next("ø", -1, names.Length, At, null, 0));
    }

    [Fact]
    public void Typeahead_repeated_non_ascii_letter_cycles_in_either_case()
    {
        string[] names = ["Éclair", "élan", "Été"];
        string At(int i) => names[i];
        var typeahead = new Typeahead();

        Assert.Equal(1, typeahead.Next("é", 0, names.Length, At, null, 0));
        Assert.Equal(2, typeahead.Next("É", 1, names.Length, At, null, 50));
        Assert.Equal(0, typeahead.Next("é", 2, names.Length, At, null, 100));   // wraps
    }

    [Fact]
    public void Typeahead_matches_a_surrogate_pair_key_in_either_case()
    {
        // Deseret capital and small letter LONG I: one key, two UTF-16 units each.
        string[] names = ["\U00010428x", "\U00010400y"];
        string At(int i) => names[i];
        var typeahead = new Typeahead();

        Assert.Equal(1, typeahead.Next("\U00010400", 0, names.Length, At, null, 0));
        Assert.Equal(0, typeahead.Next("\U00010428", 1, names.Length, At, null, 50));   // repeated: cycles
    }

    [Fact]
    public void Element_methods_are_emitted_in_order_with_their_arguments()
    {
        Element? dialog = null;
        App.Mount(new Lambda(() => dialog = new Element("dialog")), "#app");
        Dom.Log.Clear();

        dialog!.ShowModal();
        dialog.Close("ok");
        dialog.ScrollIntoView("center");
        dialog.Call("setAttribute", "a", "b");
        Renderer.Flush();

        Assert.Equal(
            new[] { $"{dialog.Id} showModal()", $"{dialog.Id} close(ok)", $"{dialog.Id} scrollIntoView(center)", $"{dialog.Id} setAttribute(a, b)" },
            Dom.Log.Where(l => l.Op == "Call").Select(l => l.Detail));
    }

    [Fact]
    public void Document_listener_lives_as_long_as_its_scope()
    {
        var show = new Signal<bool>(true);
        var keys = new List<string>();
        App.Mount(new Lambda(() => Div(When(() => show.Value, () =>
        {
            OnDocument("keydown", e => keys.Add(e.Key));
            return Span();
        }))), "#app");

        var (handlerId, listener) = Assert.Single(Dom.GlobalListeners);
        Assert.Equal((GlobalTarget.Document, "keydown"), (listener.Target, listener.Event));

        Renderer.Dispatch(handlerId, new DomEvent("keydown", key: "Escape").Encode());
        Assert.Equal(new[] { "Escape" }, keys);

        show.Value = false;
        Assert.Empty(Dom.GlobalListeners);
        Assert.Contains(Dom.Log, l => l.Op == "RemoveGlobalListener" && l.Detail == $"#{handlerId}");
    }

    [Fact]
    public void Window_listener_from_an_event_handler_is_disposed_by_the_caller()
    {
        IDisposable? sub = null;
        Element? panel = null;
        App.Mount(new Lambda(() =>
        {
            panel = Div();
            return Button(OnClick(() => sub = OnWindow("pointerdown", _ => { }, within: panel)), panel);
        }), "#app");

        Fire(Dom.Query("button")!, "click");
        var listener = Assert.Single(Dom.GlobalListeners).Value;
        Assert.Equal(GlobalTarget.Window, listener.Target);
        Assert.Equal(panel!.Id, listener.WithinId);

        sub!.Dispose();
        sub.Dispose();
        Renderer.Flush();
        Assert.Empty(Dom.GlobalListeners);
        Assert.Single(Dom.Log, l => l.Op == "RemoveGlobalListener");
    }

    [Fact]
    public void Extended_event_fields_round_trip()
    {
        var e = new DomEvent("focusout", "v") { TargetId = 7, RelatedTargetId = 9, NewState = "open", PointerType = "pen", Inside = true, RelatedInside = true };

        var d = DomEvent.Decode("focusout", e.Encode());

        Assert.Equal(7, d.TargetId);
        Assert.Equal(9, d.RelatedTargetId);
        Assert.Equal("open", d.NewState);
        Assert.Equal("pen", d.PointerType);
        Assert.True(d.Inside);
        Assert.True(d.RelatedInside);
        Assert.Equal("v", d.Value);
    }

    [Fact]
    public void Pointer_type_round_trips_alone_and_older_extended_payloads_decode_without_it()
    {
        var d = DomEvent.Decode("pointerdown", new DomEvent("pointerdown") { PointerType = "touch" }.Encode());
        Assert.Equal("touch", d.PointerType);
        Assert.Equal(0, d.TargetId);

        // Without a pointer type the payload ends right after newState (no empty length), as from older hosts.
        var toggle = new DomEvent("toggle") { NewState = "open" }.Encode();
        Assert.Equal(1 + 12 + 4 + 4 + 12 + 4, toggle.Length);
        var old = DomEvent.Decode("toggle", toggle);
        Assert.Equal("open", old.NewState);
        Assert.Equal("", old.PointerType);
        Assert.Equal("", default(DomEvent).PointerType);
    }

    [Fact]
    public void Short_payloads_decode_with_empty_extended_fields()
    {
        var d = DomEvent.Decode("click", new DomEvent("click", key: "a").Encode());

        Assert.Equal(0, d.TargetId);
        Assert.Equal("", d.NewState);
        Assert.False(d.Inside);
        Assert.Equal("", default(DomEvent).NewState);
    }

    [Fact]
    public void IsTarget_compares_the_target_id()
    {
        var div = new Element("div");
        Assert.True(new DomEvent("click") { TargetId = div.Id }.IsTarget(div));
        Assert.False(new DomEvent("click").IsTarget(div));
    }

    [Fact]
    public void Reads_are_refused_while_building()
    {
        InvalidOperationException? error = null;
        App.Mount(new Lambda(() =>
        {
            var div = Div();
            error = Assert.Throws<InvalidOperationException>(() => div.GetRect());
            return div;
        }), "#app");

        Assert.NotNull(error);
        Assert.Equal(0, Dom.Reads);
    }

    [Fact]
    public void Reads_flush_pending_ops_and_answer_from_OnMount()
    {
        Rect rect = default;
        bool contains = false, focused = false;
        App.Mount(new Lambda(() =>
        {
            var inner = Span();
            var outer = Div(inner);
            OnMount(() =>
            {
                Dom.Rects[outer.Id] = new Rect(1, 2, 30, 40);
                Dom.ActiveId = inner.Id;
                rect = outer.GetRect();
                contains = outer.Contains(inner);
                focused = inner.HasFocus();
            });
            return outer;
        }), "#app");

        Assert.Equal(new Rect(1, 2, 30, 40), rect);
        Assert.Equal(31, rect.Right);
        Assert.True(contains);
        Assert.True(focused);
        Assert.Equal(1024, Viewport().Width);
    }

    [Fact]
    public void Reads_need_a_host_that_supports_them()
    {
        Renderer.Reset();
        Renderer.Initialize(new WriteOnlyHost());

        Assert.Throws<NotSupportedException>(() => ActiveElementId());
    }

    [Fact]
    public void OnResize_reports_the_new_rect_and_stops_with_its_scope()
    {
        var show = new Signal<bool>(true);
        var sizes = new List<double>();
        App.Mount(new Lambda(() => Div(When(() => show.Value, () =>
        {
            var box = Div();
            OnResize(box, r => sizes.Add(r.Width));
            return box;
        }))), "#app");

        var (handlerId, nodeId) = Assert.Single(Dom.ResizeObservers);
        Dom.Rects[nodeId] = new Rect(0, 0, 120, 10);
        Renderer.Dispatch(handlerId, []);
        Assert.Equal(new[] { 120.0 }, sizes);

        show.Value = false;
        Assert.Empty(Dom.ResizeObservers);
    }

    [Fact]
    public void ScrollTo_and_ScrollBy_send_typed_numbers_in_order()
    {
        Element? box = null;
        App.Mount(new Lambda(() => box = Div()), "#app");
        Dom.Log.Clear();

        box!.ScrollTo(0, 120.5);
        box.ScrollBy(0, -20.25);
        Renderer.Flush();

        Assert.Equal(new[] { ("ScrollTo", $"{box.Id} 0, 120.5"), ("ScrollBy", $"{box.Id} 0, -20.25") }, Dom.Log);
        Assert.Equal(100.25, Dom[box.Id].ScrollTop);
    }

    [Fact]
    public void The_host_is_told_once_that_the_app_scrolls_and_a_new_host_again()
    {
        // What makes the browser host load scrollto.mjs: before the first scroll, and never for an app without one.
        App.Mount(new Lambda(() => Div()), "#app");
        Assert.Equal(0, Dom.ScrollToUses);

        Html.ScrollWindowTo(0, 900);
        Html.ScrollWindowBy(0, 10);
        Assert.Equal(1, Dom.ScrollToUses);

        Renderer.Reset();
        var next = new FakeDomHost();
        Renderer.Initialize(next);
        Html.ScrollWindowTo(0, 900);
        Assert.Equal(1, next.ScrollToUses);
    }

    [Fact]
    public void ScrollWindowTo_and_ScrollWindowBy_scroll_the_page_in_order()
    {
        App.Mount(new Lambda(() => Div()), "#app");
        Dom.Log.Clear();

        Html.ScrollWindowTo(0, 900);
        Html.ScrollWindowBy(0, -100.5);
        Renderer.Flush();

        Assert.Equal(new[] { ("ScrollTo", "0 0, 900"), ("ScrollBy", "0 0, -100.5") }, Dom.Log);
        Assert.Equal(799.5, Dom.WindowScrollTop);
    }

    [Fact]
    public async Task The_server_renderer_skips_scrolling_and_renders_what_follows()
    {
        var result = await NetWasm.UI.Server.ServerRenderer.RenderAsync(() => new Lambda(() =>
        {
            var box = Div(Span(Text("a")));
            box.ScrollTo(0, 50);
            box.ScrollBy(1.5, -2);
            Html.ScrollWindowTo(0, 10);
            Html.ScrollWindowBy(0, 5);
            return Div(box, Span(Text("after")));
        }));

        Assert.Equal("<div><div><span>a</span></div><span>after</span></div>", result.Html);
    }

    [Fact]
    public void OnResize_takes_the_rect_from_the_event_without_reading_it()
    {
        var rects = new List<Rect>();
        App.Mount(new Lambda(() =>
        {
            var box = Div();
            OnResize(box, rects.Add);
            return box;
        }), "#app");

        var (handlerId, nodeId) = Assert.Single(Dom.ResizeObservers);

        // The host would answer a read with this one: the handler must get the one the event carries.
        Dom.Rects[nodeId] = new Rect(0, 0, 1, 1);
        var sent = new Rect(5, -12.5, 320, 87.25);
        Renderer.Dispatch(handlerId, ResizePayload(sent));

        Assert.Equal(new[] { sent }, rects);
    }

    // What resize.mjs sends: 90 bytes, all zero but the flag that a scroll position follows and four of its six doubles.
    private static byte[] ResizePayload(Rect rect)
    {
        var bytes = new byte[90];
        bytes[37] = 16;
        BitConverter.TryWriteBytes(bytes.AsSpan(42), rect.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(50), rect.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(74), rect.Height);
        BitConverter.TryWriteBytes(bytes.AsSpan(82), rect.Width);
        return bytes;
    }

    [Fact]
    public void The_resize_payload_is_the_event_record_resize_mjs_writes()
    {
        using var stream = typeof(PrimitivesTests).Assembly.GetManifestResourceStream("resize.mjs")!;
        var js = new StreamReader(stream).ReadToEnd();
        foreach (var line in new[]
        {
            "new Uint8Array(90)", "payload[37] = 16;", "setFloat64(42, r.y, true)", "setFloat64(50, r.x, true)",
            "setFloat64(74, r.height, true)", "setFloat64(82, r.width, true)",
        })
        {
            Assert.Contains(line, js);
        }

        // The same bytes DomEvent writes for a resize event with those fields.
        var rect = new Rect(5, -12.5, 320, 87.25);
        var e = new DomEvent("resize")
        {
            Scroll = new ScrollPosition(top: rect.Y, left: rect.X, scrollHeight: 0, scrollWidth: 0, clientHeight: rect.Height, clientWidth: rect.Width),
        };
        Assert.Equal(e.Encode(), ResizePayload(rect));
        Assert.Equal(rect, DomEvent.Decode("resize", ResizePayload(rect)).ObservedRect);
        Assert.Null(DomEvent.Decode("resize", []).ObservedRect);
    }

    [Fact]
    public void OnResize_reads_the_rect_when_a_host_dispatches_an_event_without_one()
    {
        var rects = new List<Rect>();
        App.Mount(new Lambda(() =>
        {
            var box = Div();
            OnResize(box, rects.Add);
            return box;
        }), "#app");

        var (handlerId, nodeId) = Assert.Single(Dom.ResizeObservers);

        // A host that hands over a decoded event (a fake one, or one that doesn't send rects) carries no rect: the
        // handler gets the one a read returns.
        var read = new Rect(1, 2, 30, 40);
        Dom.Rects[nodeId] = read;
        Renderer.Dispatch(handlerId, new DomEvent("resize"));

        Assert.Equal(new[] { read }, rects);
    }

    [Fact]
    public void A_throwing_OnResize_handler_is_reported_and_the_next_observation_still_arrives()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var rects = new List<Rect>();
        App.Mount(new Lambda(() =>
        {
            var box = Div();
            OnResize(box, r =>
            {
                rects.Add(r);
                if (rects.Count == 1)
                {
                    throw new InvalidOperationException("boom");
                }
            });
            return box;
        }), "#app");

        var (handlerId, _) = Assert.Single(Dom.ResizeObservers);
        var first = new Rect(0, 0, 10, 10);
        var second = new Rect(0, 0, 20, 20);
        Renderer.Dispatch(handlerId, ResizePayload(first));
        Renderer.Dispatch(handlerId, ResizePayload(second));

        Assert.Equal("boom", Assert.Single(errors).Message);
        Assert.Equal(new[] { first, second }, rects);
    }

    [Fact]
    public void Portal_renders_into_its_target_and_is_removed_with_its_owner()
    {
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Span(Html.Portal("#overlays", P("toast")))))), "#app");

        var (hostId, selector) = Assert.Single(Dom.Portals);
        Assert.Equal("#overlays", selector);
        Assert.Equal("<div data-nwui-portal style=\"display:contents\"><p>toast</p></div>", Dom[hostId].ToHtml());
        Assert.Same(Dom.Document, Dom[hostId].Parent);

        show.Value = false;
        Assert.DoesNotContain(Dom.Document.Children, c => c.Tag == "div" && c.Attributes.ContainsKey("data-nwui-portal"));
        Assert.False(Dom.Nodes.ContainsKey(hostId));
    }

    [Fact]
    public void UseId_and_field_ids_share_one_counter()
    {
        var a = UseId();
        var field = new Field<int>(0);
        var b = UseId("menu");
        var other = new Field<string>("");

        Assert.StartsWith("nw", a);
        Assert.StartsWith("menu", b);
        Assert.NotEqual(field.Id, other.Id);
        Assert.Equal(4, new[] { a, field.Id, b, other.Id }.Select(s => s.TrimStart('n', 'w', 'f', 'm', 'e', 'u')).Distinct().Count());
    }

    [Fact]
    public void Slot_with_argument_builds_per_call()
    {
        var cell = new Slot<int>(n => Span(n.ToString()));
        App.Mount(new Lambda(() => Ul(Li(cell.With(1)), Li(TemplateRuntime.Render(cell, 2)), Li(TemplateRuntime.Render<int>(null, 3)))), "#app");

        Assert.Equal("<ul><li><span>1</span></li><li><span>2</span></li><li></li></ul>", Dom.Html);
    }

    [Fact]
    public void AttrStr_formats_booleans_in_lowercase()
    {
        Assert.Equal("true", TemplateRuntime.AttrStr(true));
        Assert.Equal("false", TemplateRuntime.AttrStr((bool?)false));
        Assert.Null(TemplateRuntime.AttrStr((bool?)null));
        Assert.Equal("True", TemplateRuntime.Str(true));
        Assert.Equal("3", TemplateRuntime.AttrStr(3));
    }

    private sealed class WriteOnlyHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
