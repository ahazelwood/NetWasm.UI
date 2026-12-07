using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Template control flow: @switch and one-line blocks. Rendered through the components generated
/// from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    // ---- @switch ----

    [Fact]
    public void Switch_shows_the_matching_case_and_keeps_it_while_it_still_matches()
    {
        var steps = new Steps();
        App.Mount(steps, "#app");
        var root = Dom.Query("div")!;
        Assert.Equal("first", Dom.Query("p")!.Children[0].Text);

        steps.Step.Value = 1;
        var middle = Dom.Query("p", Has("middle"))!;
        Assert.Equal("<p class=\"middle\">middle 1</p>", middle.ToHtml());

        // Stacked labels share a body: 1 → 2 keeps the branch, and its reactive text follows.
        steps.Step.Value = 2;
        Assert.Same(middle, Dom.Query("p", Has("middle")));
        Assert.Equal("<p class=\"middle\">middle 2</p>", middle.ToHtml());

        // A 'when' clause is part of the selector: it re-runs when Loud changes.
        steps.Step.Value = 5;
        Assert.NotNull(Dom.Query("p", Has("other")));
        steps.Loud.Value = true;
        Assert.NotNull(Dom.Query("p", Has("loud")));
        Assert.Null(Dom.Query("p", Has("other")));

        steps.Step.Value = 0;
        Assert.Single(root.Children, c => c.Tag == "p");
        Assert.NotNull(Dom.Query("p", Has("first")));
    }

    [Fact]
    public void Switch_case_bodies_can_use_pattern_variables_and_unmatched_values_show_nothing()
    {
        App.Mount(new Steps(), "#app");

        var items = Dom.QueryAll("li");
        Assert.Equal("<li><b>circle 2</b><!----><!----></li>", items[0].ToHtml());   // anchors of the two cases
        Assert.Equal("<li><!----><i>square</i><!----></li>", items[1].ToHtml());
        Assert.Equal("<li><!----><!----></li>", items[2].ToHtml());
    }

    [Fact]
    public void Switch_compiles_to_one_selector_with_a_switch_statement()
    {
        const string template =
            "<div>\n  @switch (Kind) animate-exit {\n    @case \"a\":\n      <p>a</p>\n    case \"b\" or \"c\":\n      <p>b</p>\n  }\n</div>";
        var result = TemplateCompiler.Compile("C:\\p\\Sw.nwui", template, "App", "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);

        Assert.Contains("global::NetWasm.UI.TemplateRuntime.AnimatedChain(() => { switch (", result.Source);
        Assert.Contains("case \"a\":", result.Source);
        Assert.Contains("case \"b\" or \"c\":", result.Source);
        Assert.Contains("default: return -1;", result.Source);
    }

    [Fact]
    public void Switch_can_be_written_on_one_line()
    {
        const string template =
            "<div>@switch (N % 3) { case 0: <span>zero</span> case 1 or 2: <span>some</span> default: <span>other</span> }</div>";
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("case 1 or 2:", result.Source);
        Assert.Contains("default: return 2;", result.Source);
    }

    [Theory]
    [InlineData("<div>@if (Ok) { <span>a</span> } else if (!Ok) { <i>b</i> } else { <b>c</b> }</div>")]
    [InlineData("<ul>@foreach (var n in Items) { <li>@n</li> }</ul>")]
    [InlineData("<p>@if (Ok) { Hello }</p>")]
    public void Blocks_can_be_written_on_one_line(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
    }

    [Fact]
    public void Text_in_a_one_line_block_keeps_its_spaces()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", "<p>@if (Ok) { Hello }</p>", "App", "C:\\p\\");

        Assert.Contains("\" Hello \"", result.Source);
    }

    [Theory]
    [InlineData("<div>@switch (x) { }</div>", "at least one")]
    [InlineData("<div>@switch (x) { case 1: <p/><p/> }</div>", "exactly one root node")]
    [InlineData("<div>@switch (x) { default: <p/> default: <i/> }</div>", "more than one 'default'")]
    [InlineData("<div>@switch (x) { <p/> }</div>", "Expected 'case' or 'default'")]
    [InlineData("<div>@switch (x) { case 1 <p/> }</div>", "Expected ':'")]
    [InlineData("<div>@switch (x) { case 1: }</div>", "exactly one element")]
    [InlineData("@switch (x) { case 1: <p/> }", "cannot be the only content")]
    public void Switch_errors_point_at_the_template(string template, string message)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.NotNull(result.Diagnostic);
        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Fact]
    public void Case_labels_in_text_outside_a_switch_stay_text()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Text.nwui", "<p>In any case: showcase default: yes</p>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("In any case: showcase default: yes", result.Source);
    }
}
