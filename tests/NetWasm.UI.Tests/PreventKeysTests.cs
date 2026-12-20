using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>ListenerFlags.PreventDefaultKeys: the key list a listener carries to the host (issue #78).</summary>
public class PreventKeysTests : RendererTest
{
    private const byte Keys = (byte)ListenerFlags.PreventDefaultKeys;

    [Fact]
    public void An_element_listener_carries_its_key_list()
    {
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            On("keydown", e => seen.Add(e.Key), ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown"),
            Attr("id", "after"))), "#app");

        var div = Dom.Query("div")!;
        var (handlerId, listener) = Assert.Single(div.Listeners);
        Assert.Equal(Keys, listener.Flags);
        Assert.Equal("ArrowUp ArrowDown", Dom.ListenerKeys[handlerId]);

        // The ops after the key list still decode: the attribute set after the listener is there.
        Assert.Equal("after", div.Attributes["id"]);

        // The handler still gets every key, prevented or not.
        Fire(div, new DomEvent("keydown", key: "ArrowDown"));
        Fire(div, new DomEvent("keydown", key: "Tab"));
        Fire(div, new DomEvent("keydown", key: "ArrowDown", repeat: true));
        Assert.Equal(["ArrowDown", "Tab", "ArrowDown"], seen);
    }

    [Fact]
    public void The_flag_combines_with_the_others()
    {
        App.Mount(new Lambda(() => Div(On("keydown", () => { }, ListenerFlags.PreventDefaultKeys | ListenerFlags.StopPropagation | ListenerFlags.Capture, "Home"))), "#app");

        var (handlerId, listener) = Assert.Single(Dom.Query("div")!.Listeners);
        Assert.Equal((byte)(Keys | 2 | 8), listener.Flags);
        Assert.Equal("Home", Dom.ListenerKeys[handlerId]);
    }

    [Fact]
    public void A_listener_without_the_flag_sends_no_key_list()
    {
        App.Mount(new Lambda(() => Div(OnKeyDown(_ => { }), On("keydown", _ => { }, ListenerFlags.PreventDefault))), "#app");

        Assert.Equal(2, Dom.Query("div")!.Listeners.Count);
        Assert.Empty(Dom.ListenerKeys);
    }

    [Fact]
    public void Document_and_window_listeners_carry_their_key_lists()
    {
        Element? box = null;
        App.Mount(new Lambda(() =>
        {
            box = Div();
            OnDocument("keydown", _ => { }, ListenerFlags.PreventDefaultKeys, box, "PageUp PageDown");
            OnWindow("keydown", _ => { }, ListenerFlags.PreventDefaultKeys, within: null, keys: "Space");
            OnDocument("keyup", _ => { });
            return box;
        }), "#app");

        var document = Dom.GlobalListeners.Single(g => g.Value.Target == GlobalTarget.Document && g.Value.Event == "keydown");
        var window = Dom.GlobalListeners.Single(g => g.Value.Target == GlobalTarget.Window);
        Assert.Equal(Keys, document.Value.Flags);
        Assert.Equal(box!.Id, document.Value.WithinId);
        Assert.Equal("PageUp PageDown", Dom.ListenerKeys[document.Key]);
        Assert.Equal("Space", Dom.ListenerKeys[window.Key]);
        Assert.Equal(2, Dom.ListenerKeys.Count);
    }

    [Fact]
    public void Existing_calls_compile_and_mean_what_they_did()
    {
        // The overloads with keys don't take over calls written before them: a null or element passed as the fourth
        // argument is still `within`, and three arguments still mean no keys.
        App.Mount(new Lambda(() =>
        {
            var box = Div();
            OnDocument("keydown", _ => { }, ListenerFlags.None, null);
            OnWindow("keydown", _ => { }, ListenerFlags.StopPropagation, box);
            OnDocument("keyup", _ => { }, within: box);
            Template t = new Template("<div $></div>").Listen(0, "click", ListenerFlags.PreventDefault);
            _ = new Listener("keydown", () => { }, ListenerFlags.PreventDefault);
            return Div(On("keydown", _ => { }, ListenerFlags.None), On("keyup", () => { }), box);
        }), "#app");

        Assert.Equal(3, Dom.GlobalListeners.Count);
        Assert.Empty(Dom.ListenerKeys);
    }

    [Theory]
    [InlineData(ListenerFlags.PreventDefaultKeys, null, "needs the list of keys")]
    [InlineData(ListenerFlags.None, "ArrowUp", "needs ListenerFlags.PreventDefaultKeys")]
    [InlineData(ListenerFlags.PreventDefault, "ArrowUp", "needs ListenerFlags.PreventDefaultKeys")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "", "is empty")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "  ", "is empty")]
    [InlineData(ListenerFlags.PreventDefaultKeys | ListenerFlags.Passive, "ArrowUp", "passive")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Home Cmd+K", "Unknown modifier 'Cmd' in the key 'Cmd+K'")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Control+Alt+End", "Unknown modifier 'Control'")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Bogus\u0085Ctrl+x", "separates keys with U+0085")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Ctrl+x\uFEFFy", "separates keys with U+FEFF")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Home\u00A0End", "separates keys with U+00A0")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Home\u001FEnd", "separates keys with U+001F")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "Home\u2028End", "separates keys with U+2028")]
    [InlineData(ListenerFlags.PreventDefaultKeys, "\u0085", "separates keys with U+0085")]
    public void Invalid_combinations_throw(ListenerFlags flags, string? keys, string message)
    {
        var errors = new List<ArgumentException>
        {
            Assert.Throws<ArgumentException>(() => keys is null ? On("keydown", _ => { }, flags) : On("keydown", _ => { }, flags, keys)),
            Assert.Throws<ArgumentException>(() => keys is null ? On("keydown", () => { }, flags) : On("keydown", () => { }, flags, keys)),
            Assert.Throws<ArgumentException>(() => keys is null ? OnWindow("keydown", _ => { }, flags) : OnWindow("keydown", _ => { }, flags, null, keys)),
            Assert.Throws<ArgumentException>(() => new Template("<div $></div>").Listen(0, "keydown", flags, keys)),
        };

        Assert.All(errors, e => Assert.Contains(message, e.Message));
    }

    [Theory]
    [InlineData("+ ++ Ctrl++ Shift+Tab Ctrl+Alt+Shift+Meta+x Space ArrowUp\tArrowDown\n")]
    [InlineData("Ctrl+")]
    public void Valid_key_lists_are_sent_as_given(string keys)
    {
        App.Mount(new Lambda(() => Div(On("keydown", () => { }, ListenerFlags.PreventDefaultKeys, keys))), "#app");

        Assert.Equal(keys, Dom.ListenerKeys.Values.Single());
    }

    [Fact]
    public void Key_lists_go_with_their_listeners()
    {
        // FakeDomHost keeps the key lists of live listeners only, as dom.mjs drops them with their listeners.
        var visible = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => visible.Value, () => Div(
            On("keydown", () => { }, ListenerFlags.PreventDefaultKeys, "Home"),
            Div(On("keydown", () => { }, ListenerFlags.PreventDefaultKeys, "End")))))), "#app");
        IDisposable? global = null;
        Scheduler.Batch(() => global = OnDocument("keydown", _ => { }, ListenerFlags.PreventDefaultKeys, null, "Escape"));
        Assert.Equal(["End", "Escape", "Home"], Dom.ListenerKeys.Values.Order());

        visible.Value = false;
        Assert.Equal(["Escape"], Dom.ListenerKeys.Values);

        Scheduler.Batch(() => global!.Dispose());
        Assert.Empty(Dom.ListenerKeys);
    }

    [Fact]
    public void A_copied_listener_keeps_its_key_list()
    {
        var listener = On("keydown", () => { }, ListenerFlags.PreventDefaultKeys, "End");
        App.Mount(new Lambda(() => Div(Splat(new Content[] { listener }))), "#app");

        var (handlerId, _) = Assert.Single(Dom.Query("div")!.Listeners);
        Assert.Equal("End", Dom.ListenerKeys[handlerId]);
    }

    [Fact]
    public void A_template_listener_carries_its_key_list_once_per_template()
    {
        var view = new KeyNav();
        App.Mount(view, "#app");

        var grid = Dom.Query("div", n => n.Attributes.GetValueOrDefault("class") == "grid")!;
        var (handlerId, listener) = Assert.Single(grid.Listeners);
        Assert.Equal(Keys, listener.Flags);

        // The generator writes the list as given, with runs of spaces collapsed.
        Assert.Equal("ArrowUp ArrowDown Alt+ArrowDown Space", Dom.ListenerKeys[handlerId]);

        var rows = Dom.QueryAll("li");
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal((byte)(Keys | (byte)ListenerFlags.StopPropagation), r.RowListeners.Single().Flags));
        var (_, keys) = Assert.Single(Dom.TemplateListenerKeys);
        Assert.Equal("Home End", keys);
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "TemplateListener"));

        Fire(rows[1], new DomEvent("keydown", key: "End"));
        Fire(grid, new DomEvent("keydown", key: "x"));
        Assert.Equal(["bEnd", "x"], view.Keys);
    }

    [Fact]
    public void A_template_clones_with_plain_listeners_declared_after_a_keyed_one()
    {
        // The review's repro: the key lists must stay as long as the other listener arrays when plain listeners grow them.
        var template = new Template("<li></li>")
            .Listen(0, "keydown", ListenerFlags.PreventDefaultKeys, "Home End")
            .Listen(0, "click").Listen(0, "dblclick").Listen(0, "input").Listen(0, "change");

        App.Mount(new Lambda(() => Ul(template.Clone().Root, template.Clone().Root)), "#app");

        Assert.All(Dom.QueryAll("li"), li => Assert.Equal(["keydown", "click", "dblclick", "input", "change"], li.RowListeners.Select(l => l.Event)));
        Assert.Equal("Home End", Assert.Single(Dom.TemplateListenerKeys).Value);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 4)]
    [InlineData(0, 9)]
    [InlineData(1, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    [InlineData(3, 1)]
    [InlineData(3, 5)]
    [InlineData(8, 9)]
    public void A_keyed_template_listener_works_among_plain_ones(int before, int after)
    {
        string[] events = ["click", "dblclick", "input", "change", "keyup", "mousedown", "mouseup", "pointerdown", "pointerup", "focusin", "focusout", "contextmenu", "beforeinput"];
        var template = new Template("<li></li>");
        var expected = new List<(string, byte)>();
        for (var i = 0; i < before + after + 1; i++)
        {
            if (i == before)
            {
                template.Listen(0, "keydown", ListenerFlags.PreventDefaultKeys, "Home End");
                expected.Add(("keydown", Keys));
            }
            else
            {
                var name = events[i % events.Length];
                template.Listen(0, name);
                expected.Add((name, 0));
            }
        }

        App.Mount(new Lambda(() => Ul(Enumerable.Range(0, 4).Select(_ => (Content)template.Clone().Root).ToArray())), "#app");

        var rows = Dom.QueryAll("li");
        Assert.Equal(4, rows.Count);
        Assert.All(rows, li => Assert.Equal(expected, li.RowListeners.Select(l => (l.Event, l.Flags))));
        Assert.Equal(expected.Count, Dom.Log.Count(l => l.Op == "TemplateListener"));
        var (key, keys) = Assert.Single(Dom.TemplateListenerKeys);
        Assert.Equal(before, key.Slot);
        Assert.Equal("Home End", keys);
    }

    [Fact]
    public void Keyed_rows_with_a_key_list_and_several_handlers_render_and_dispatch()
    {
        var view = new KeyRows();
        App.Mount(view, "#app");
        view.Items.Value = ["a", "b", "c", "d", "e"];

        var rows = Dom.QueryAll("li");
        Assert.Equal(5, rows.Count);
        var expected = new (string, byte)[] { ("keydown", Keys), ("click", 0), ("dblclick", 0), ("keyup", 0), ("focusin", 0) };
        Assert.All(rows, li => Assert.Equal(expected, li.RowListeners.Select(l => (l.Event, l.Flags))));
        Assert.All(Dom.QueryAll("input"), input => Assert.Equal(["input", "change"], input.RowListeners.Select(l => l.Event)));
        Assert.Equal("Home End", Assert.Single(Dom.TemplateListenerKeys).Value);

        Fire(rows[1], new DomEvent("keydown", key: "End"));
        Fire(rows[4], new DomEvent("click"));
        Fire(rows[0], new DomEvent("dblclick"));
        Fire(rows[2], new DomEvent("keyup", key: "Home"));
        Fire(rows[3], new DomEvent("focusin"));
        Fire(Dom.QueryAll("input")[2], new DomEvent("input"));
        Fire(Dom.QueryAll("input")[0], new DomEvent("change"));
        Assert.Equal(["b keydown End", "e click", "a dblclick", "c keyup Home", "d focusin", "c input", "a change"], view.Log);
    }

    [Fact]
    public async Task The_server_renderer_skips_key_lists()
    {
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            Attr("class", "a"),
            On("keydown", () => { }, ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown"),
            Span(Text("x")),
            On("keyup", () => { }, ListenerFlags.PreventDefaultKeys | ListenerFlags.StopPropagation, "Home"),
            Attr("id", "b"))));

        Assert.Equal("<div class=\"a\" id=\"b\"><span>x</span></div>", result.Html);

        var rows = await ServerRenderer.RenderAsync(() => new KeyNav());
        Assert.Contains("<li tabindex=\"-1\">a</li><li tabindex=\"-1\">b</li>", rows.Html);
    }

    [Fact]
    public void Tabs_prevent_only_their_navigation_keys()
    {
        App.Mount(new Lambda(() => Div(TabsOf(false, "a", "b"), TabsOf(true, "a"))), "#app");

        var tabs = Dom.QueryAll("button");
        Assert.Equal(["ArrowLeft ArrowRight Home End", "ArrowLeft ArrowRight Home End", "ArrowUp ArrowDown Home End"], tabs.Select(KeysOf));
    }

    [Fact]
    public void Accordion_triggers_prevent_only_their_navigation_keys()
    {
        App.Mount(new Lambda(() => Div(AccordionOf(true), AccordionOf(false))), "#app");

        Assert.Equal(["ArrowUp ArrowDown Home End", "ArrowLeft ArrowRight Home End"], Dom.QueryAll("button").Select(KeysOf));
    }

    [Theory]
    [InlineData(false, "ArrowUp ArrowDown Home End")]
    [InlineData(true, "ArrowLeft ArrowRight Home End")]
    public void Roving_focus_keys_are_the_ones_move_navigates_with(bool horizontal, string keys)
    {
        foreach (var key in keys.Split(' '))
        {
            Assert.True(RovingFocus.Move(key, 1, 3, vertical: !horizontal) >= 0, key);
            Assert.True(RovingFocus.Move(key, 1, 3, vertical: !horizontal, rtl: true) >= 0, key);
        }

        // The other orientation's arrows and the keys left to the browser don't navigate, so they aren't prevented.
        foreach (var key in new[] { horizontal ? "ArrowUp" : "ArrowLeft", horizontal ? "ArrowDown" : "ArrowRight", "Tab", " ", "PageDown", "a" })
        {
            Assert.Equal(-1, RovingFocus.Move(key, 1, 3, vertical: !horizontal));
        }
    }

    private static Tabs TabsOf(bool vertical, params string[] values) => new()
    {
        Vertical = vertical,
        ChildContent = new Slot(() => new Content[]
        {
            new TabList { ChildContent = new Slot(() => values.Select(v => (Content)new Tab { Value = v, ChildContent = new Slot(() => Text(v)) }).ToArray()) },
        }),
    };

    private static Accordion AccordionOf(bool vertical) => new()
    {
        Vertical = vertical,
        ChildContent = new Slot(() => new Content[]
        {
            new AccordionItem { Value = "a", ChildContent = new Slot(() => new Content[] { new AccordionTrigger { ChildContent = new Slot(() => Text("A")) } }) },
        }),
    };

    private string? KeysOf(FakeDomHost.FakeNode node) =>
        node.Listeners.Where(l => l.Value.Event == "keydown").Select(l => Dom.ListenerKeys.GetValueOrDefault(l.Key)).SingleOrDefault();

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }
}
