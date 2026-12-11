using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>NwUiElementAttribute</c> metadata on a <c>.nwui</c> file: an attribute a package puts on every element of that
/// template. Unset or blank, the template compiles exactly as before.
/// </summary>
public class ElementAttributeTests
{
    private const string Template = "<div class=\"card\">\n  <h2>@Title</h2>\n  <Link href=\"/a\">A</Link>\n</div>\n\n@prop string Title = \"\";\n";

    private static CompiledTemplate Compile(string? attribute, string template = Template) =>
        TemplateCompiler.Compile("C:\\p\\Card.nwui", template, "App", "C:\\p\\", elementAttribute: attribute);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_metadata_changes_nothing(string attribute)
    {
        Assert.Equal(Compile(null).Source, Compile(attribute).Source);
    }

    [Theory]
    [InlineData("nw-k3x9a0qe", "nw-k3x9a0qe", "\"nw-k3x9a0qe\", \"\"")]
    [InlineData(" data-c = card ", "data-c=\\\"card\\\"", "\"data-c\", \"card\"")]
    [InlineData("data-component=\"Card\"", "data-component=\\\"Card\\\"", "\"data-component\", \"Card\"")]
    [InlineData("data-component='Card Pane'", "data-component=\\\"Card Pane\\\"", "\"data-component\", \"Card Pane\"")]
    [InlineData("data-x=\"\"", "data-x=\\\"\\\"", "\"data-x\", \"\"")]
    public void The_attribute_is_on_every_element_and_on_links(string attribute, string html, string link)
    {
        var source = Compile(attribute).Source!;

        Assert.Contains($"\"<div {html} class=\\\"card\\\"><h2 {html}><!--$--></h2></div>\"", source);
        Assert.Contains($"Html.Link(\"/a\", global::NetWasm.UI.Html.Attr({link}), \"A\")", source);
    }

    [Theory]
    [InlineData("1st", "'1st' is not an attribute name")]
    [InlineData("a b", "'a b' is not an attribute name")]
    [InlineData("=x", "'' is not an attribute name")]
    [InlineData("data-x=\"a\"b\"", "the value can't contain quotes, '&', '<', '>' or line breaks")]
    [InlineData("data-x=a&b", "the value can't contain quotes, '&', '<', '>' or line breaks")]
    [InlineData("data-x=<b>", "the value can't contain quotes, '&', '<', '>' or line breaks")]
    public void Invalid_metadata_is_NWUI003(string attribute, string why)
    {
        var result = Compile(attribute);

        Assert.Null(result.Source);
        Assert.Equal("NWUI003", result.Diagnostic!.Id);
        Assert.Equal($"NwUiElementAttribute=\"{attribute}\" on this template is not a valid attribute: {why}. Use 'name' or 'name=\"value\"'.", result.Diagnostic.Message);
    }
}
