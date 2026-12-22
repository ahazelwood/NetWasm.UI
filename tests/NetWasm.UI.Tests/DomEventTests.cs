using NetWasm.UI.Dom;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class DomEventTests : RendererTest
{
    [Fact]
    public void Encode_decode_round_trips_all_fields()
    {
        var e = new DomEvent("keydown", value: "héllo", key: "Enter", isChecked: true,
            modifiers: EventModifiers.Ctrl | EventModifiers.Shift, button: 2, clientX: -5, clientY: 70000, repeat: true);

        var d = DomEvent.Decode("keydown", e.Encode());

        Assert.Equal("héllo", d.Value);
        Assert.Equal("Enter", d.Key);
        Assert.True(d.Checked);
        Assert.True(d.Ctrl);
        Assert.True(d.Shift);
        Assert.False(d.Alt);
        Assert.False(d.Meta);
        Assert.Equal(2, d.Button);
        Assert.Equal(-5, d.ClientX);
        Assert.Equal(70000, d.ClientY);
        Assert.True(d.Repeat);
        Assert.False(d.IsPlainClick);
    }

    [Fact]
    public void Wire_layout_matches_dom_mjs()
    {
        // u8 flags | i32 button | i32 x | i32 y | u32 len "a" | u32 len "bc"
        var bytes = new DomEvent("click", value: "bc", key: "a", modifiers: EventModifiers.Meta, button: 1, clientX: 3, clientY: 4).Encode();

        Assert.Equal(new byte[]
        {
            8,
            1, 0, 0, 0,
            3, 0, 0, 0,
            4, 0, 0, 0,
            1, 0, 0, 0, (byte)'a',
            2, 0, 0, 0, (byte)'b', (byte)'c',
        }, bytes);
    }

    [Fact]
    public void Scroll_position_round_trips_and_is_null_unless_sent()
    {
        var at = new ScrollPosition(1234.5, 3, 90000, 640, 480.25, 620);
        var e = new DomEvent("scroll") { Scroll = at, NewState = "open", Values = ["a", "b"] };

        var d = DomEvent.Decode("scroll", e.Encode());

        Assert.Equal(at, d.Scroll);
        Assert.Equal(1714.75, d.Scroll!.Value.Bottom);
        Assert.Equal(90000 - 480.25 - 1234.5, d.Scroll!.Value.Remaining);
        Assert.Equal(0, new ScrollPosition(400, 0, 900, 100, 500, 100).Remaining);
        Assert.Equal(new[] { "a", "b" }, d.Values);
        Assert.Equal("open", d.NewState);
        Assert.Null(DomEvent.Decode("scroll", new DomEvent("scroll").Encode()).Scroll);
        Assert.Null(DomEvent.Decode("click", new DomEvent("click") { TargetId = 4 }.Encode()).Scroll);

        // Setting other input data later keeps the scroll position.
        Assert.Equal(at, (e with { IsComposing = true }).Scroll);
        Assert.Equal(at, (e with { Values = ["c"] }).Scroll);
    }

    [Fact]
    public void Scroll_set_after_other_input_data_keeps_it()
    {
        var at = new ScrollPosition(10, 0, 500, 100, 200, 100);
        var e = new DomEvent("input") { Values = ["x"], NewState = "open", Scroll = at };

        Assert.Equal(at, e.Scroll);
        Assert.Equal(new[] { "x" }, e.Values);
        Assert.Equal("open", e.NewState);
    }

    [Fact]
    public void Scroll_positions_are_equal_only_when_every_field_is()
    {
        var at = new ScrollPosition(1, 2, 3, 4, 5, 6);

        Assert.True(at == new ScrollPosition(1, 2, 3, 4, 5, 6));
        Assert.False(at != new ScrollPosition(1, 2, 3, 4, 5, 6));
        Assert.Equal(at.GetHashCode(), new ScrollPosition(1, 2, 3, 4, 5, 6).GetHashCode());
        Assert.True(at.Equals((object)new ScrollPosition(1, 2, 3, 4, 5, 6)));
        Assert.False(at.Equals((object)"not a position"));
        Assert.False(at.Equals(null));

        // Each field on its own makes them differ.
        Assert.True(at != new ScrollPosition(9, 2, 3, 4, 5, 6));
        Assert.True(at != new ScrollPosition(1, 9, 3, 4, 5, 6));
        Assert.True(at != new ScrollPosition(1, 2, 9, 4, 5, 6));
        Assert.True(at != new ScrollPosition(1, 2, 3, 9, 5, 6));
        Assert.True(at != new ScrollPosition(1, 2, 3, 4, 9, 6));
        Assert.True(at != new ScrollPosition(1, 2, 3, 4, 5, 9));
    }

    [Fact]
    public void Scroll_position_wire_layout_matches_dom_mjs()
    {
        // As dom.mjs writes a scroll listener's payload: no key or value, the extended fields (all empty), an empty
        // pointerType because input data follows, inputFlags = hasScroll (16), no values, then six doubles.
        var bytes = new List<byte> { 0 };
        bytes.AddRange(new byte[4 * 3]);
        bytes.AddRange(new byte[4 + 4]);
        bytes.AddRange(new byte[4 + 4 + 4]);
        bytes.AddRange(new byte[4]);
        bytes.Add(16);
        bytes.AddRange(new byte[4]);
        foreach (var v in new[] { 10.5, 0, 5000, 300, 400, 280 })
        {
            bytes.AddRange(BitConverter.GetBytes(v));
        }

        var d = DomEvent.Decode("scroll", bytes.ToArray());

        Assert.Equal(new ScrollPosition(10.5, 0, 5000, 300, 400, 280), d.Scroll);
        Assert.Equal(bytes.ToArray(), d.Encode());
    }

    [Fact]
    public void Scroll_flags_match_dom_mjs()
    {
        using var stream = typeof(DomEventTests).Assembly.GetManifestResourceStream("dom.mjs")!;
        var js = new StreamReader(stream).ReadToEnd();

        Assert.Contains($"const FLAG_SCROLL_POSITION = {(int)ListenerFlags.ScrollPosition};", js);
        Assert.Contains("const INPUT_SCROLL = 16;", js);
    }

    [Fact]
    public void A_scroll_listener_gets_the_position_it_was_sent()
    {
        ScrollPosition? seen = null;
        App.Mount(new Lambda(() => Div(On("scroll", e => seen = e.Scroll, ListenerFlags.Passive | ListenerFlags.ScrollPosition))), "#app");
        var div = Dom.Query("div")!;
        var (handlerId, (_, flags)) = Assert.Single(div.Listeners);
        Assert.Equal((byte)(ListenerFlags.Passive | ListenerFlags.ScrollPosition), flags);

        Renderer.Dispatch(handlerId, new DomEvent("scroll") { Scroll = new ScrollPosition(40, 0, 900, 100, 300, 100) }.Encode());

        Assert.Equal(40, seen!.Value.Top);
    }

    [Fact]
    public void Empty_payload_is_a_plain_event()
    {
        var d = DomEvent.Decode("click", []);

        Assert.Equal("click", d.Type);
        Assert.True(d.IsPlainClick);
        Assert.Equal("", d.Value);
    }

    [Fact]
    public void Handler_receives_decoded_event_from_renderer()
    {
        DomEvent? seen = null;
        App.Mount(new Lambda(() => Button(OnClick(e => seen = e))), "#app");

        Fire(Dom.Query("button")!, new DomEvent("click", modifiers: EventModifiers.Ctrl, clientX: 10));

        Assert.NotNull(seen);
        Assert.True(seen.Value.Ctrl);
        Assert.Equal(10, seen.Value.ClientX);
        Assert.False(seen.Value.IsPlainClick);
    }

    [Fact]
    public void Plain_click_flag_is_encoded()
    {
        App.Mount(new Lambda(() => A(On("click", _ => { }, ListenerFlags.PreventDefaultPlainClick))), "#app");

        var listener = Assert.Single(Dom.Query("a")!.Listeners);
        Assert.Equal(4, listener.Value.Flags);
    }

    [Fact]
    public void A_passive_listener_cannot_prevent_default()
    {
        Assert.Throws<ArgumentException>(() => On("touchstart", _ => { }, ListenerFlags.Passive | ListenerFlags.PreventDefault));
        Assert.Throws<ArgumentException>(() => Html.OnWindow("wheel", _ => { }, ListenerFlags.Passive | ListenerFlags.PreventDefault));

        App.Mount(new Lambda(() => Div(On("touchstart", _ => { }, ListenerFlags.Passive | ListenerFlags.Capture))), "#app");
        Assert.Equal(24, Assert.Single(Dom.Query("div")!.Listeners).Value.Flags);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
