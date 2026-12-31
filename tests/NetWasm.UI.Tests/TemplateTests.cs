using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public sealed record TemplateItem(int Id, string Title, bool Done);

/// <summary>Renders the components generated from Templates/*.nwui.</summary>
public partial class TemplateTests : RendererTest
{
    public static readonly Context<string> Theme = new("Theme", "light");

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void Blocks_inside_svg_are_defined_as_svg_templates()
    {
        App.Mount(new Chart(), "#app");

        Assert.All(Dom.QueryAll("circle"), c => Assert.True(c.Svg));
        Assert.True(Dom.Query("rect")!.Svg);
        Assert.False(Dom.Query("div")!.Svg);
        Assert.False(Dom.Query("figure")!.Svg);
        Assert.Contains(Dom.Log, entry => entry.Op == "DefineSvgTemplate");
        Assert.Contains(Dom.Log, entry => entry.Op == "DefineTemplate");
    }

    [Fact]
    public void Greeting_renders_text_expressions_attributes_and_entities()
    {
        App.Mount(new Greeting { Name = "Ada" }, "#app");

        Assert.Equal(
            "<div class=\"greeting\">" +
            "<h1>Hello, Ada!</h1>" +
            "<p data-double=\"0\" title=\"Count is 0\">Count: 0 · doubled: 0</p>" +
            "<button id=\"inc\">+1</button>" +
            "<input>" +
            "<input type=\"checkbox\">" +
            "<span class=\"mail\">me@example.com @home <3> AB</span>" +
            "<p class=\"value\">hi</p>" +
            "</div>",
            Dom.Html);
    }

    [Fact]
    public void Greeting_reacts_to_clicks_bind_and_ref()
    {
        var g = new Greeting();
        App.Mount(g, "#app");
        var button = Dom.Query("button")!;

        Fire(button, "click");
        Fire(button, "click");
        Fire(button, "click");

        Assert.Equal(3, g.Count.Value);
        Assert.Equal("<p data-double=\"6\" title=\"Count is 3\">Count: 3 · doubled: 6</p>", Dom.Query("p")!.ToHtml());
        Assert.True(button.Attributes.ContainsKey("disabled"));

        var input = Dom.Query("input")!;
        Assert.Equal(input.Id, g.Input.Id);
        Assert.Equal("hi", input.Properties["value"]);
        Fire(input, "input", "yo");
        Assert.Equal("yo", Dom.Query("p", n => n.Attributes.GetValueOrDefault("class") == "value")!.Children[0].Text);

        var checkbox = Dom.Query("input", n => n.Attributes.GetValueOrDefault("type") == "checkbox")!;
        Assert.Equal(true, checkbox.Properties["checked"]);
    }

    [Fact]
    public void Dashboard_if_else_if_else_chain_switches_branches()
    {
        var d = new Dashboard();
        App.Mount(d, "#app");
        Assert.NotNull(Dom.Query("p", Has("zero")));
        Assert.Null(Dom.Query("em"));

        d.Level.Value = 2;
        Assert.Null(Dom.Query("p", Has("zero")));
        Assert.Equal("<p class=\"few\">few: 2</p>", Dom.Query("p", Has("few"))!.ToHtml());
        Assert.NotNull(Dom.Query("em"));

        d.Level.Value = 1;
        Assert.Equal("<p class=\"few\">few: 1</p>", Dom.Query("p", Has("few"))!.ToHtml());

        d.Level.Value = 5;
        Assert.Null(Dom.Query("p", Has("few")));
        Assert.NotNull(Dom.Query("p", Has("many")));
    }

    [Fact]
    public void Dashboard_foreach_renders_keyed_items_from_signal_and_list()
    {
        var d = new Dashboard();
        d.Items.Value = new[] { new TemplateItem(1, "One", false), new TemplateItem(2, "Two", true) };
        App.Mount(d, "#app");

        Assert.Equal(
            "<ul><li class=\"item open\">One</li><li class=\"item done\">Two</li><!----></ul>",
            Dom.Query("ul")!.ToHtml());
        Assert.Equal("<ol><li>a</li><li>b</li><!----></ol>", Dom.Query("ol")!.ToHtml());

        var two = Dom.Query("li", n => n.Children.Count > 0 && n.Children[0].Text == "Two")!;
        d.Items.Value = new[] { new TemplateItem(2, "Two", true), new TemplateItem(3, "Three", false) };

        // Same key → same DOM node.
        Assert.Same(two, Dom.Query("li", n => n.Children.Count > 0 && n.Children[0].Text == "Two"));
        Assert.Equal(
            "<ul><li class=\"item done\">Two</li><li class=\"item open\">Three</li><!----></ul>",
            Dom.Query("ul")!.ToHtml());

        d.Tags.Value = new[] { "c" };
        Assert.Equal("<ol><li>c</li><!----></ol>", Dom.Query("ol")!.ToHtml());
    }

    [Fact]
    public void Splatting_passes_html_attributes_and_events_from_component_tags_to_the_root_element()
    {
        var host = new SplatHost();
        App.Mount(host, "#app");

        var save = Dom.Query("button", n => n.Attributes.ContainsKey("aria-label"))!;
        Assert.Equal(
            "<button aria-label=\"Save\" class=\"btn btn-default w-4\" data-x type=\"submit\">Save</button>",
            save.ToHtml());
        Fire(save, "click");
        Assert.Equal(1, host.Saves.Value);

        // IconButton forwards its attributes to UiButton after adding its own class.
        var icon = Dom.Query("button", n => n.Attributes.GetValueOrDefault("id") == "ib")!;
        Assert.Equal(
            "<button class=\"btn btn-ghost icon big\" id=\"ib\" type=\"button\"><span class=\"i\">*</span></button>",
            icon.ToHtml());
        Fire(icon, "click");
        Assert.Equal(1, host.Icons.Value);

        host.Big.Value = false;
        Assert.Equal("btn btn-ghost icon", icon.Attributes["class"]);

        // On an element: class/style join the element's own, a later static attribute wins over the splat.
        Assert.Equal("<p class=\"static more\" style=\"color:red\" title=\"last\">x</p>", Dom.Query("p")!.ToHtml());
    }

    [Fact]
    public void Generic_component_renders_typed_slot_and_shares_a_bound_signal()
    {
        var host = new DataListHost();
        App.Mount(host, "#app");

        Assert.Equal(
            "<ul aria-busy=\"false\" role=\"listbox\"><li aria-selected=\"false\"><b>Ada</b></li><li aria-selected=\"true\"><b>Bo</b></li><!----></ul>",
            Dom.Query("ul")!.ToHtml());

        Fire(Dom.Query("li")!, "click");
        Assert.Equal("Ada", host.Picked.Value);
        Assert.Equal("true", Dom.Query("li")!.Attributes["aria-selected"]);

        host.Picked.Value = "Bo";
        Assert.Equal("false", Dom.Query("li")!.Attributes["aria-selected"]);
    }

    [Fact]
    public void Bool_attribute_values_render_lowercase_and_inert_toggles()
    {
        var host = new DataListHost();
        App.Mount(host, "#app");
        var box = Dom.Query("input")!;
        Assert.Equal("false", box.Attributes["aria-checked"]);
        Assert.False(box.Attributes.ContainsKey("inert"));

        host.Locked.Value = true;
        Assert.Equal("true", box.Attributes["aria-checked"]);
        Assert.Equal("on", box.Attributes["data-state"]);
        Assert.True(box.Attributes.ContainsKey("inert"));
    }

    [Fact]
    public void Generic_tag_without_its_type_argument_is_an_error()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<div><DataList Items=\"@x\" /></div>", "App", "C:\\p\\", genericComponents: "DataList\tTItem");

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains("TItem=", result.Diagnostic.Message);
    }

    [Fact]
    public void Typeparam_declares_a_generic_class_with_constraints()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Box.nwui", "@typeparam T where T : class\n@typeparam U\n<div>@render(Cell, Value)</div>", "App", "C:\\p\\");

        Assert.Contains("public partial class Box<T, U> : global::NetWasm.UI.Component where T : class", result.Source);
        Assert.Contains("global::NetWasm.UI.TemplateRuntime.Render(", result.Source);
    }

    [Fact]
    public void Splat_in_code_joins_classes_and_attaches_a_listener_per_application()
    {
        var clicks = 0;
        var attributes = new Content[] { Class("extra"), OnClick(() => clicks++) };
        App.Mount(new Lambda(() => Div(
            Button(Class("a"), Splat(attributes, baseClass: "a")),
            Button(Splat(attributes)))), "#app");

        var buttons = Dom.QueryAll("button");
        Assert.Equal("a extra", buttons[0].Attributes["class"]);
        Assert.Equal("extra", buttons[1].Attributes["class"]);
        Fire(buttons[0], "click");
        Fire(buttons[1], "click");
        Assert.Equal(2, clicks);
    }

    [Fact]
    public void Splat_in_code_applies_the_base_class_and_style_when_the_attributes_have_none()
    {
        App.Mount(new Lambda(() => Div(
            Button(Attr("type", "button"), Splat([Attr("id", "x")], baseClass: "btn", baseStyle: "color:red")),
            Button(Splat(null, baseClass: "btn")),
            Button(Splat([], baseStyle: "color:red")))), "#app");

        var buttons = Dom.QueryAll("button");
        Assert.Equal("<button class=\"btn\" id=\"x\" style=\"color:red\" type=\"button\"></button>", buttons[0].ToHtml());
        Assert.Equal("<button class=\"btn\"></button>", buttons[1].ToHtml());
        Assert.Equal("<button style=\"color:red\"></button>", buttons[2].ToHtml());
    }

    [Fact]
    public void Splat_in_code_joins_the_base_class_and_style_with_static_and_dynamic_ones()
    {
        var big = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            Button(Splat([Class("wide"), Attr("style", "margin:0")], baseClass: "btn", baseStyle: "color:red")),
            Button(Splat([Class(() => big.Value ? "big" : null), Attr("style", () => big.Value ? "width:9px" : null)], baseClass: "btn", baseStyle: "color:red")))), "#app");

        var buttons = Dom.QueryAll("button");
        Assert.Equal("btn wide", buttons[0].Attributes["class"]);
        Assert.Equal("color:red;margin:0", buttons[0].Attributes["style"]);
        Assert.Equal("btn big", buttons[1].Attributes["class"]);
        Assert.Equal("color:red;width:9px", buttons[1].Attributes["style"]);

        big.Value = false;
        Assert.Equal("btn", buttons[1].Attributes["class"]);
        Assert.Equal("color:red", buttons[1].Attributes["style"]);
    }

    [Fact]
    public void Splat_in_code_applies_nested_base_classes_and_styles_in_order()
    {
        App.Mount(new Lambda(() => Div(
            Button(Splat([Splat([Attr("id", "x")], baseClass: "inner", baseStyle: "margin:0")], baseClass: "outer", baseStyle: "color:red")),
            Button(Splat([Class("a"), Splat([Class("b")], baseClass: "inner")], baseClass: "outer")))), "#app");

        var buttons = Dom.QueryAll("button");
        Assert.Equal("outer inner", buttons[0].Attributes["class"]);
        Assert.Equal("color:red;margin:0", buttons[0].Attributes["style"]);
        Assert.Equal("outer a inner b", buttons[1].Attributes["class"]);
    }

    [Fact]
    public void Splat_on_a_template_element_does_not_rewrite_its_static_class_and_style_when_the_attributes_add_none()
    {
        App.Mount(new Lambda(() => Div(
            new StyledSplat(),
            new StyledSplat { Attributes = [Attr("id", "x"), Attr("title", "t")] })), "#app");

        var buttons = Dom.QueryAll("button");
        Assert.Equal("<button class=\"btn\" style=\"color:red\" type=\"button\">x</button>", buttons[0].ToHtml());
        Assert.Equal("<button class=\"btn\" id=\"x\" style=\"color:red\" title=\"t\" type=\"button\">x</button>", buttons[1].ToHtml());
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "SetAttribute"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetAttribute" && (l.Detail.Contains(" class=") || l.Detail.Contains(" style=")));
    }

    [Fact]
    public void Splat_on_a_template_element_writes_its_static_class_and_style_once_joined_with_the_attributes()
    {
        var big = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            new StyledSplat { Attributes = [Class("wide")] },
            new StyledSplat { Attributes = [Attr("style", "margin:0"), Class("a"), Class("b")] },
            new StyledSplat { Attributes = [Class(() => big.Value ? "big" : null)] })), "#app");

        var buttons = Dom.QueryAll("button");
        Assert.Equal("btn wide", buttons[0].Attributes["class"]);
        Assert.Equal("color:red", buttons[0].Attributes["style"]);
        Assert.Equal("btn a b", buttons[1].Attributes["class"]);
        Assert.Equal("color:red;margin:0", buttons[1].Attributes["style"]);
        Assert.Equal("btn big", buttons[2].Attributes["class"]);
        Assert.Equal(
            new[] { $"{buttons[0].Id} class='btn wide'", $"{buttons[1].Id} class='btn a b'", $"{buttons[1].Id} style='color:red;margin:0'", $"{buttons[2].Id} class='btn big'" },
            Dom.Log.Where(l => l.Op == "SetAttribute").Select(l => l.Detail).OrderBy(d => d, StringComparer.Ordinal).ToArray());

        Dom.Log.Clear();
        big.Value = false;
        Assert.Equal("btn", buttons[2].Attributes["class"]);
        Assert.Equal(new[] { ("SetAttribute", $"{buttons[2].Id} class='btn'") }, Dom.Log.ToArray());
    }

    [Fact]
    public void Dashboard_components_render_links_and_context()
    {
        Router.Install(new MemoryHistory("/about"));
        App.Mount(new Lambda(() =>
        {
            Provide(Theme, "dark");
            return Div(new Dashboard { Extra = Span(Class("extra"), "!") });
        }), "#app");

        Assert.Equal("<span class=\"badge\">static: 0</span>", Dom.Query("span", Has("badge"))!.ToHtml());
        Assert.NotNull(Dom.Query("span", Has("extra")));
        Assert.Equal("<a class=\"lnk\" href=\"/home\">Home</a>", Dom.Query("a", n => n.Attributes.GetValueOrDefault("href") == "/home")!.ToHtml());
        Assert.Equal("<a class=\"active\" href=\"/about\">About</a>", Dom.Query("a", n => n.Attributes.GetValueOrDefault("href") == "/about")!.ToHtml());
        Assert.Equal("<p class=\"theme\">dark</p>", Dom.Query("p", Has("theme"))!.ToHtml());
    }

    [Fact]
    public void NavLink_joins_the_active_class_with_the_callers_classes()
    {
        var router = Router.Install(new MemoryHistory("/todos"));
        var links = new NavLinks { Extra = new Content[] { Class("x") } };
        App.Mount(links, "#app");
        string ClassOf(int i) => Dom.QueryAll("a")[i].Attributes.GetValueOrDefault("class") ?? "";

        Assert.Equal("nav-item on", ClassOf(0));
        Assert.Equal("nav-item primary", ClassOf(1));
        Assert.Equal("a b x active", ClassOf(2));

        router.Navigate("/about");
        Assert.Equal("nav-item", ClassOf(0));
        Assert.Equal("nav-item primary active", ClassOf(1));
        Assert.Equal("a b x", ClassOf(2));

        links.Tone.Value = "secondary";
        Assert.Equal("nav-item secondary active", ClassOf(1));
    }

    [Fact]
    public void Dashboard_events_use_handlers_and_modifier_flags()
    {
        var d = new Dashboard();
        App.Mount(d, "#app");
        var form = Dom.Query("form")!;
        var link = Dom.Query("a", n => n.Attributes.GetValueOrDefault("href") == "/x")!;

        Assert.Equal((byte)(ListenerFlags.PreventDefault | ListenerFlags.StopPropagation), Assert.Single(form.Listeners).Value.Flags);
        Assert.Equal((byte)ListenerFlags.PreventDefault, Assert.Single(link.Listeners).Value.Flags);

        Fire(form, "submit");
        Fire(link, "click");

        Assert.Equal(1, d.Submitted);
        Assert.Equal("click", d.Clicked);
    }

    [Fact]
    public void ErrorBoundary_in_template_shows_fallback_and_retries()
    {
        App.Mount(new Guarded(), "#app");
        Fire(Dom.Query("button")!, "click");
        Assert.Equal("<main><button class=\"boom\">Count: 1</button><!----></main>", Dom.Html);

        Fire(Dom.Query("button")!, "click");
        Assert.Equal("<main><p class=\"failed\">Failed: boom 2 <button class=\"retry\">Retry</button></p><!----></main>", Dom.Html);

        Fire(Dom.Query("button")!, "click");
        Assert.Equal("<main><button class=\"boom\">Count: 2</button><!----></main>", Dom.Html);
    }

    [Fact]
    public void Suspense_in_template_shows_fallback_until_loaded()
    {
        var loader = new Loader();
        App.Mount(loader, "#app");
        Assert.Equal("<main><p class=\"loading\">Loading…</p><!----></main>", Dom.Html);

        loader.Load.SetResult("Ada");

        Assert.Equal("<main><p class=\"name\">Hello Ada</p><!----></main>", Dom.Html);
    }

    [Fact]
    public void Card_renders_child_content_and_named_slots()
    {
        App.Mount(new CardHost(), "#app");

        var cards = Dom.QueryAll("div", Has("card"));
        Assert.Equal(4, cards.Count);
        Assert.Equal(
            "<div class=\"card\"><h2>Plain</h2><!----><!----><div class=\"body\"><p class=\"msg\">Hello Ada</p>and more</div></div>",
            cards[0].ToHtml());
        Assert.Equal(
            "<div class=\"card\"><h2>Slots</h2><header><em>head Ada</em></header><!----><!----><div class=\"body\"><span><!----></span></div></div>",
            cards[1].ToHtml());
        Assert.Equal(
            "<div class=\"card\"><h2>Empty</h2><!----><!----><div class=\"body\"></div></div>",
            cards[2].ToHtml());
    }

    [Fact]
    public void Card_child_content_stays_reactive_to_the_parent_state()
    {
        var host = new CardHost();
        App.Mount(host, "#app");

        host.Name.Value = "Grace";
        host.Open.Value = true;

        Assert.Equal("<p class=\"msg\">Hello Grace</p>", Dom.Query("p", Has("msg"))!.ToHtml());
        Assert.Equal("<em>head Grace</em>", Dom.Query("em")!.ToHtml());
        Assert.Equal("<i>Grace</i>", Dom.Query("i")!.ToHtml());
        Assert.NotNull(Dom.Query("b", Has("open")));
    }

    [Fact]
    public void Card_child_content_is_released_with_the_component()
    {
        var host = new CardHost();
        App.Mount(host, "#app");
        var italic = Dom.Query("i")!;
        var italicText = italic.Children[0];

        host.Show.Value = false;

        Assert.Null(Dom.Query("i"));
        Assert.False(Dom.Nodes.ContainsKey(italic.Id));
        Assert.False(Dom.Nodes.ContainsKey(italicText.Id));

        host.Name.Value = "Linus";
        host.Show.Value = true;
        Assert.Equal("<i>Linus</i>", Dom.Query("i")!.ToHtml());
    }

    [Fact]
    public void Slot_can_be_built_from_csharp()
    {
        App.Mount(new Lambda(() => Div(new Card
        {
            Title = "C#",
            Header = new Slot(() => Strong("h")),
            ChildContent = new Slot(() => new Content[] { "a", Span("b") }),
        })), "#app");

        Assert.Equal(
            "<div class=\"card\"><h2>C#</h2><header><strong>h</strong></header><!----><!----><div class=\"body\">a<span>b</span></div></div>",
            Dom.Query("div", Has("card"))!.ToHtml());
    }

    [Fact]
    public void Reactive_props_render_values_and_defaults()
    {
        App.Mount(new MeterHost(), "#app");

        var meters = Dom.QueryAll("div");
        Assert.Equal(
            "<div class=\"meter low\" data-level=\"2\"><b>Level of Ada</b>: 2<!----><!----><i class=\"snap\">2</i></div>",
            meters[0].ToHtml());
        Assert.Equal(
            "<div class=\"meter low\" data-level=\"1\"><b>fixed</b>: 1<!----><!----><i class=\"snap\">1</i></div>",
            meters[1].ToHtml());
        Assert.Equal(new[] { "<span>Ada</span>", "<span>literal</span>" }, Dom.QueryAll("span").Where(s => s.Attributes.Count == 0).Select(s => s.ToHtml()));
        Assert.Equal("<span class=\"badge\">plain: 2</span>", Dom.Query("span", Has("badge"))!.ToHtml());
    }

    [Fact]
    public void Reactive_props_follow_the_parent_signals_but_plain_props_do_not()
    {
        var host = new MeterHost();
        App.Mount(host, "#app");

        host.LevelSignal.Value = 5;
        host.NameSignal.Value = "Grace";

        Assert.Equal(
            "<div class=\"meter high\" data-level=\"5\"><b>Level of Grace</b>: 5<em>hot</em><!----><!----><i class=\"snap\">2</i></div>",
            Dom.QueryAll("div")[0].ToHtml());
        Assert.Equal("<span>Grace</span>", Dom.QueryAll("span").First(s => s.Attributes.Count == 0).ToHtml());
        Assert.Equal("<span class=\"badge\">plain: 2</span>", Dom.Query("span", Has("badge"))!.ToHtml());
    }

    [Fact]
    public void Prop_wraps_values_signals_and_getters()
    {
        var signal = new Signal<int>(1);
        Prop<int> fixedValue = 3;
        Prop<int> fromSignal = signal;
        var fromGetter = new Prop<int>(() => signal.Value * 10);

        Assert.False(fixedValue.IsReactive);
        Assert.True(fromSignal.IsReactive);
        Assert.Equal(3, fixedValue.Value);
        signal.Value = 2;
        Assert.Equal(2, fromSignal.Value);
        Assert.Equal(20, fromGetter.Value);
        Assert.Equal("20", fromGetter.ToString());
        int plain = fromSignal;
        Assert.Equal(2, plain);
        Assert.Equal(0, default(Prop<int>).Value);
    }

    [Fact]
    public void Compiler_finds_prop_declarations_and_prop_properties()
    {
        var props = TemplateCompiler.PropsOf(
            "C:\\p\\Widget.nwui",
            "<b>x</b>\n@prop int A = 1;\n@prop List<string> B\n@code {\n public Prop<int> C { get; set; }\n public NetWasm.UI.Prop<bool> D { get; set; }\n public int E { get; set; }\n}\n");

        Assert.Equal(new[] { "Widget.A", "Widget.B", "Widget.C", "Widget.D" }, props.OrderBy(p => p));
    }

    // ---- compiler ----

    // The markup marks an element that C# fills in with a '$' attribute, so one written by hand would move the holes after it.
    [Theory]
    [InlineData("<div $></div>")]
    [InlineData("<div><p $>x</p><b>@Name</b></div>")]
    [InlineData("<div><input class=\"a\" $/></div>")]
    [InlineData("<div><p $=\"x\">x</p></div>")]
    [InlineData("<div><p $ = '@Name'>x</p></div>")]
    [InlineData("<div><Foo $ /></div>")]
    public void An_attribute_named_dollar_is_an_error_at_it(string template)
    {
        var result = TemplateCompiler.Compile("Page.nwui", template, null, null);

        Assert.Null(result.Source);
        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.StartsWith("'$' can't be an attribute", result.Diagnostic.Message);
        Assert.Equal((template.IndexOf('$'), 1), (result.Diagnostic.Span.Start, result.Diagnostic.Span.Length));
    }

    [Theory]
    [InlineData("<p title=\"$\">$ 5</p>")]
    [InlineData("<p data-$=\"x\" $a>x</p>")]
    public void A_dollar_sign_elsewhere_is_text(string template) =>
        Assert.NotNull(TemplateCompiler.Compile("Page.nwui", template, null, null).Source);

    [Theory]
    [InlineData("<div></div><p></p>", "NWUI002", "exactly one root")]
    [InlineData("<div><span></div>", "NWUI001", "Expected '</span>'")]
    [InlineData("<div>", "NWUI001", "never closed")]
    [InlineData("</div>", "NWUI001", "Unexpected closing tag")]
    [InlineData("<div>@ </div>", "NWUI001", "'@@'")]
    [InlineData("<div>@for (;;) { }</div>", "NWUI003", "not supported")]
    [InlineData("<div @foo=\"x\"></div>", "NWUI003", "Unknown directive")]
    [InlineData("<div><Foo @bind=\"x\" /></div>", "NWUI003", "not supported on components")]
    [InlineData("<div @attributes></div>", "NWUI001", "'@attributes' needs a value")]
    [InlineData("<div><Foo><template>x</template></Foo></div>", "NWUI002", "needs slot=")]
    [InlineData("<div><Foo><template slot=\"A\" class=\"x\"></template></Foo></div>", "NWUI003", "only 'slot' and 'context' are")]
    [InlineData("<div><Foo><template slot=\"1a\"></template></Foo></div>", "NWUI001", "not a valid slot name")]
    [InlineData("<div><Foo><template slot=\"A\"></template><template slot=\"A\"></template></Foo></div>", "NWUI002", "more than once")]
    [InlineData("<div><Foo><template slot=\"ChildContent\"></template>x</Foo></div>", "NWUI002", "loose child content")]
    [InlineData("<div><ErrorBoundary><p></p></ErrorBoundary></div>", "NWUI002", "needs a <template slot=\"Fallback\"")]
    [InlineData("<div><ErrorBoundary><p></p><b></b><template slot=\"Fallback\"><i></i></template></ErrorBoundary></div>", "NWUI002", "exactly one root")]
    [InlineData("<div><ErrorBoundary><p></p><template slot=\"Other\"><i></i></template></ErrorBoundary></div>", "NWUI002", "only takes a <template slot=\"Fallback\">")]
    [InlineData("<div><ErrorBoundary><p></p><template slot=\"Fallback\" context=\"1x\"><i></i></template></ErrorBoundary></div>", "NWUI001", "not a valid name")]
    [InlineData("<div><ErrorBoundary x=\"1\"><p></p><template slot=\"Fallback\"><i></i></template></ErrorBoundary></div>", "NWUI003", "not supported on <ErrorBoundary>")]
    [InlineData("<ErrorBoundary><p></p><template slot=\"Fallback\"><i></i></template></ErrorBoundary>", "NWUI002", "wrap it in an element")]
    [InlineData("<div><Suspense><p></p></Suspense></div>", "NWUI002", "needs a <template slot=\"Fallback\">")]
    [InlineData("<div><Suspense><p></p><template slot=\"Other\"><i></i></template></Suspense></div>", "NWUI002", "only takes a <template slot=\"Fallback\">")]
    [InlineData("<div><Suspense x=\"1\"><p></p><template slot=\"Fallback\"><i></i></template></Suspense></div>", "NWUI003", "not supported on <Suspense>")]
    [InlineData("<Suspense><p></p><template slot=\"Fallback\"><i></i></template></Suspense>", "NWUI002", "wrap it in an element")]
    [InlineData("<div><KeepAlive key=\"a\"><p></p></KeepAlive></div>", "NWUI002", "needs key=")]
    [InlineData("<div><KeepAlive key><p></p></KeepAlive></div>", "NWUI002", "needs key=")]
    [InlineData("<div><KeepAlive key=\"x-@a\"><p></p></KeepAlive></div>", "NWUI002", "needs key=")]
    [InlineData("<div><KeepAlive key=\"@a\" max><p></p></KeepAlive></div>", "NWUI002", "must be a whole number")]
    [InlineData("<div><KeepAlive key=\"@a\" context=\"\"><p></p></KeepAlive></div>", "NWUI001", "must name the key")]
    [InlineData("<div><KeepAlive key=\"@a\" context=\"@b\"><p></p></KeepAlive></div>", "NWUI001", "must name the key")]
    [InlineData("<div><KeepAlive key=\"@a\" context=\"a b\"><p></p></KeepAlive></div>", "NWUI001", "must name the key")]
    [InlineData("<div><KeepAlive key=\"@a\" max=\"few\"><p></p></KeepAlive></div>", "NWUI002", "must be a whole number")]
    [InlineData("<div><KeepAlive key=\"@a\" context=\"1x\"><p></p></KeepAlive></div>", "NWUI001", "must name the key")]
    [InlineData("<div><KeepAlive key=\"@a\" class=\"x\"><p></p></KeepAlive></div>", "NWUI003", "not supported on <KeepAlive>")]
    [InlineData("<div><KeepAlive key=\"@a\"></KeepAlive></div>", "NWUI002", "exactly one root")]
    [InlineData("<div><KeepAlive key=\"@a\"><p></p><b></b></KeepAlive></div>", "NWUI002", "exactly one root")]
    [InlineData("<KeepAlive key=\"@a\"><p></p></KeepAlive>", "NWUI002", "wrap it in an element")]
    [InlineData("<div><Lazy piece><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"Reports\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"-reports\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"reports page\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"@name\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"r-@name\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"a12345678901234567890123456789012345678901234567890123456789012345\"><p></p></Lazy></div>", "NWUI002", "must be a constant")]
    [InlineData("<div><Lazy piece=\"a\" fallback=\"x\"><p></p></Lazy></div>", "NWUI003", "not supported on <Lazy>")]
    [InlineData("<div><Lazy piece=\"a\"></Lazy></div>", "NWUI002", "exactly one root")]
    [InlineData("<div><Lazy piece=\"a\"><p></p><b></b></Lazy></div>", "NWUI002", "exactly one root")]
    [InlineData("<div><Lazy piece=\"a\"><p></p><template slot=\"Other\"><i></i></template></Lazy></div>", "NWUI002", "only takes a <template slot=\"Fallback\">")]
    [InlineData("<div><Lazy piece=\"a\"><p></p><template slot=\"Fallback\"><i></i></template><template slot=\"Fallback\"><i></i></template></Lazy></div>", "NWUI002", "more than once")]
    [InlineData("<div><Lazy piece=\"a\"><p></p><template slot=\"Fallback\"><i></i><b></b></template></Lazy></div>", "NWUI002", "exactly one root")]
    [InlineData("<Lazy piece=\"a\"><p></p></Lazy>", "NWUI002", "wrap it in an element")]
    [InlineData("<div>@if (x) { <a></a><b></b> }</div>", "NWUI002", "exactly one root")]
    [InlineData("<div @onclick:preventDefault></div>", "NWUI002", "without an '@onclick' handler")]
    [InlineData("<div @ontouchstart=\"F\" @ontouchstart:passive @ontouchstart:preventDefault></div>", "NWUI002", "both :passive and :preventDefault")]
    [InlineData("<div @onclick=\"F\" @onclick:once></div>", "NWUI003", ":capture, :passive")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:once></div>", "NWUI003", ":preventKeys")]
    [InlineData("<div @onkeydown:preventKeys=\"Home\"></div>", "NWUI002", "without an '@onkeydown' handler")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys></div>", "NWUI001", "needs a list of keys")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys></div>", "NWUI001", "needs a list of keys")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Cmd+K\"></div>", "NWUI003", "Unknown modifier 'Cmd'")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"@Keys.Enter\"></div>", "NWUI003", "not C#")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"@k\"></div>", "NWUI003", "not C#")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"@(Enter)\"></div>", "NWUI003", "not C#")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=@k></div>", "NWUI003", "not C#")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Keys.Enter\"></div>", "NWUI003", "did you mean 'Enter'?")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Enter,Space\"></div>", "NWUI003", "with spaces, not commas")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Enter, Space\"></div>", "NWUI003", "with spaces, not commas")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"enter\"></div>", "NWUI003", "did you mean 'Enter'?")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Space Esc\"></div>", "NWUI003", "did you mean 'Escape'?")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Spacebar\"></div>", "NWUI003", "did you mean 'Space'?")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Ctrl+Del\"></div>", "NWUI003", "did you mean 'Delete'?")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Return\"></div>", "NWUI003", "did you mean 'Enter'?")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Bogus\"></div>", "NWUI003", "no key is called 'Bogus' (the names")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Ctrl + K\"></div>", "NWUI003", "write 'Ctrl+K' without them")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Shift + K\"></div>", "NWUI003", "write 'Shift+K' without them")]
    [InlineData("<div @onkeydown:keys=\"Home\"></div>", "NWUI002", "without an '@onkeydown' handler")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Home\" @onkeydown:keys=\"End\"></div>", "NWUI002", "Duplicate '@onkeydown:keys'")]
    [InlineData("<div @onclick=\"F\" @onclick:keys=\"Enter\"></div>", "NWUI003", "only keydown, keyup and keypress have a key")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"Home\" @onkeydown:preventDefault @onkeydown:passive></div>", "NWUI002", "both :passive and :preventDefault")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys=\"  \"></div>", "NWUI001", "needs a C# value")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:keys=\"@\"></div>", "NWUI001", "needs a list of keys")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys=\"Cmd+K\"></div>", "NWUI003", "Unknown modifier 'Cmd' in the key 'Cmd+K'")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys=\"Home Control+End\"></div>", "NWUI003", "Unknown modifier 'Control'")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys=\"Bogus\u0085Ctrl+x\"></div>", "NWUI003", "separates keys with U+0085")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys=\"Ctrl+x\uFEFFy\"></div>", "NWUI003", "separates keys with U+FEFF")]
    [InlineData("<div @onkeydown=\"F\" @onkeydown:preventKeys=\"Home\" @onkeydown:preventKeys=\"End\"></div>", "NWUI002", "Duplicate '@onkeydown:preventKeys'")]
    [InlineData("<div @ontouchstart=\"F\" @ontouchstart:passive @ontouchstart:preventKeys=\"A\"></div>", "NWUI002", "both :passive and :preventKeys")]
    [InlineData("@if (x) { <a></a> }", "NWUI002", "wrap it in an element")]
    [InlineData("<div>@(a</div>", "NWUI001", "Unbalanced")]
    [InlineData("<div>a &nosuch; b</div>", "NWUI001", "Unknown entity '&nosuch;'")]
    [InlineData("<div title=\"&nosuch;\"></div>", "NWUI001", "Unknown entity")]
    [InlineData("@prop Count\n<div></div>", "NWUI001", "@prop Type Name")]
    [InlineData("@prop int Count =\n<div></div>", "NWUI001", "default value")]
    [InlineData("@inject IApi\n<div></div>", "NWUI001", "@inject Type Name")]
    [InlineData("@inject IApi Api = null\n<div></div>", "NWUI001", "cannot have a default value")]
    [InlineData("<div>@inject IApi Api</div>", "NWUI001", "only allowed at the top level")]
    [InlineData("@typeparam\n<div></div>", "NWUI001", "Expected a name")]
    [InlineData("@typeparam T : class\n<div></div>", "NWUI001", "@typeparam TItem where")]
    [InlineData("@typeparam T\n@typeparam T\n<div></div>", "NWUI001", "more than once")]
    [InlineData("<div><Card><template slot=\"Header\" context=\"@x\"></template></Card></div>", "NWUI001", "'context' must name")]
    [InlineData("<div><Card @bind-=\"x\" /></div>", "NWUI001", "'@bind-' on a component")]
    [InlineData("<div><Card @bind=\"x\" /></div>", "NWUI003", "@bind-<Prop>")]
    public void Compiler_reports_template_errors(string template, string id, string message)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Source);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal(id, result.Diagnostic!.Id);
        Assert.Contains(message, result.Diagnostic.Message);
    }

    [Fact]
    public void Prevent_keys_modifier_passes_the_key_list_with_its_flag()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Keys.nwui",
            "<div @onkeydown=\"F\" @onkeydown:preventKeys=\" +  Ctrl++ Shift+Tab\" @onkeydown:stopPropagation></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("(global::NetWasm.UI.Dom.ListenerFlags)66, \"+ Ctrl++ Shift+Tab\")", result.Source);

        // Without the modifier, nothing changes: no key list and no flag 64.
        var plain = TemplateCompiler.Compile("C:\\p\\Keys.nwui", "<div @onkeydown=\"F\" @onkeydown:preventDefault></div>", "App", "C:\\p\\");
        Assert.Contains("(global::NetWasm.UI.Dom.ListenerFlags)1)", plain.Source);
    }

    [Theory]
    [InlineData("", "ListenerFlags)0)")]
    [InlineData(" @onkeydown:preventDefault", "ListenerFlags)64, \"Enter Ctrl+s\")")]
    [InlineData(" @onkeydown:preventKeys=\"Home\"", "ListenerFlags)64, \"Home\")")]
    [InlineData(" @onkeydown:preventDefault @onkeydown:preventKeys=\"Home\"", "ListenerFlags)64, \"Enter Ctrl+s Home\")")]
    public void Keys_modifier_filters_the_handler_and_limits_prevent_default(string more, string flags)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Keys.nwui", "<div @onkeydown=\"F\" @onkeydown:keys=\" Enter  Ctrl+s\"" + more + "></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("OnKeys(\"Enter Ctrl+s\", ", result.Source);
        Assert.Contains(flags, result.Source);
    }

    // One character is a key of some keyboard, a letter outside the basic plane included.
    [Theory]
    [InlineData("a", "a")]
    [InlineData(", Ctrl+, + Ctrl++ @", ", Ctrl+, + Ctrl++ @")]
    [InlineData("@@ Shift+@", "@ Shift+@")]
    [InlineData("@@", "@")]
    [InlineData("' Ctrl+' a", "' Ctrl+' a")]
    [InlineData("é ß \U0001E922", "é ß \U0001E922")]
    [InlineData("Shift Control AltGraph F1 F24 PageDown MediaPlayPause Dead", "Shift Control AltGraph F1 F24 PageDown MediaPlayPause Dead")]
    public void Keys_modifier_accepts_every_key(string keys, string list)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Keys.nwui", "<div @onkeydown=\"F\" @onkeydown:keys=\"" + keys + "\"></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("OnKeys(\"" + list + "\", ", result.Source);
    }

    // Keys and the template compiler must agree on the names; Space is the one that isn't the key itself.
    [Fact]
    public void Keys_modifier_accepts_the_names_in_Keys()
    {
        foreach (var field in typeof(Keys).GetFields())
        {
            var result = TemplateCompiler.Compile("C:\\p\\Keys.nwui", "<div @onkeydown=\"F\" @onkeydown:keys=\"" + field.Name + "\"></div>", "App", "C:\\p\\");
            Assert.Null(result.Diagnostic);
        }
    }

    [Fact]
    public void Lazy_with_a_piece_is_the_built_in_lazy_view()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><Lazy piece=\"help\"><p></p></Lazy></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("global::NetWasm.UI.Html.Lazy(\"help\", () => { _ = __lazy0; return ", result.Source);
        Assert.Contains("global::NetWasm.UI.Lazy.TemplateScope(__lazy0 => ", result.Source);
    }

    [Theory]
    [InlineData("<div><Lazy piece=\"help\"><p></p></Lazy></div>", "+App.Lazy`0")]                 // a component named Lazy in the template's namespace
    [InlineData("<div><Lazy piece=\"help\"><p></p></Lazy></div>", "-App.Lazy`0|+App.Lazy`0")]     // ... with a code-behind
    [InlineData("<div><Lazy Piece=\"help\"><p></p></Lazy></div>", null)]                          // no piece attribute
    [InlineData("<div><Lazy Delay=\"3\" /></div>", null)]
    [InlineData("<div><Lazy><p></p></Lazy></div>", null)]
    public void A_component_named_Lazy_keeps_working(string template, string? lazyTypes)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", template, "App", "C:\\p\\", lazyTypes: lazyTypes);

        Assert.Null(result.Diagnostic);
        Assert.DoesNotContain("Html.Lazy(", result.Source);
        Assert.Contains("new Lazy", result.Source);
    }

    [Fact]
    public void Compiler_points_errors_at_the_template_position()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<div>\n  <span>\n</div>", "App", "C:\\p\\");

        var lines = result.Diagnostic!.Lines;
        Assert.Equal(2, lines.Start.Line);
        Assert.Equal(0, lines.Start.Character);

        var entity = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<div>\n    a\n    b &oops; &minus;\n</div>", "App", "C:\\p\\");
        Assert.Equal((2, 6), (entity.Diagnostic!.Lines.Start.Line, entity.Diagnostic.Lines.Start.Character));
    }

    [Fact]
    public void Namespace_comes_from_root_namespace_and_folder_or_directive()
    {
        var nested = TemplateCompiler.Compile("C:\\p\\Pages\\Admin\\Home.nwui", "<div></div>", "App", "C:\\p\\");
        Assert.Contains("namespace App.Pages.Admin;", nested.Source);
        Assert.Contains("public partial class Home : global::NetWasm.UI.Component", nested.Source);
        Assert.Equal("Pages.Admin.Home.nwui.g.cs", nested.HintName);

        var explicitNs = TemplateCompiler.Compile("C:\\p\\Pages\\Home.nwui", "@namespace My.Ui\n<div></div>", "App", "C:\\p\\");
        Assert.Contains("namespace My.Ui;", explicitNs.Source);
    }

    [Fact]
    public void Slot_lambdas_name_the_content_array_overload()
    {
        // Slot and Slot<T> each have a Content[] and a Content constructor. A lambda left to overload
        // resolution is bound against both, which doubles compile time per level of nested slots.
        var plain = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><Card>x</Card></div>", "App", "C:\\p\\");
        Assert.Contains(
            "new global::NetWasm.UI.Slot((global::System.Func<global::NetWasm.UI.Content[]>)(() => new global::NetWasm.UI.Content[] {",
            plain.Source);

        var context = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui", "<div><List><template slot=\"Row\" context=\"row\"><b>@row</b></template></List></div>", "App", "C:\\p\\");
        // The slot name and the context name sit between #line directives that map them to the .nwui file.
        Assert.Contains(" = new(global::NetWasm.UI.Content[] (", context.Source);
        Assert.Contains(") => new global::NetWasm.UI.Content[] {", context.Source);
    }

    [Theory]
    [InlineData("<Card>Save</Card>", "Save")]
    [InlineData("<Card>Tom &amp; Jerry</Card>", "Tom & Jerry")]
    [InlineData("<Card>\n    Word wrap\n</Card>", "Word wrap")]   // the template drops white space with a line break around text
    [InlineData("<Card>Say \"hi\"</Card>", "Say \"hi\"")]
    public void Content_that_is_only_text_is_a_text_slot_for_a_SlotText_property(string markup, string text)
    {
        // Slot(string): no lambda, and a component can read Slot.Text (Select shows it as the chosen option's text).
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div>" + markup + "</div>", "App", "C:\\p\\", textSlots: CardTextSlots);

        Assert.Null(result.Diagnostic);
        Assert.Contains("new global::NetWasm.UI.Slot(" + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, true) + ")", result.Source);
        Assert.DoesNotContain("global::System.Func<global::NetWasm.UI.Content[]>", result.Source);
    }

    [Theory]
    [InlineData("<Card>@name</Card>")]
    [InlineData("<Card>Hello @name</Card>")]
    [InlineData("<Card>Save <b>now</b></Card>")]
    [InlineData("<Card><b>Save</b></Card>")]
    [InlineData("<Card>@if (on) { <i>on</i> }</Card>")]
    public void Content_with_more_than_text_stays_a_slot_lambda(string markup)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div>" + markup + "</div>\n@code { string name = \"\"; bool on; }", "App", "C:\\p\\", textSlots: CardTextSlots);

        Assert.Null(result.Diagnostic);
        Assert.Contains("new global::NetWasm.UI.Slot((global::System.Func<global::NetWasm.UI.Content[]>)(() => new global::NetWasm.UI.Content[] {", result.Source);
    }

    [Theory]
    [InlineData("<Card>Save</Card>", null)]                    // no [SlotText] anywhere: the output is as without the feature
    [InlineData("<Card>Save</Card>", "Other.ChildContent")]    // another component's slot
    [InlineData("<Card>Save</Card>", "Card.Header")]           // another slot of the same component
    [InlineData("<Kit.Card>Save</Kit.Card>", "Other.ChildContent")]
    public void Content_that_is_only_text_stays_a_slot_lambda_for_a_slot_not_marked_SlotText(string markup, string? textSlots)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div>" + markup + "</div>", "App", "C:\\p\\", textSlots: textSlots);

        Assert.Null(result.Diagnostic);
        Assert.DoesNotContain("Slot(\"Save\")", result.Source);
        Assert.Contains("new global::NetWasm.UI.Slot((global::System.Func<global::NetWasm.UI.Content[]>)(() => new global::NetWasm.UI.Content[] {", result.Source);
    }

    [Fact]
    public void A_qualified_tag_matches_its_SlotText_property_by_class_name()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><Kit.Card>Save</Kit.Card></div>", "App", "C:\\p\\", textSlots: CardTextSlots);

        Assert.Contains("new global::NetWasm.UI.Slot(\"Save\")", result.Source);
    }

    // Card's slots that read Slot.Text, as the generator finds [SlotText] properties.
    private const string CardTextSlots = "Card.ChildContent|Card.Header";

    [Fact]
    public void A_named_slot_of_only_text_is_a_text_slot_and_a_context_slot_is_not()
    {
        var named = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui", "<div><Card><template slot=\"Header\">Title</template><b>body</b></Card></div>", "App", "C:\\p\\", textSlots: CardTextSlots);
        Assert.Contains("new global::NetWasm.UI.Slot(\"Title\")", named.Source);

        var context = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui", "<div><List><template slot=\"Row\" context=\"row\">Row</template></List></div>", "App", "C:\\p\\", textSlots: "List.Row");
        Assert.DoesNotContain("Slot(\"Row\")", context.Source);
        Assert.Contains(" = new(global::NetWasm.UI.Content[] (", context.Source);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("context")]
    [InlineData("mixed")]
    public void Deeply_nested_slots_compile_in_linear_time(string kind)
    {
        // 20 levels took about 28 s to compile before slot lambdas named their overload (2x per level);
        // now it is tens of milliseconds. The bound is loose so a slow CI machine doesn't fail it.
        const int depth = 20;
        var open = new System.Text.StringBuilder();
        var close = new System.Text.StringBuilder();
        for (var i = 0; i < depth; i++)
        {
            var withContext = kind == "context" || (kind == "mixed" && i % 2 == 1);
            open.Append(withContext ? $"<Lister><template slot=\"Row\" context=\"r{i}\">" : "<Box>");
            close.Insert(0, withContext ? "</template></Lister>" : "</Box>");
        }

        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Box.nwui", "<div>@render(ChildContent)</div>\n@code {\n    public Slot? ChildContent { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Lister.nwui", "<div>@render(Row, 1)</div>\n@code {\n    public Slot<int>? Row { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Deep.nwui", $"<div>{open}<b>x</b>{close}</div>"),
            });
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        watch.Stop();

        Assert.Empty(genDiagnostics);
        Assert.Empty(errors);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Compiling {depth} nested slots took {watch.Elapsed}.");
    }

    [Theory]
    // Every shape of slot property a context slot can fill, and context names used from inner slots.
    [InlineData("public Slot<int> Row { get; set; } = new(_ => new Content[0]);", "<Lister><template slot=\"Row\" context=\"r\"><b>@r</b></template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\"><b>@r</b></template></Lister>")]
    [InlineData("public RowTemplate? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\"><b>@r</b></template></Lister>")]
    [InlineData("public Slot<(int Id, string Name)>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\"><b>@r.Name</b></template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\"><Box><Box><b>@r</b></Box></Box></template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\"><Lister><template slot=\"Row\" context=\"q\"><b>@(r + q)</b></template></Lister></template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\"></template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"@class\"><b>@(@class)</b></template></Lister>")]
    // Control flow inside slots, slots inside control flow, a non-ASCII context name and empty slot bodies.
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"r\">@if (r > 0) {<Box><b>@r</b></Box>} else {<i>none</i>}</template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Box>@foreach (var n in new[] { 1, 2 }) {<Lister><template slot=\"Row\" context=\"r\"><b>@(r + n)</b></template></Lister>}</Box>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Lister><template slot=\"Row\" context=\"größe\"><b>@(größe)</b></template></Lister>")]
    [InlineData("public Slot<int>? Row { get; set; }", "<Box></Box><Box> </Box><Lister><template slot=\"Row\" context=\"r\"> </template></Lister>")]
    public void Context_slots_compile_against_every_slot_property_shape(string rowProperty, string markup)
    {
        // A component whose slot property is a custom class with only the Content[] constructor.
        const string custom = "public sealed class RowTemplate { public RowTemplate(System.Func<int, NetWasm.UI.Content[]> build) => Build = build; public System.Func<int, NetWasm.UI.Content[]> Build { get; } }";
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(custom) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Box.nwui", "<div>@render(ChildContent)</div>\n@code {\n    public Slot? ChildContent { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Lister.nwui", "<div></div>\n@code {\n    " + rowProperty + "\n}\n"),
                new InMemoryText("C:\\p\\User.nwui", "<div>" + markup + "</div>"),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        // context="@class" is refused by the template compiler (a context must be a plain name); the rest compile.
        if (markup.Contains("@class", StringComparison.Ordinal))
        {
            Assert.Contains(genDiagnostics, d => d.Id == "NWUI001");
            return;
        }

        Assert.Empty(genDiagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void A_context_slot_on_a_generic_component_compiles()
    {
        // Picker<string> fills Row (Slot<TItem>); the explicit Content[] return type must not get in the way
        // of TItem flowing into the lambda parameter.
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Picker.nwui", "@typeparam TItem\n<ul>@foreach (var item in Items) {\n<li>@render(Row, item)</li>\n}\n</ul>\n@code {\n    public List<TItem> Items { get; set; } = new();\n    public Slot<TItem>? Row { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\User.nwui", "<div><Picker TItem=\"string\"><template slot=\"Row\" context=\"s\"><b>@s.ToUpperInvariant()</b></template></Picker></div>"),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void A_context_slot_property_must_take_a_content_array_delegate()
    {
        // The explicit Content[] return type is a documented narrowing (CHANGELOG): a property type whose
        // constructor takes a delegate returning something else, such as IEnumerable<Content>, no longer
        // binds. The error is CS8934 and points at the .nwui file.
        const string custom = "public sealed class RowTemplate { public RowTemplate(System.Func<int, System.Collections.Generic.IEnumerable<NetWasm.UI.Content>> build) { } }";
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(custom) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Lister.nwui", "<div></div>\n@code {\n    public RowTemplate? Row { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\User.nwui", "<div><Lister><template slot=\"Row\" context=\"r\"><b>@r</b></template></Lister></div>"),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Contains(errors, e => e.Id == "CS8934");
        Assert.All(errors, e => Assert.Equal("C:\\p\\User.nwui", e.Location.GetMappedLineSpan().Path));
    }

    [Theory]
    [InlineData("<div><Lister><template slot=\"Row\"><b>x</b></template></Lister></div>")]          // a Slot<T> without context
    [InlineData("<div><Box><template slot=\"ChildContent\" context=\"r\"><b>x</b></template></Box></div>")] // context for a plain Slot
    public void Slot_kind_mismatches_still_map_back_to_the_nwui_file(string user)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Box.nwui", "<div>@render(ChildContent)</div>\n@code {\n    public Slot? ChildContent { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Lister.nwui", "<div>@render(Row, 1)</div>\n@code {\n    public Slot<int>? Row { get; set; }\n    public Slot? ChildContent { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\User.nwui", user),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.Equal("C:\\p\\User.nwui", e.Location.GetMappedLineSpan().Path));
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("\n   \n  ", "")]
    [InlineData("  Hello  ", "  Hello  ")]
    [InlineData("\n    Hello\n    world\n  ", "Hello world")]
    [InlineData("Count: ", "Count: ")]
    public void Whitespace_is_collapsed_like_jsx(string raw, string expected) =>
        Assert.Equal(expected, TemplateEmitter.Collapse(raw));

    [Fact]
    public void Csharp_errors_in_templates_map_back_to_the_nwui_file()
    {
        const string template = "<div>\n    <p>@Missing.Value</p>\n</div>\n";
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Oops.nwui", template) });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var error = Assert.Single(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS0103", error.Id);
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\Oops.nwui", mapped.Path);
        Assert.Equal(1, mapped.StartLinePosition.Line);
        Assert.Equal(8, mapped.StartLinePosition.Character);
    }

    [Fact]
    public void Unknown_props_and_slots_map_back_to_the_nwui_file()
    {
        const string user = "<div>\n  <Plain Size=\"1\">\n    <i>x</i>\n  </Plain>\n</div>\n";
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Plain.nwui", "<b>x</b>"),
                new InMemoryText("C:\\p\\User.nwui", user),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var errors = output.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Id, d.Location.GetMappedLineSpan()))
            .OrderBy(e => e.Item2.StartLinePosition.Line)
            .ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal("CS0117", e.Id));
        Assert.All(errors, e => Assert.Equal("C:\\p\\User.nwui", e.Item2.Path));
        Assert.Equal((1, 9), (errors[0].Item2.StartLinePosition.Line, errors[0].Item2.StartLinePosition.Character));
        Assert.Equal((2, 4), (errors[1].Item2.StartLinePosition.Line, errors[1].Item2.StartLinePosition.Character));
    }

    [Fact]
    public void Prop_declaration_errors_map_back_to_the_nwui_file()
    {
        const string template = "<b>@Size</b>\n@prop Nope Size = 1;\n@prop int Other = \"x\";\n";
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Sized.nwui", template) });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var errors = output.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Id, Span: d.Location.GetMappedLineSpan()))
            .OrderBy(e => e.Span.StartLinePosition.Line)
            .ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal("C:\\p\\Sized.nwui", e.Span.Path));
        Assert.Equal(("CS0246", 1, 6), (errors[0].Id, errors[0].Span.StartLinePosition.Line, errors[0].Span.StartLinePosition.Character));
        Assert.Equal(("CS0029", 2, 18), (errors[1].Id, errors[1].Span.StartLinePosition.Line, errors[1].Span.StartLinePosition.Character));
    }

    [Fact]
    public void Only_a_single_parameterized_constructor_is_injected()
    {
        const string components = """
            namespace Lib.Api { public interface IClock { } }
            public sealed class One(Lib.Api.IClock clock) : NetWasm.UI.Component
            {
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("1");
            }

            public sealed class Both : NetWasm.UI.Component
            {
                public Both() { }
                public Both(Lib.Api.IClock clock) { }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("2");
            }

            public sealed class NotAComponent(int x) { }
            """;
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(components) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Host.nwui",             "<div><One /><Both /></div>") });

        var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var source = Assert.Single(run.GetRunResult().GeneratedTrees).ToString();
        // The tag name is mapped to the template (#line), so compare the code without line directives and spaces.
        Assert.Contains(Compact("new One(global::NetWasm.UI.Html.Inject<global::Lib.Api.IClock>()) {"), Compact(source));
        Assert.Contains(Compact("new Both {"), Compact(source));
    }

    [Fact]
    public void Generator_reports_template_errors_as_diagnostics()
    {
        var compilation = CSharpCompilation.Create("T", Array.Empty<SyntaxTree>(), References());
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Bad.nwui", "<div>\n<p></div>") });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        var d = Assert.Single(diagnostics);
        Assert.Equal("NWUI001", d.Id);
        Assert.Equal("C:\\p\\Bad.nwui", d.Location.GetLineSpan().Path);
        Assert.Equal(1, d.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public void Native_elements_compile_to_a_shared_static_template()
    {
        const string template =
            "<ul class=\"a &amp; b\" @onclick=\"Go\">\n" +
            "  <li title=\"x &quot;y&quot;\">1 &lt; 2 @Count</li>\n" +
            "  <li><input value=\"v\"><br><Item /> tail</li>\n" +
            "  @if (Show) {\n    <li>yes</li>\n  }\n" +
            "</ul>";
        var result = TemplateCompiler.Compile("C:\\p\\List.nwui", template, "App", "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!;

        Assert.Contains(
            "global::NetWasm.UI.Template __nwT0 = new(\"<ul class=\\\"a &amp; b\\\">" +
            "<li title=\\\"x &quot;y&quot;\\\">1 &lt; 2 <!--$--></li>" +
            "<li><input $><br><!--@--> tail</li></ul>\", \"ul,$,input,@\");",
            source);
        Assert.Contains("global::NetWasm.UI.Template __nwT1 = new(\"<li>yes</li>\", \"li\");", source);
        Assert.Contains("__nwT0.Clone().With(0, ", source);
        Assert.Contains(".Text(1, () => ", source);
        Assert.Contains(".With(2, ", source);
        Assert.Contains(".With(3, ", source);
        Assert.Contains(".Root", source);
    }

    // The generator lists the holes as it writes the markup, so text that only looks like one is not a hole.
    [Theory]
    [InlineData("<div title=\"a <b $ c\"><p data-x='<!--$-->' class=\"@C\">@T</p></div>", "div,p,$")]
    [InlineData("<div title=\"<!--@-->\">1 &lt;b $&gt; &lt;!--$--&gt;<i>@T</i></div>", "div,$")]
    [InlineData("<div><hr><img alt=\"x\" src=\"@C\"><br/>@T</div>", "div,img,$")]
    [InlineData("<div><textarea title=\"a\">@T</textarea><b>@T</b></div>", "div,textarea,$")]
    [InlineData("<svg><foreignObject class=\"@C\"><p>@T</p></foreignObject></svg>", "svg,foreignobject,$")]
    [InlineData("<p>plain</p>", "p")]
    public void Generated_hole_lists_are_the_holes_of_the_markup(string template, string holes)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Holes.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("\", \"" + holes + "\");", result.Source);
        Assert.Equal(1, TemplateHoles.AssertMatchTheMarkup(result.Source!));
    }

    [Fact]
    public void A_foreach_over_an_element_compiles_to_rows_of_a_template()
    {
        const string template =
            "<ul>\n" +
            "  @foreach (var item in Items) {\n" +
            "    <li @key=\"item.Id\" class=\"@(item.On ? \"on\" : null)\">@item.Name <a @onclick=\"() => Pick(item)\" @onclick:preventDefault>go</a>" +
            "<input @bind=\"item.Text\" @onfocus=\"Focus\"><Badge Label=\"@item.Name\" /></li>\n" +
            "  }\n" +
            "</ul>";
        var result = TemplateCompiler.Compile("C:\\p\\List.nwui", template, "App", "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!;

        // The delegated handler is a listener of the template; its modifier is the listener's flags.
        Assert.Contains(".Listen(2, \"click\", (global::NetWasm.UI.Dom.ListenerFlags)1);", source);
        Assert.DoesNotContain("On(\"click\"", source);
        Assert.Contains("global::NetWasm.UI.TemplateRuntime.Rows(() => ", source);
        // Two slots: the bound class and the text. They are written by one function of the row.
        Assert.Contains(", __nwT1, 2, (__nwRow, item) => __nwRow.Instance.With(3, ", source);
        Assert.Contains("(__nwRow, item) => { __nwRow.Attr(0, 0, \"class\", global::NetWasm.UI.TemplateRuntime.AttrStr(", source);
        Assert.Contains("__nwRow.Text(1, 1, ", source);
        Assert.Contains("(__nwRow, item, __nwSlot, __nwEvent) => { switch (__nwSlot) { case 0: global::NetWasm.UI.TemplateRuntime.Invoke(", source);
        // What is not a plain binding or a delegated handler stays content of each row (@bind without model binding
        // is Html.Bind, as before).
        Assert.Contains("global::NetWasm.UI.Html.Bind(", source);
        Assert.Contains("global::NetWasm.UI.Html.On(\"focus\", ", source);
        Assert.Contains(Compact("new Badge {"), Compact(source));
        Assert.DoesNotContain("TemplateRuntime.Each(", source);
    }

    [Fact]
    public void Capture_and_passive_handlers_in_rows_are_not_template_listeners()
    {
        const string template =
            "<ul>\n  @foreach (var item in Items) {\n    <li @key=\"item\" @onclick=\"Pick\" @onclick:capture @onpointerdown=\"Drag\" @onpointerdown:passive>x</li>\n  }\n</ul>";
        var result = TemplateCompiler.Compile("C:\\p\\List.nwui", template, "App", "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!;

        Assert.DoesNotContain(".Listen(", source);
        Assert.Contains("On(\"click\", ", source);
        Assert.Contains("(global::NetWasm.UI.Dom.ListenerFlags)8)", source);
        Assert.Contains("(global::NetWasm.UI.Dom.ListenerFlags)16)", source);
    }

    [Theory]
    [InlineData("<div>\n  @if (Open) animate-exit {\n    <p>x</p>\n  }\n</div>", ").AnimateExit()")]
    [InlineData("<div>\n  @if (A) animate-exit {\n    <p>a</p>\n  } else if (B) {\n    <p>b</p>\n  } else {\n    <p>c</p>\n  }\n</div>", "AnimatedChain(() => ")]
    [InlineData("<ul>\n  @foreach (var item in Items) animate-exit {\n    <li @key=\"item\">x</li>\n  }\n</ul>", ").AnimateExit()")]
    [InlineData("<ul>\n  @foreach (var item in Items) animate-exit {\n    <li @key=\"item\"><Card /></li>\n  }\n</ul>", ").AnimateExit()")]
    public void Animate_exit_after_a_block_header_animates_removed_content(string template, string expected)
    {
        var result = TemplateCompiler.Compile("C:\\p\\List.nwui", template, "App", "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains(expected, result.Source!);

        var plain = TemplateCompiler.Compile("C:\\p\\List.nwui", template.Replace(" animate-exit", ""), "App", "C:\\p\\");
        Assert.DoesNotContain("AnimateExit", plain.Source!);
        Assert.DoesNotContain("AnimatedChain", plain.Source!);
    }

    [Fact]
    public void A_foreach_with_a_typed_variable_types_every_row_parameter()
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\List.nwui",
            "<ul>\n  @foreach (Item item in Items) {\n    <li @onclick=\"Pick\">@item.Name</li>\n  }\n</ul>",
            "App",
            "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!;

        Assert.Contains(", __nwT1, 1, null, (global::NetWasm.UI.TemplateRow __nwRow, Item item) => { __nwRow.Text(0, 1, ", source);
        Assert.Contains("(global::NetWasm.UI.TemplateRow __nwRow, Item item, int __nwSlot, global::NetWasm.UI.DomEvent __nwEvent) => { switch (__nwSlot) { ", source);
    }

    [Fact]
    public void A_static_class_given_twice_keeps_writing_the_joined_base_class()
    {
        // The markup keeps only the first class attribute, so the splat has to write its base class itself.
        var twice = TemplateCompiler.Compile("C:\\p\\P.nwui", "<p CLASS=\"b\" class=\"a\" @attributes=\"Extra\">x</p>", "App", "C:\\p\\");
        Assert.Null(twice.Diagnostic?.Message);
        Assert.Contains("global::NetWasm.UI.Html.Splat(", twice.Source!);
        Assert.DoesNotContain("global::NetWasm.UI.TemplateRuntime.Splat(", twice.Source!);

        var once = TemplateCompiler.Compile("C:\\p\\P.nwui", "<p class=\"a\" @attributes=\"Extra\">x</p>", "App", "C:\\p\\");
        Assert.Null(once.Diagnostic?.Message);
        Assert.Contains("global::NetWasm.UI.TemplateRuntime.Splat(new global::NetWasm.UI.Content[] { global::NetWasm.UI.Html.Splat(", once.Source!);
    }

    [Fact]
    public void A_foreach_row_with_attribute_splatting_or_a_component_body_is_emitted_as_before()
    {
        var splat = TemplateCompiler.Compile(
            "C:\\p\\List.nwui",
            "<ul>\n  @foreach (var item in Items) {\n    <li @attributes=\"Extra\" title=\"@item.Name\" @onclick=\"Pick\">x</li>\n  }\n</ul>",
            "App",
            "C:\\p\\");
        Assert.Null(splat.Diagnostic?.Message);
        // Source order decides between a splat and the element's own attributes, so they stay together.
        Assert.DoesNotContain(".Listen(", splat.Source!);
        Assert.DoesNotContain("__nwRow.Attr(", splat.Source!);
        Assert.Contains("__nwRow.Instance.With(0, global::NetWasm.UI.Html.Splat(", splat.Source!);

        var component = TemplateCompiler.Compile(
            "C:\\p\\List.nwui",
            "<ul>\n  @foreach (var item in Items) {\n    <Badge Label=\"@item.Name\" />\n  }\n</ul>",
            "App",
            "C:\\p\\");
        Assert.Null(component.Diagnostic?.Message);
        Assert.Contains("global::NetWasm.UI.TemplateRuntime.Each(() => ", component.Source!);
    }

    [Fact]
    public void Foreach_rows_bind_listen_and_follow_their_items()
    {
        var view = new RowEvents();
        App.Mount(view, "#app");
        view.Entries.Value = [new(1, "Ada"), new(2, "Bo")];

        Assert.Equal(
            "<ul><li data-id=\"1\"><a class=\"pick\">Ada</a><a class=\"key\">k</a><a class=\"go\" href=\"/x\">go</a><input class=\"edit\"></li>" +
            "<li data-id=\"2\"><a class=\"pick\">Bo</a><a class=\"key\">k</a><a class=\"go\" href=\"/x\">go</a><input class=\"edit\"></li><!----></ul>",
            Dom.Query("ul")!.ToHtml());
        // Click and keydown are listeners of the template; only focus, which the host does not delegate, is added per row.
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "AddListener"));
        Assert.All(Dom.Log.Where(l => l.Op == "AddListener"), l => Assert.Contains(" focus ", l.Detail));

        var rows = Dom.QueryAll("li");
        Fire(Dom.QueryAll("a", Has("pick"))[1], "click");
        Assert.Equal(2, view.Picked.Value);
        Assert.Equal("on", rows[1].Attributes["class"]);
        Assert.False(rows[0].Attributes.ContainsKey("class"));

        Fire(Dom.QueryAll("a", Has("key"))[0], new DomEvent("keydown", key: "x"));
        Assert.Equal(["Adax"], view.Keys);

        var go = Dom.QueryAll("a", Has("go"))[0];
        Fire(go, "click");
        Assert.Equal(1, view.Went);
        Assert.Equal((byte)ListenerFlags.PreventDefault, go.RowListeners.Single().Flags);

        Fire(Dom.QueryAll("input")[1], "focus");
        Assert.Equal(2, view.Focused.Value);

        // A new object for the second key: its row shows it and hands it to every handler. The row has a handler
        // that was added for the old object (focus), so it is built again; the first row's object is the same and
        // the row stays.
        view.Entries.Value = [view.Entries.Value[0], new(2, "Bob")];
        Assert.Same(rows[0], Dom.QueryAll("li")[0]);
        Assert.NotSame(rows[1], Dom.QueryAll("li")[1]);
        Assert.Equal("Bob", Dom.QueryAll("a", Has("pick"))[1].Children[0].Text);
        Fire(Dom.QueryAll("a", Has("key"))[1], new DomEvent("keydown", key: "q"));
        Assert.Equal(["Adax", "Bobq"], view.Keys);
        view.Focused.Value = 0;
        Fire(Dom.QueryAll("input")[1], "focus");
        Assert.Equal(2, view.Focused.Value);
    }

    [Fact]
    public void A_foreach_row_with_a_component_is_built_again_when_its_key_gets_a_new_item()
    {
        var view = new RowBadges();
        App.Mount(view, "#app");
        var ada = new RowBadges.Entry(1, "Ada", 3);
        view.Entries.Value = [ada, new(2, "Bo", 5)];
        var rows = Dom.QueryAll("li");
        Assert.Equal(
            "<ul><li><a>Ada</a><span class=\"badge\">Ada: 3</span></li><li><a>Bo</a><span class=\"badge\">Bo: 5</span></li><!----></ul>",
            Dom.Query("ul")!.ToHtml());

        // The same keys; the second one has a new object, as after a refetch.
        view.Entries.Value = [ada, new(2, "Bob", 6)];

        // The component's properties were set once, for the old object, so the row is built again for the new one.
        Assert.Equal(
            "<ul><li><a>Ada</a><span class=\"badge\">Ada: 3</span></li><li><a>Bob</a><span class=\"badge\">Bob: 6</span></li><!----></ul>",
            Dom.Query("ul")!.ToHtml());
        Assert.Same(rows[0], Dom.QueryAll("li")[0]);
        Assert.NotSame(rows[1], Dom.QueryAll("li")[1]);

        Fire(Dom.QueryAll("a")[1], "click");
        Assert.Equal("Bob", view.Picked.Value);
    }

    private static Func<FakeDomHost.FakeNode, bool> Has(string cls) =>
        n => n.Attributes.GetValueOrDefault("class") == cls;

    private static List<MetadataReference> References()
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        return refs;
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }
}

public class TemplateRuntimeStrTests
{
    [Fact]
    public void Str_formats_numbers_with_the_invariant_culture()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("sv-SE");
        try
        {
            Assert.Equal("1.5", TemplateRuntime.Str(1.5));
            Assert.Equal("2.25", TemplateRuntime.Str(2.25f));
            Assert.Equal("3.75", TemplateRuntime.Str(3.75m));
            Assert.Equal("-1234", TemplateRuntime.Str(-1234));
            Assert.Equal("True", TemplateRuntime.Str(true));
            Assert.Equal("x", TemplateRuntime.Str("x"));
            Assert.Equal("x", TemplateRuntime.Str<object>("x"));
            Assert.Null(TemplateRuntime.Str<string?>(null));
            Assert.Null(TemplateRuntime.Str<int?>(null));
            Assert.Equal("7", TemplateRuntime.Str<int?>(7));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }
}
