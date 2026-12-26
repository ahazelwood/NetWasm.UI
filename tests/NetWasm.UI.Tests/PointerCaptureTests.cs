using NetWasm.UI.Dom;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>DomEvent.PointerId, Element.SetPointerCapture and ReleasePointerCapture.</summary>
public class PointerCaptureTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private FakeDomHost.FakeNode Mount(params Content[] content)
    {
        App.Mount(new Lambda(() => Div([Attr("id", "target"), .. content])), "#app");
        return Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "target")!;
    }

    private string[] Calls => Dom.Log.Where(l => l.Op == "Call").Select(l => l.Detail.Substring(l.Detail.IndexOf(' ') + 1)).ToArray();

    public override void Dispose()
    {
        DomEvent.ThrowWhenStale = false;
        base.Dispose();
    }

    [Theory]
    [InlineData(0)]   // Firefox's mouse
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void PointerId_is_the_live_events(int id)
    {
        var seen = -2;
        var div = Mount(On("pointerdown", e => seen = e.PointerId));
        Dom.LivePointerId = id;

        Fire(div, "pointerdown");

        Assert.Equal(id, seen);
    }

    [Fact]
    public void An_event_without_a_pointer_gives_minus_one()
    {
        var seen = -2;
        var div = Mount(On("keydown", e => seen = e.PointerId));

        Fire(div, "keydown");

        Assert.Equal(-1, seen);
        Assert.Equal(-1, default(DomEvent).PointerId);
        Assert.Equal(-1, new DomEvent("click").PointerId);
        var composing = new DomEvent("keydown") { IsComposing = true };   // other data, and no pointer
        Assert.Equal(-1, composing.PointerId);
        Assert.Equal(3, (composing with { PointerId = 3 }).PointerId);
        Assert.Equal(-1, new DomEvent("paste") { ClipboardText = "x" }.PointerId);
    }

    [Fact]
    public void A_copy_kept_past_the_handler_has_no_pointer_and_throws_with_the_debug_switch()
    {
        DomEvent kept = default;
        var during = -2;
        var first = true;
        var div = Mount(On("pointerdown", e =>
        {
            if (first)
            {
                first = false;
                kept = e;
            }
            else
            {
                during = kept.PointerId;   // another pointer's event is live: it must not answer for the kept one
            }
        }));
        Dom.LivePointerId = 7;

        Fire(div, "pointerdown");
        Fire(div, "pointerdown");

        Assert.Equal(-1, during);
        Assert.Equal(-1, kept.PointerId);
        DomEvent.ThrowWhenStale = true;
        Assert.Contains("PointerId", Assert.Throws<InvalidOperationException>(() => kept.PointerId).Message);
    }

    [Fact]
    public async Task After_an_await_there_is_no_pointer()
    {
        var late = -2;
        var gate = new TaskCompletionSource();
        var done = new TaskCompletionSource();
        var div = Mount(On("pointerdown", async e =>
        {
            await gate.Task;
            late = e.PointerId;
            done.SetResult();
        }));
        Dom.LivePointerId = 7;

        Fire(div, "pointerdown");
        gate.SetResult();
        await done.Task;

        Assert.Equal(-1, late);
    }

    [Fact]
    public void An_event_built_in_code_keeps_its_pointer_through_with_and_the_other_members()
    {
        var e = new DomEvent("pointerdown") { PointerId = 0, PointerType = "touch", ClipboardText = "x" };
        var other = e with { PointerId = 5 };
        var composed = other with { IsComposing = true, ClipboardText = "y" };

        Assert.Equal(0, e.PointerId);
        Assert.Equal(5, other.PointerId);
        Assert.Equal("x", other.ClipboardText);
        Assert.Equal(5, composed.PointerId);
        Assert.Equal("touch", composed.PointerType);
        // Not on the wire: every listener's payload stays as it was.
        Assert.Equal(-1, DomEvent.Decode("pointerdown", e.Encode()).PointerId);
    }

    [Fact]
    public void Capture_and_release_reach_the_element_in_order_with_the_updates()
    {
        Element target = null!;
        var div = Mount(
            target = Span(),
            On("pointerdown", e => target.SetPointerCapture(e.PointerId)),
            On("keydown", _ => target.ReleasePointerCapture(12)));
        Dom.LivePointerId = 12;

        Fire(div, "pointerdown");
        Assert.Equal(target.Id, Dom.PointerCaptures[12].Id);

        Fire(div, "keydown");
        Assert.Empty(Dom.PointerCaptures);
        Assert.Equal(["setPointerCapture(12)", "releasePointerCapture(12)"], Calls);
    }

    [Fact]
    public void No_pointer_is_not_captured()
    {
        var div = Mount();
        var element = new Element("span");

        element.SetPointerCapture(-1);
        element.ReleasePointerCapture(-1);
        Renderer.Flush();

        Assert.Empty(Calls);
        Assert.NotNull(div);
    }

    [Fact]
    public void Releasing_a_pointer_another_element_holds_leaves_it_there()
    {
        Mount();
        var holder = new Element("span");
        var other = new Element("span");

        holder.SetPointerCapture(3);
        other.ReleasePointerCapture(3);
        other.ReleasePointerCapture(4);
        Renderer.Flush();

        Assert.Equal(holder.Id, Dom.PointerCaptures[3].Id);
    }

    [Fact]
    public void Capturing_on_a_removed_element_does_nothing()
    {
        var shown = new Reactive.Signal<bool>(true);
        Element thumb = null!;
        Mount(When(() => shown.Value, () => thumb = Span()));
        shown.Value = false;

        thumb.SetPointerCapture(1);
        thumb.ReleasePointerCapture(1);
        Renderer.Flush();

        Assert.Empty(Dom.PointerCaptures);
    }

    private sealed class NoReads : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }

    [Fact]
    public void Under_a_host_without_live_events_there_is_no_pointer_and_no_throw()
    {
        Renderer.Reset();
        Renderer.Initialize(new NoReads());
        DomEvent.ThrowWhenStale = true;
        var seen = -2;
        var id = Renderer.AddListener(1, "pointerdown", e => seen = e.PointerId, ListenerFlags.None);

        Renderer.Dispatch(id, new DomEvent("pointerdown").Encode());

        Assert.Equal(-1, seen);
    }
}

/// <summary>Element.HasPointerCapture.</summary>
public class HasPointerCaptureTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    [Fact]
    public void True_for_the_element_and_pointer_of_the_capture_only()
    {
        var (thumb, other) = (Span(), Span());
        App.Mount(new Lambda(() => Div(thumb, other)), "#app");
        Assert.False(thumb.HasPointerCapture(1));

        thumb.SetPointerCapture(1);

        Assert.True(thumb.HasPointerCapture(1));   // the pending call is sent first
        Assert.False(thumb.HasPointerCapture(2));
        Assert.False(thumb.HasPointerCapture(-1));
        Assert.False(other.HasPointerCapture(1));
        thumb.ReleasePointerCapture(1);
        Assert.False(thumb.HasPointerCapture(1));
    }

    [Fact]
    public void A_removed_element_holds_nothing()
    {
        var shown = new Reactive.Signal<bool>(true);
        Element thumb = null!;
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () => thumb = Span()))), "#app");
        thumb.SetPointerCapture(1);
        Assert.True(thumb.HasPointerCapture(1));

        shown.Value = false;

        Assert.False(thumb.HasPointerCapture(1));
    }

    private sealed class NoReads : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }

    [Fact]
    public void Refused_while_building_and_on_a_host_that_cannot_tell()
    {
        var thumb = Span();
        App.Mount(new Lambda(() => thumb), "#app");
        Assert.Contains("DOM reads", Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Span(thumb.HasPointerCapture(1).ToString())), "#app")).Message);

        Renderer.Reset();
        Renderer.Initialize(new NoReads());

        Assert.Contains("IPointerCaptureHost", Assert.Throws<NotSupportedException>(() => thumb.HasPointerCapture(1)).Message);
    }
}

/// <summary>The same through the public test renderer, with a slider as a component library writes it.</summary>
public class PointerCaptureTestRendererTests
{
    private sealed class Slider : Component
    {
        private int? drag;

        public int Moved { get; private set; }

        public List<string> Ends { get; } = new();

        public Reactive.Signal<bool> Shown { get; } = new(true);

        public bool HideOnUp { get; init; }

        protected override Node Build()
        {
            OnDocument("lostpointercapture", e => End(e, "document"));
            return Div(When(() => Shown.Value, () =>
            {
                Element thumb = null!;
                return thumb = Span(
                    On("pointerdown", e =>
                    {
                        if (drag is null)
                        {
                            drag = e.PointerId;
                            thumb.SetPointerCapture(e.PointerId);
                        }
                    }),
                    On("pointermove", e => Moved += e.PointerId == drag ? 1 : 0),
                    On("pointerup", _ => Shown.Value = !HideOnUp),
                    On("lostpointercapture", e => End(e, "thumb"), ListenerFlags.StopPropagation));
            }));
        }

        private void End(DomEvent e, string at)
        {
            if (e.PointerId == drag)
            {
                drag = null;
                Ends.Add(at);
            }
        }
    }

    private static DomEvent Pointer(string type, int id) => new(type) { PointerId = id, PointerType = "touch" };

    [Fact]
    public void A_second_pointer_neither_moves_nor_ends_the_drag()
    {
        var slider = new Slider();
        using var r = TestRenderer.Render(slider);
        var thumb = r.Find("span");

        r.Dispatch(thumb, Pointer("pointerdown", 1));
        r.Dispatch(thumb, Pointer("pointerdown", 2));
        r.Dispatch(thumb, Pointer("pointermove", 2));
        r.Dispatch(thumb, Pointer("pointermove", 1));
        r.Dispatch(thumb, Pointer("pointerup", 2));

        Assert.Equal(1, slider.Moved);
        Assert.Equal(thumb, r.PointerCapture(1));
        Assert.Null(r.PointerCapture(2));
        Assert.Empty(slider.Ends);
    }

    [Theory]
    [InlineData("pointerup")]
    [InlineData("pointercancel")]
    public void Lifting_or_cancelling_the_pointer_ends_the_capture(string type)
    {
        var slider = new Slider();
        using var r = TestRenderer.Render(slider);
        var thumb = r.Find("span");
        r.Dispatch(thumb, Pointer("pointerdown", 1));

        r.Dispatch(thumb, Pointer(type, 1));

        Assert.Null(r.PointerCapture(1));
        Assert.Equal(["thumb"], slider.Ends);
    }

    [Fact]
    public void When_the_element_goes_the_document_hears_that_the_capture_ended()
    {
        var slider = new Slider();
        using var r = TestRenderer.Render(slider);
        r.Dispatch(r.Find("span"), Pointer("pointerdown", 1));
        r.Dispatch(r.Find("span"), Pointer("pointermove", 1));

        slider.Shown.Value = false;
        Assert.Null(r.PointerCapture(1));
        r.Dispatch(r.Find("div"), Pointer("pointermove", 1));

        Assert.Equal(["document"], slider.Ends);
        r.Dispatch(r.Find("div"), Pointer("pointerup", 1));
        Assert.Equal(["document"], slider.Ends);
    }

    [Fact]
    public void An_element_removed_before_the_pointers_next_event_never_had_the_capture()
    {
        var slider = new Slider();
        using var r = TestRenderer.Render(slider);
        r.Dispatch(r.Find("span"), Pointer("pointerdown", 1));

        slider.Shown.Value = false;
        r.Dispatch(r.Find("div"), Pointer("pointerup", 1));

        Assert.Empty(slider.Ends);   // as in a browser, which fires no lostpointercapture then
    }

    [Fact]
    public void A_pointerup_handler_that_removes_the_element_leaves_the_lost_event_to_the_document()
    {
        var slider = new Slider { HideOnUp = true };
        using var r = TestRenderer.Render(slider);
        r.Dispatch(r.Find("span"), Pointer("pointerdown", 1));

        r.Dispatch(r.Find("span"), Pointer("pointerup", 1));

        Assert.Equal(["document"], slider.Ends);
    }
}
