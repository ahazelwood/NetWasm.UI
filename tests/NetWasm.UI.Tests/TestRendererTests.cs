using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class TestRendererTests
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string HtmlNamespace = "http://www.w3.org/1999/xhtml";

    [Fact]
    public void Rows_and_blocks_inside_svg_are_svg_elements_and_foreign_object_switches_back()
    {
        var chart = new Chart();
        using var r = TestRenderer.Render(chart);

        Assert.Equal(SvgNamespace, r.Find("svg").NamespaceUri);
        Assert.Equal(SvgNamespace, r.Find("g.dots").NamespaceUri);
        Assert.Equal(3, r.FindAll("g.dots circle").Count);
        Assert.All(r.FindAll("circle"), c => Assert.Equal(SvgNamespace, c.NamespaceUri));
        Assert.Equal(SvgNamespace, r.Find("rect.frame").NamespaceUri);
        Assert.Equal(HtmlNamespace, r.Find("div.note").NamespaceUri);
        Assert.Equal(HtmlNamespace, r.Find("figure").NamespaceUri);

        // A component inside the <svg> whose own root is an <svg> (the documented way) renders SVG elements.
        Assert.Equal(SvgNamespace, r.Find("svg.spark").NamespaceUri);
        Assert.Equal(SvgNamespace, r.Find("circle.spark-dot").NamespaceUri);

        // The same markup is an SVG <a> inside the <svg> and an HTML <a> outside it.
        var links = r.FindAll("a");
        Assert.Equal(2, links.Count);
        Assert.Equal(SvgNamespace, links[0].NamespaceUri);
        Assert.Equal(HtmlNamespace, links[1].NamespaceUri);

        // New rows and a re-shown block keep the namespace.
        chart.Points.Value = new[] { 10, 30, 50, 70, 90 };
        chart.ShowFrame.Value = false;
        chart.ShowFrame.Value = true;
        Assert.Equal(5, r.FindAll("g.dots circle").Count);
        Assert.All(r.FindAll("circle"), c => Assert.Equal(SvgNamespace, c.NamespaceUri));
        Assert.Equal(SvgNamespace, r.Find("rect.frame").NamespaceUri);
    }

    [Fact]
    public void Svg_builder_elements_are_svg_and_el_stays_html()
    {
        using var r = TestRenderer.Render(new Lambda(() => SvgEl("svg", Attr("viewBox", "0 0 10 10"),
            SvgEl("circle", Attr("r", "4")),
            SvgEl("foreignObject", El("p", "html")))));

        Assert.Equal(SvgNamespace, r.Find("svg").NamespaceUri);
        Assert.Equal(SvgNamespace, r.Find("circle").NamespaceUri);
        Assert.Equal(HtmlNamespace, r.Find("p").NamespaceUri);
    }

    [Fact]
    public void Field_attributes_in_a_template_wire_a_number_input()
    {
        var view = new AgeForm();
        using var r = TestRenderer.Render(view);
        var input = r.Find("input");
        Assert.Equal(view.Age.Id, input.GetAttribute("id"));
        Assert.Equal(view.Age.Id, r.Find("label").GetAttribute("for"));

        r.Input(input, "12");
        view.Form.Submit(() => { });

        Assert.Equal(12, view.Age.Value);
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal(view.Age.ErrorId, input.GetAttribute("aria-describedby"));
        Assert.Equal("Must be 18 or over", r.Find(".field-error").Text);
        Assert.Equal(input.GetAttribute("id"), r.Focused?.GetAttribute("id"));
    }

    [Fact]
    public void An_id_written_on_an_input_bound_to_a_field_becomes_the_field_id()
    {
        var view = new FieldIds();
        using var r = TestRenderer.Render(view);
        var email = r.Find("#email");

        // The field takes the id, so the label above the input points at it.
        Assert.Equal("email", view.Email.Id);
        Assert.Equal("email", r.Find("label").GetAttribute("for"));

        // The error message and aria-describedby follow it.
        view.Form.Submit(() => { });
        Assert.Equal("email-error", r.Find(".field-error").GetAttribute("id"));
        Assert.Equal("email-error", email.GetAttribute("aria-describedby"));

        // A signal keeps its id.
        Assert.Equal("draft", r.Find("#draft").GetAttribute("id"));
    }

    [Fact]
    public void Written_ids_in_switch_cases_become_field_ids_while_their_case_is_shown()
    {
        var view = new SwitchBinds();
        using var r = TestRenderer.Render(view);

        // A field case: the written id is the field's, the label after the input gets it, and the value binds.
        Assert.Equal("name", view.Name.Id);
        Assert.Equal("name", r.Find("label.lf").GetAttribute("for"));
        r.Input(r.Find("#name"), "Ada");
        Assert.Equal("Ada", view.Name.Value);

        // A signal case: the old input is gone, the new one binds both ways.
        view.Mode.Value = "signal";
        Assert.Empty(r.FindAll("#name"));
        r.Input(r.Find("#text"), "typed");
        Assert.Equal("typed", view.Text.Value);
        view.Text.Value = "outside";
        Assert.Equal("outside", r.Find("#text").Value);

        // Another case writes the same id on another field: that field takes it.
        view.Mode.Value = "same";
        Assert.Equal("name", view.Other.Id);
        Assert.Single(r.FindAll("#name"));
        r.Input(r.Find("#name"), "Grace");
        Assert.Equal("Grace", view.Other.Value);
        Assert.Equal("Ada", view.Name.Value);

        // Rows of a @foreach in a case keep their own ids.
        view.Mode.Value = "rows";
        var rows = r.FindAll("li input");
        Assert.Equal(2, rows.Count);
        Assert.NotEqual(rows[0].GetAttribute("id"), rows[1].GetAttribute("id"));
        Assert.Empty(r.FindAll("#row"));
        r.Input(rows[1], "second");
        Assert.Equal("second", view.Rows[1].Value);

        // Back to the field case: the input is built again with the field's value and id.
        view.Mode.Value = "field";
        Assert.Equal("Ada", r.Find("#name").Value);
        Assert.Equal("name", r.Find("label.lf").GetAttribute("for"));
    }

    [Fact]
    public void The_written_id_replaces_one_set_in_OnInit()
    {
        var view = new FieldIds();
        using var r = TestRenderer.Render(view);

        Assert.Equal("email", view.Email.Id);
        Assert.Empty(r.FindAll("#set-in-on-init"));
    }

    [Fact]
    public void An_id_that_isnt_literal_is_the_inputs_and_the_field_keeps_its_own()
    {
        var view = new FieldIds();
        using var r = TestRenderer.Render(view);

        // Only a literal id is given to the field; the field's id, set as the input is bound, is the input's.
        Assert.NotEqual("dyn", view.Dynamic.Id);
        Assert.Equal(view.Dynamic.Id, r.Find(".dynamic").GetAttribute("id"));
    }

    [Fact]
    public void Inside_if_and_a_components_content_the_written_id_is_the_fields()
    {
        var view = new FieldIds();
        using var r = TestRenderer.Render(view);

        Assert.Equal("nick", view.Nick.Id);
        Assert.Equal("nick", r.Find("label.nick").GetAttribute("for"));
        Assert.Equal("city", view.City.Id);
        Assert.Single(r.FindAll("#city"));
    }

    [Fact]
    public void Inside_foreach_each_rows_field_keeps_an_id_of_its_own()
    {
        var view = new FieldIds();
        using var r = TestRenderer.Render(view);

        foreach (var (fields, written, rows) in new[]
        {
            (view.Extra, "extra", ".extra"),
            (view.More, "more", ".more"),
            (view.Notes, "note", ".note"),
            (view.Carded, "carded", ".card"),
        })
        {
            Assert.NotEqual(fields[0].Id, fields[1].Id);
            Assert.Empty(r.FindAll("#" + written));
            for (var i = 0; i < fields.Count; i++)
            {
                Assert.NotEqual(written, fields[i].Id);
                Assert.Single(r.FindAll("#" + fields[i].Id));
            }
        }

        // Each row's label points at its own input.
        var extraRows = r.FindAll(".extra");
        Assert.Equal(2, extraRows.Count);
        for (var i = 0; i < extraRows.Count; i++)
        {
            Assert.Equal(view.Extra[i].Id, extraRows[i].Find("label").GetAttribute("for"));
            Assert.Equal(view.Extra[i].Id, extraRows[i].Find("input").GetAttribute("id"));
        }

        var moreRows = r.FindAll(".more");
        for (var i = 0; i < moreRows.Count; i++)
        {
            Assert.Equal(view.More[i].Id, moreRows[i].Find("label").GetAttribute("for"));
        }
    }

    [Fact]
    public void A_component_used_twice_gives_both_inputs_the_id_its_template_writes()
    {
        // Documented in docs/forms.md: an id written in a component's template must be unique on the page.
        using var r = TestRenderer.Render(new EmailInputs());

        Assert.Equal(2, r.FindAll("#email-input").Count);
    }

    [Fact]
    public void Finds_and_clicks_through_a_generated_component()
    {
        using var r = TestRenderer.Render(new Clicker());
        var button = r.Find("p.clicker button");
        Assert.Equal("Clicks: 1", button.Text);
        Assert.Empty(r.FindAll("strong"));

        r.Click(button);

        Assert.Equal("Clicks: 2", button.Text);
        Assert.Equal("busy", r.Find(".clicker strong").Text);
    }

    [Fact]
    public void Row_events_reach_the_row_of_the_target()
    {
        var view = new RowEvents();
        using var r = TestRenderer.Render(view);
        view.Entries.Value = [new(1, "Ada"), new(2, "Bo")];

        r.Click(r.FindAll("a.pick")[1]);
        r.KeyDown(r.Find("li[data-id=\"2\"] .key"), "Enter");

        Assert.Equal("on", r.Find("li[data-id=2]").GetAttribute("class"));
        Assert.Null(r.Find("li[data-id=1]").GetAttribute("class"));
        Assert.Equal(["BoEnter"], view.Keys);
    }

    [Fact]
    public void Events_capture_down_then_bubble_up_until_stopped()
    {
        var log = new List<string>();
        using var r = TestRenderer.Render(new Lambda(() =>
            Div(
                Attr("id", "outer"),
                On("click", () => log.Add("outer")),
                On("click", () => log.Add("capture"), ListenerFlags.Capture),
                Button(Attr("id", "go"), On("click", () => log.Add("go"))),
                Button(Attr("id", "stop"), On("click", () => log.Add("stop"), ListenerFlags.StopPropagation)))));

        r.Click(r.Find("#go"));
        Assert.Equal(["capture", "go", "outer"], log);

        log.Clear();
        r.Click(r.Find("#stop"));
        Assert.Equal(["capture", "stop"], log);
    }

    [Fact]
    public void Input_focus_click_outside_and_resize()
    {
        var typed = "";
        bool? inside = null;
        double width = 0;
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var panel = Div(
                Attr("id", "panel"),
                Input(Attr("id", "name"), On("input", e => typed = e.Value)),
                Button(Attr("id", "inner"), "x"));
            OnDocument("click", e => inside = e.Inside, within: panel);
            OnResize(panel, rect => width = rect.Width);
            OnMount(panel.FocusFirst);
            return Div(panel, Button(Attr("id", "outside"), "o"));
        }));

        Assert.Equal("name", r.Focused?.GetAttribute("id"));

        r.Input(r.Find("#name"), "Ada");
        Assert.Equal("Ada", typed);
        Assert.Equal("Ada", r.Find("#name").Value);

        r.Click(r.Find("#inner"));
        Assert.True(inside);
        r.Click(r.Find("#outside"));
        Assert.False(inside);

        r.SetRect(r.Find("#panel"), new Rect(0, 0, 200, 50));
        Assert.Equal(200, width);
    }

    [Fact]
    public void ScrollWindow_fires_scroll_at_the_window_with_the_page_position()
    {
        var seen = new List<ScrollPosition?>();
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", e => seen.Add(e.Scroll), ListenerFlags.Passive | ListenerFlags.ScrollPosition);
            return Button(Id("down"), OnClick(() => Html.ScrollWindowBy(0, 30)));
        }));

        r.ScrollWindow(0, 500, clientHeight: 700, scrollHeight: 4000);

        Assert.Equal(new ScrollPosition(0, 500, 0, 4000, 0, 700), Assert.Single(seen));
        r.Click(r.Find("#down"));
        Assert.Equal(530, r.WindowScrollTop);
    }

    [Fact]
    public void Scroll_fires_scroll_at_the_element_with_its_position()
    {
        var seen = new List<ScrollPosition?>();
        var parentScrolls = 0;
        Element? box = null;
        using var r = TestRenderer.Render(new Lambda(() => Div(
            On("scroll", () => parentScrolls++),
            Button(Id("up"), OnClick(() => box!.ScrollBy(0, -50))),
            box = Div(Id("box"), On("scroll", e => seen.Add(e.Scroll), ListenerFlags.Passive | ListenerFlags.ScrollPosition)))));
        var el = r.Find("#box");
        r.SetRect(el, new Rect(0, 0, 300, 400));

        r.Scroll(el, 0, 250);

        Assert.Equal(new ScrollPosition(0, 250, 0, 0, 300, 400), Assert.Single(seen));
        Assert.Equal(0, parentScrolls);
        Assert.Equal(250, el.ScrollTop);

        // The app's own scroll moves it too, without an event (as a programmatic scroll fires one later in a browser).
        r.Click(r.Find("#up"));
        Assert.Equal(200, el.ScrollTop);
        Assert.Equal(0, el.ScrollLeft);
    }

    [Fact]
    public void Scrolling_takes_left_before_top_as_ScrollTo_does()
    {
        ScrollPosition? page = null, box = null;
        Element? node = null;
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", e => page = e.Scroll, ListenerFlags.Passive | ListenerFlags.ScrollPosition);
            return node = Div(Id("box"), On("scroll", e => box = e.Scroll, ListenerFlags.Passive | ListenerFlags.ScrollPosition));
        }));
        var el = r.Find("#box");

        r.Scroll(el, 20, 300);
        Assert.Equal((20, 300), (box!.Value.Left, box.Value.Top));
        Assert.Equal((20, 300), (el.ScrollLeft, el.ScrollTop));
        Scheduler.Batch(() => node!.ScrollTo(30, 400));
        Assert.Equal((30, 400), (el.ScrollLeft, el.ScrollTop));

        r.ScrollWindow(40, 500, clientHeight: 700);
        Assert.Equal((40, 500), (page!.Value.Left, page.Value.Top));
        Assert.Equal((40, 500), (r.WindowScrollLeft, r.WindowScrollTop));
    }

    [Fact]
    public void An_elements_scroll_runs_capture_listeners_from_the_window_down_then_its_own_and_does_not_bubble()
    {
        // As in a browser: an element's scroll doesn't bubble, but capture listeners on the window, the document and
        // its ancestors see it first (AnchoredPanel follows scrolling anywhere on the page this way).
        var seen = new List<string>();
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", _ => seen.Add("window capture"), ListenerFlags.Capture | ListenerFlags.Passive);
            OnWindow("scroll", _ => seen.Add("window"), ListenerFlags.Passive);
            OnDocument("scroll", _ => seen.Add("document capture"), ListenerFlags.Capture);
            OnDocument("scroll", _ => seen.Add("document"));
            return Div(
                On("scroll", _ => seen.Add("outer capture"), ListenerFlags.Capture),
                On("scroll", _ => seen.Add("outer")),
                Div(
                    On("scroll", _ => seen.Add("inner capture"), ListenerFlags.Capture),
                    Div(Id("box"),
                        On("scroll", _ => seen.Add("box"), ListenerFlags.Passive),
                        On("scroll", _ => seen.Add("box capture"), ListenerFlags.Capture))));
        }));

        r.Scroll(r.Find("#box"), 0, 250);

        Assert.Equal(["window capture", "document capture", "outer capture", "inner capture", "box capture", "box"], seen);
    }

    [Theory]
    [InlineData("window", "window")]
    [InlineData("document", "window,document")]
    [InlineData("outer", "window,document,outer")]
    [InlineData("box", "window,document,outer,box")]
    public void A_capture_listener_that_stops_propagation_ends_an_elements_scroll_there(string stopsAt, string expected)
    {
        var seen = new List<string>();
        ListenerFlags Flags(string at) => ListenerFlags.Capture | (at == stopsAt ? ListenerFlags.StopPropagation : 0);
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", _ => seen.Add("window"), Flags("window"));
            OnDocument("scroll", _ => seen.Add("document"), Flags("document"));
            return Div(
                On("scroll", _ => seen.Add("outer"), Flags("outer")),
                Div(Id("box"),
                    On("scroll", _ => seen.Add("box"), Flags("box")),
                    On("scroll", _ => seen.Add("box own"))));
        }));

        r.Scroll(r.Find("#box"), 0, 10);

        Assert.Equal(expected, string.Join(",", seen));
    }

    [Fact]
    public void A_window_capture_listener_with_within_learns_whether_the_scrolled_element_is_inside()
    {
        var inside = new List<bool>();
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var panel = Div(Id("panel"), Div(Id("in")));
            OnWindow("scroll", e => inside.Add(e.Inside), ListenerFlags.Capture | ListenerFlags.Passive, within: panel);
            return Div(panel, Div(Id("out")));
        }));

        r.Scroll(r.Find("#in"), 0, 10);
        r.Scroll(r.Find("#out"), 0, 10);

        Assert.Equal([true, false], inside);
    }

    [Fact]
    public void Scrolling_a_removed_element_throws_and_no_listener_hears_of_it()
    {
        // A removed element can't scroll in a browser: not even the window's capture listeners may see it.
        var visible = new Signal<bool>(true);
        var seen = new List<string>();
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", _ => seen.Add("window capture"), ListenerFlags.Capture | ListenerFlags.Passive);
            return Div(When(() => visible.Value, () => Div(Id("box"), On("scroll", _ => seen.Add("box")))));
        }));
        var box = r.Find("#box");
        visible.Value = false;

        Assert.Throws<InvalidOperationException>(() => r.Scroll(box, 0, 10));
        Assert.Empty(seen);
    }

    [Theory]
    [InlineData("window")]
    [InlineData("document")]
    public void A_capture_listener_that_removes_the_scrolled_element_leaves_the_rest_of_the_path_to_hear_it(string remover)
    {
        // The path is fixed when the scroll is dispatched: removing the element in a capture listener (and flushing, so
        // it is really gone) doesn't throw, and the ancestors still on the path still hear it. The element's own listeners
        // went with it: removing an element disposes its listeners, in the app as here.
        var visible = new Signal<bool>(true);
        var seen = new List<string>();
        void Remove(string from)
        {
            seen.Add(from);
            if (from == remover)
            {
                visible.Value = false;
                Scheduler.Flush();
            }
        }

        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", _ => Remove("window"), ListenerFlags.Capture | ListenerFlags.Passive);
            OnDocument("scroll", _ => Remove("document"), ListenerFlags.Capture);
            return Div(
                On("scroll", _ => seen.Add("outer capture"), ListenerFlags.Capture),
                When(() => visible.Value, () => Div(Id("box"), On("scroll", _ => seen.Add("box")))));
        }));
        var box = r.Find("#box");

        r.Scroll(box, 0, 10);

        Assert.Equal(["window", "document", "outer capture"], seen);
        Assert.False(box.IsConnected);
    }

    [Fact]
    public void A_listener_without_the_ScrollPosition_flag_gets_no_position_as_in_a_browser()
    {
        var seen = new List<(string From, bool HasPosition)>();
        void See(string from, DomEvent e) => seen.Add((from, e.Scroll is not null));
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnWindow("scroll", e => See("window", e), ListenerFlags.Passive);
            OnWindow("scroll", e => See("window asks", e), ListenerFlags.Passive | ListenerFlags.ScrollPosition);
            OnDocument("scroll", e => See("document", e));
            return Div(Id("box"),
                On("scroll", e => See("box", e), ListenerFlags.Passive),
                On("scroll", e => See("box asks", e), ListenerFlags.Passive | ListenerFlags.ScrollPosition));
        }));

        r.Scroll(r.Find("#box"), 0, 250);
        Assert.Equal([("box", false), ("box asks", true)], seen);

        seen.Clear();
        r.ScrollWindow(0, 500, clientHeight: 700);
        Assert.Equal([("window", false), ("window asks", true)], seen);

        // An event a test makes itself is delivered the same way.
        seen.Clear();
        r.DispatchDocument(new DomEvent("scroll") { Scroll = new ScrollPosition(0, 10, 0, 0, 0, 0) });
        Assert.Equal([("document", false)], seen);
    }

    [Fact]
    public void Removed_elements_disconnect_and_misses_throw()
    {
        var visible = new Signal<bool>(true);
        using (var r = TestRenderer.Render(new Lambda(() => Div(When(() => visible.Value, () => P("x")).AnimateExit()))))
        {
            var p = r.Find("div p");
            Assert.Equal("div", p.Parent?.Tag);
            visible.Value = false;

            Assert.False(p.IsConnected);
            Assert.Throws<InvalidOperationException>(() => r.Click(p));
            Assert.Contains("<div><!----></div>", Assert.Throws<InvalidOperationException>(() => r.Find("p")).Message);
            Assert.Throws<FormatException>(() => r.Find("div > p"));
        }

        // Disposing frees the global renderer for the next one.
        using var next = TestRenderer.Render(new Lambda(() => P("again")));
        Assert.Equal("<p>again</p>", next.Html);
    }

    [Fact]
    public void A_selector_list_finds_each_match_once_in_document_order()
    {
        using var r = TestRenderer.Render(new Lambda(() => Div(
            P(Id("one"), Class("a")), Ul(Li(Id("two"), Attr("title", "a,b"))), P(Id("three")), Span(Id("four"), Class("a")))));

        string Ids(string selector) => string.Join(" ", r.FindAll(selector).Select(e => e.GetAttribute("id")));

        Assert.Equal("one two four", Ids("ul li, .a"));
        Assert.Equal("one two four", Ids(".a,ul li"));
        Assert.Equal("one three four", Ids("p , span.a,p.a"));
        Assert.Equal("two", Ids("[title=\"a,b\"]"));   // a comma in a value separates nothing
        Assert.Equal("one", r.Find("span, p").GetAttribute("id"));
        foreach (var empty in new[] { ",", "p,", "p, ", ",p", "p,,span" })
        {
            Assert.Throws<FormatException>(() => r.FindAll(empty));
        }
    }

    [Fact]
    public void Pseudo_classes_match_nothing_or_throw()
    {
        using var r = TestRenderer.Render(new Lambda(() => Ul(Li(Class("a"), Attr("disabled", ""), "x"))));

        // Read as part of a name, so they match nothing.
        Assert.Empty(r.FindAll(":focus"));
        Assert.Empty(r.FindAll("li:focus"));
        Assert.Empty(r.FindAll(".a:focus"));

        // With parentheses or right after an attribute, they don't parse.
        Assert.Throws<FormatException>(() => r.FindAll("li:not(.b)"));
        Assert.Throws<FormatException>(() => r.FindAll("[disabled]:focus"));
    }

    [Fact]
    public void Netstandard_library_component_traps_and_restores_focus()
    {
        // NwUi.Primitives targets netstandard2.1, so this net10.0 project consumes it unchanged.
        var open = new Signal<bool>(false);
        using var r = TestRenderer.Render(new Lambda(() => Div(
            Button(Attr("id", "opener"), On("click", () => open.Value = true), "open"),
            When(() => open.Value, () => Div(new NetWasm.UI.Primitives.FocusScope
            {
                Trap = true,
                ChildContent = new Slot(() => new Content[]
                {
                    Button(Attr("id", "first"), "first"),
                    Button(Attr("id", "close"), On("click", () => open.Value = false), "close"),
                }),
            })))));

        var opener = r.Find("#opener");
        r.Focus(opener);
        r.Click(opener);
        Assert.Equal("first", r.Focused?.GetAttribute("id"));

        r.Focus(opener);
        Assert.Equal("first", r.Focused?.GetAttribute("id"));

        r.Click(r.Find("#close"));
        Assert.Equal("opener", r.Focused?.GetAttribute("id"));
    }

    [Fact]
    public void Advance_time_runs_due_timers_in_order_and_surfaces_unhandled_errors()
    {
        var log = new Signal<string>("");
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            After(300, () => log.Value += "b");
            After(100, () =>
            {
                log.Value += "a";
                After(100, () => log.Value += "c");
            });
            return P(Text(log));
        }));

        r.AdvanceTime(150);
        Assert.Equal("a", r.Find("p").Text);
        r.AdvanceTime(150);
        Assert.Equal("acb", r.Find("p").Text);

        After(10, () => throw new InvalidOperationException("late"));
        Assert.Equal("late", Assert.Throws<InvalidOperationException>(() => r.AdvanceTime(10)).Message);
    }
}
