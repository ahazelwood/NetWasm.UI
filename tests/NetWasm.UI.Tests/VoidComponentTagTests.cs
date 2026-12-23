using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// A capitalized tag named like a void HTML element (<c>&lt;Input&gt;</c>, <c>&lt;Br&gt;</c>) is a component, so it is not
/// void. Left open, the error points at the tag and says why, instead of at whatever closing tag comes next.
/// </summary>
public class VoidComponentTagTests
{
    private static CompiledTemplate Compile(string template) =>
        TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

    [Theory]
    [InlineData("Input", "input")]
    [InlineData("Br", "br")]
    [InlineData("IMG", "img")]
    [InlineData("Hr", "hr")]
    public void Unclosed_capitalized_void_name_inside_an_element_points_at_the_tag(string tag, string lower)
    {
        var result = Compile($"<div>\n  <{tag} class=\"x\">\n</div>");

        Assert.Null(result.Source);
        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains($"Element <{tag}> is never closed.", result.Diagnostic.Message);
        Assert.Contains("is a component", result.Diagnostic.Message);
        Assert.Contains($"write <{lower}>", result.Diagnostic.Message);
        Assert.Equal((1, 2), (result.Diagnostic.Lines.Start.Line, result.Diagnostic.Lines.Start.Character));
    }

    [Fact]
    public void Unclosed_router_link_does_not_suggest_the_stylesheet_element()
    {
        var result = Compile("<div>\n  <Link href=\"/home\">Home\n</div>");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("Element <Link> is never closed.", result.Diagnostic.Message);
        Assert.EndsWith("so <Link> needs '/>' or '</Link>'.", result.Diagnostic.Message);
    }

    [Fact]
    public void Unclosed_capitalized_void_name_at_the_end_of_the_file_explains_why()
    {
        var result = Compile("<p>a</p>\n<Input type=\"text\">");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("Element <Input> is never closed.", result.Diagnostic.Message);
        Assert.Contains("write <input>", result.Diagnostic.Message);
        Assert.Equal((1, 0), (result.Diagnostic.Lines.Start.Line, result.Diagnostic.Lines.Start.Character));
    }

    [Theory]
    [InlineData("<div><Input Value=\"@x\" /></div>")]
    [InlineData("<div><Input Value=\"@x\"></Input></div>")]
    [InlineData("<div><Link href=\"/home\">Home</Link></div>")]
    [InlineData("<div><input type=\"text\"><br><img src=\"a.png\"></div>")]
    public void Closed_components_and_lower_case_void_elements_are_unchanged(string template)
    {
        var result = Compile(template);

        Assert.Null(result.Diagnostic);
        Assert.NotNull(result.Source);
    }

    [Fact]
    public void Other_unclosed_components_keep_the_closing_tag_message()
    {
        var result = Compile("<div><Card></div>");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("Expected '</Card>' but found '</div>'", result.Diagnostic.Message);
        Assert.DoesNotContain("is a component", result.Diagnostic.Message);
    }
}
