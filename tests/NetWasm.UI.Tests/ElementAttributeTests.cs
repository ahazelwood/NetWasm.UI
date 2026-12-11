using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>NwUiElementAttributes</c> metadata on a <c>.nwui</c> file: attributes, written as in HTML and separated by spaces,
/// that packages put on every element of that template, each package adding its own. Unset or blank, the template
/// compiles exactly as before.
/// </summary>
public class ElementAttributeTests
{
    private const string Template = "<div class=\"card\">\n  <h2>@Title</h2>\n  <Link href=\"/a\">A</Link>\n</div>\n\n@prop string Title = \"\";\n";

    private static CompiledTemplate Compile(string? attributes, string template = Template) =>
        TemplateCompiler.Compile("C:\\p\\Card.nwui", template, "App", "C:\\p\\", elementAttributes: attributes);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_metadata_changes_nothing(string attributes)
    {
        Assert.Equal(Compile(null).Source, Compile(attributes).Source);
    }

    [Theory]
    [InlineData("nw-k3x9a0qe", "nw-k3x9a0qe", "Html.Attr(\"nw-k3x9a0qe\", \"\")")]
    [InlineData(" data-c=card ", "data-c=\\\"card\\\"", "Html.Attr(\"data-c\", \"card\")")]
    [InlineData("data-component=\"Card\"", "data-component=\\\"Card\\\"", "Html.Attr(\"data-component\", \"Card\")")]
    [InlineData("data-component='Card Pane'", "data-component=\\\"Card Pane\\\"", "Html.Attr(\"data-component\", \"Card Pane\")")]
    [InlineData("data-x=\"\"", "data-x=\\\"\\\"", "Html.Attr(\"data-x\", \"\")")]
    [InlineData(
        "nw-k3x9a0qe  data-component=\"Card\"\tdata-theme=dark",
        "nw-k3x9a0qe data-component=\\\"Card\\\" data-theme=\\\"dark\\\"",
        "Html.Attr(\"nw-k3x9a0qe\", \"\"), global::NetWasm.UI.Html.Attr(\"data-component\", \"Card\"), global::NetWasm.UI.Html.Attr(\"data-theme\", \"dark\")")]
    public void The_attributes_are_on_every_element_and_on_links(string attributes, string html, string link)
    {
        var source = Compile(attributes).Source!;

        Assert.Contains($"\"<div {html} class=\\\"card\\\"><h2 {html}><!--$--></h2></div>\"", source);
        Assert.Contains($"Html.Link(\"/a\", global::NetWasm.UI.{link}, \"A\")", source);
    }

    [Theory]
    [InlineData("1st", "'1st' is not an attribute name")]
    [InlineData("=x", "'' is not an attribute name")]
    [InlineData("a b a", "'a' is given twice")]
    [InlineData("data-x=\"a", "the value of 'data-x' has no closing quote")]
    [InlineData("data-x=\"a'b\"", "the value of 'data-x' can't contain quotes, '&', '<', '>', ';', '#' or line breaks")]
    [InlineData("data-x=a&b", "the value of 'data-x' can't contain quotes, '&', '<', '>', ';', '#' or line breaks")]
    [InlineData("data-x=<b>", "the value of 'data-x' can't contain quotes, '&', '<', '>', ';', '#' or line breaks")]
    [InlineData("data-x=a;b", "the value of 'data-x' can't contain quotes, '&', '<', '>', ';', '#' or line breaks")]
    [InlineData("data-x=#a", "the value of 'data-x' can't contain quotes, '&', '<', '>', ';', '#' or line breaks")]
    public void Invalid_metadata_is_NWUI003(string attributes, string why)
    {
        var result = Compile(attributes);

        Assert.Null(result.Source);
        Assert.Equal("NWUI003", result.Diagnostic!.Id);
        Assert.Equal(
            $"NwUiElementAttributes=\"{attributes}\" on this template is not valid: {why}. Write attributes as in HTML, separated by spaces: 'name' or 'name=\"value\"'.",
            result.Diagnostic.Message);
    }
}
