using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Slot fallback content (<c>@render(Header) { … }</c>): shown whenever the slot renders nothing. Rendered through the
/// components generated from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    private static Predicate<FakeDomHost.FakeNode> WithClass(string cls) =>
        n => n.Attributes.GetValueOrDefault("class")?.Split(' ').Contains(cls) == true;

    [Fact]
    public void Render_blocks_show_fallback_content_only_for_unset_slots()
    {
        App.Mount(new FramedHost(), "#app");

        var sections = Dom.QueryAll("section");
        // A passed slot sits between two anchors, which the fallback checks.
        Assert.Equal(
            "<section><header><!----><h3 class=\"given\">Given</h3><!----></header><ul><!----><li class=\"row\">row a</li><!----></ul><!----><p class=\"body\">Body</p><!----></section>",
            sections[0].ToHtml());
        Assert.Equal(
            "<section><header><h3 class=\"default\">Untitled</h3></header><ul><li class=\"empty\">no row for b</li></ul><p class=\"nothing\">Nothing here.</p></section>",
            sections[1].ToHtml());
    }

    [Fact]
    public void Fallback_content_shows_while_a_passed_slot_renders_nothing_and_goes_when_it_fills()
    {
        var host = new FallbackHost();
        App.Mount(host, "#app");
        var first = Dom.QueryAll("section")[0];

        // Every slot is passed, but renders nothing: an @if that's false, an empty @foreach, a false @if with spaces.
        Assert.Single(first.Descendants(), WithClass("default"));
        Assert.Single(first.Descendants(), WithClass("empty"));
        Assert.Single(first.Descendants(), WithClass("nothing"));

        host.Title.Value = "Hello";
        host.Badges.Value = new[] { "new" };

        Assert.DoesNotContain(first.Descendants(), WithClass("default"));
        Assert.Single(first.Descendants(), WithClass("given"));
        Assert.DoesNotContain(first.Descendants(), WithClass("empty"));
        Assert.Equal("a new", string.Concat(Assert.Single(first.Descendants(), WithClass("badge")).Descendants().Select(n => n.Text)));
        Assert.Single(first.Descendants(), WithClass("nothing"));

        // Emptied again: the fallback comes back.
        host.Title.Value = null;
        host.ShowBody.Value = true;

        Assert.Single(first.Descendants(), WithClass("default"));
        Assert.DoesNotContain(first.Descendants(), WithClass("nothing"));
        Assert.Single(first.Descendants(), WithClass("body"));
    }

    [Fact]
    public void Only_slots_whose_content_changed_are_checked_again()
    {
        var host = new FallbackHost();
        var outside = new NetWasm.UI.Reactive.Signal<int>(0);
        App.Mount(new Lambda(() => Html.Div(host.Render(), Html.Span(Html.Text(() => outside.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))))), "#app");
        var reads = Dom.Reads;

        outside.Value = 1;   // a DOM change outside every slot

        Assert.Equal(reads, Dom.Reads);

        host.Title.Value = "Hello";   // inside the first Framed's Header slot only

        Assert.Equal(reads + 1, Dom.Reads);
    }

    [Fact]
    public void A_child_component_counts_as_content_even_when_its_root_element_is_empty()
    {
        App.Mount(new FallbackHost(), "#app");

        var second = Dom.QueryAll("section")[1];

        Assert.DoesNotContain(second.Descendants(), WithClass("nothing"));
        Assert.Single(second.Descendants(), n => n.Tag == "span");
    }

    [Fact]
    public void Removing_rows_and_their_parent_while_fallbacks_show_tears_down_cleanly()
    {
        var host = new FallbackRows();
        App.Mount(host, "#app");
        var list = Dom.Query("ol")!;
        Assert.Equal(3, list.Descendants().Count(WithClass("default").Invoke));

        // A row goes away while its fallback shows: the fallback's node is removed before it's released (the host
        // rejects a Remove for a released id, so this threw before).
        host.Rows.Value = new[] { "a", "c" };
        Assert.Equal(2, list.Descendants().Count(WithClass("default").Invoke));

        // The rest, at once, through the enclosing @if.
        host.ShowList.Value = false;
        Assert.Null(Dom.Query("ol"));

        // And everything still works: a new list shows its fallbacks again, and they go when the headers fill in.
        host.ShowList.Value = true;
        Assert.Equal(2, Dom.Query("ol")!.Descendants().Count(WithClass("default").Invoke));
        host.Titled.Value = true;
        Assert.DoesNotContain(Dom.Query("ol")!.Descendants(), WithClass("default"));
    }

    [Fact]
    public void Unmounting_the_app_while_a_fallback_shows_tears_down_cleanly()
    {
        App.Mount(new FallbackRows(), "#app");
        Assert.Equal(3, Dom.QueryAll("h3", WithClass("default").Invoke).Count);

        // The whole app goes, with three fallbacks showing (this threw before).
        App.Unmount();

        Assert.Null(Dom.Query("section"));
    }

    [Fact]
    public void Row_fallbacks_move_with_their_rows_and_follow_them_when_reordered()
    {
        var host = new FallbackRows();
        App.Mount(host, "#app");

        // Each row keeps exactly its own fallback, in its own <li>, wherever the row goes.
        void AssertRows(params string[] order)
        {
            var rows = Dom.Query("ol")!.Children.Where(n => n.Kind == "element").ToList();
            Assert.Equal(order.Select(r => "no row for " + r), rows.Select(li => string.Concat(Assert.Single(li.Descendants(), WithClass("empty")).Descendants().Select(t => t.Text))));
            Assert.All(rows, li => Assert.Single(li.Descendants(), WithClass("default")));
        }

        host.Rows.Value = new[] { "c", "a", "b" };
        AssertRows("c", "a", "b");

        host.Titled.Value = true;
        Assert.DoesNotContain(Dom.Query("ol")!.Descendants(), WithClass("default"));
        host.Rows.Value = new[] { "b", "c", "a" };
        host.Titled.Value = false;
        AssertRows("b", "c", "a");

        host.Rows.Value = new[] { "a", "b" };
        AssertRows("a", "b");
    }

    [Fact]
    public void An_element_leaving_through_an_exit_animation_does_not_count_as_content()
    {
        var host = new FallbackRows();
        App.Mount(host, "#app");
        var leavingCard = Dom.QueryAll("section").Last();
        Assert.DoesNotContain(leavingCard.Descendants(), WithClass("default"));

        // inert and data-state="closed": how removeAnimated marks an element it keeps for its exit animation.
        host.Leaving.Value = true;

        Assert.Single(leavingCard.Descendants(), WithClass("default"));
        Assert.Single(leavingCard.Descendants(), WithClass("leaving"));
    }

    [Fact]
    public void A_render_fallback_needs_one_root()
    {
        var result = TemplateCompiler.Compile("C:\\p\\T.nwui", "<p>@render(Header) { <b>a</b><i>b</i> }</p>", "App", "C:\\p\\");

        Assert.Contains("exactly one root node", result.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("<p>@render(Header) { }</p>")]
    [InlineData("<p>@render(Header) {}</p>")]
    [InlineData("<p>@render(Header) {\n   \n}</p>")]
    [InlineData("<p>@render(Header) { @* nothing *@ }</p>")]
    [InlineData("<p>@render(Cell, row) { }</p>")]
    public void An_empty_render_fallback_is_an_error(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\T.nwui", template, "App", "C:\\p\\");

        Assert.Contains("must contain exactly one element", result.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("<p>@render(Header) { Untitled }</p>")]
    [InlineData("<p>@render(Header) { \U0001F600 }</p>")]
    [InlineData("<p>@render(Header) { <b>@render(Inner) { <i>x</i> }</b> }</p>")]
    [InlineData("<p>@render(Header) { <b>a</b> } tail</p>")]
    public void Text_unicode_and_nested_render_fallbacks_compile(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\T.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("RenderOr", result.Source);
    }

    [Fact]
    public void A_brace_on_the_next_line_after_render_is_text()
    {
        var result = TemplateCompiler.Compile("C:\\p\\T.nwui", "<p>@render(Header)\n{literal}</p>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.DoesNotContain("RenderOr", result.Source);
        Assert.Contains("{literal}", result.Source);
    }
}
