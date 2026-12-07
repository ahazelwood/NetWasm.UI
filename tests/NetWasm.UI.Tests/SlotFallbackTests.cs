using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Slot fallback content (<c>@render(Header) { … }</c>): shown whenever the slot renders nothing. Rendered through the
/// components generated from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    private static Predicate<FakeDomHost.FakeNode> HasClass(string cls) =>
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
        Assert.Single(first.Descendants(), HasClass("default"));
        Assert.Single(first.Descendants(), HasClass("empty"));
        Assert.Single(first.Descendants(), HasClass("nothing"));

        host.Title.Value = "Hello";
        host.Badges.Value = new[] { "new" };

        Assert.DoesNotContain(first.Descendants(), HasClass("default"));
        Assert.Single(first.Descendants(), HasClass("given"));
        Assert.DoesNotContain(first.Descendants(), HasClass("empty"));
        Assert.Equal("a new", string.Concat(Assert.Single(first.Descendants(), HasClass("badge")).Descendants().Select(n => n.Text)));
        Assert.Single(first.Descendants(), HasClass("nothing"));

        // Emptied again: the fallback comes back.
        host.Title.Value = null;
        host.ShowBody.Value = true;

        Assert.Single(first.Descendants(), HasClass("default"));
        Assert.DoesNotContain(first.Descendants(), HasClass("nothing"));
        Assert.Single(first.Descendants(), HasClass("body"));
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

        Assert.DoesNotContain(second.Descendants(), HasClass("nothing"));
        Assert.Single(second.Descendants(), n => n.Tag == "span");
    }

    [Fact]
    public void A_render_fallback_needs_one_root()
    {
        var result = TemplateCompiler.Compile("C:\\p\\T.nwui", "<p>@render(Header) { <b>a</b><i>b</i> }</p>", "App", "C:\\p\\");

        Assert.Contains("exactly one root node", result.Diagnostic!.Message);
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
