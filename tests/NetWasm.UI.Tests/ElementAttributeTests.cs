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
    [InlineData("data$x", "'data$x' is not an attribute name")]
    [InlineData("data-x a/b", "'a/b' is not an attribute name")]
    [InlineData("a b a", "'a' is given twice")]
    [InlineData("Data-X data-x", "'data-x' is given twice")]
    [InlineData("data-x CLASS=a class=b", "'class' is given twice")]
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

    // A package attribute and an attribute written on the element with the same name, in any case: NWUI003 at the
    // element's attribute, on static elements and on the <a> of <Link> and <NavLink> alike.
    [Theory]
    [InlineData("class=scoped", "<div class=\"card\"></div>", "class", "<div")]
    [InlineData("class=scoped", "<div CLASS=\"card\"></div>", "CLASS", "<div")]
    [InlineData("Class=scoped", "<div><span class=\"x\"></span></div>", "class", "<span")]
    [InlineData("data-x id=a", "<div id=\"@Title\"></div>", "id", "<div")]
    [InlineData("data-x", "<div><input data-X /></div>", "data-X", "<input")]
    [InlineData("role=link", "<div><Link href=\"/a\" role=\"button\">A</Link></div>", "role", "<Link")]
    [InlineData("href=/x", "<div><Link href=\"/a\">A</Link></div>", "href", "<Link")]
    [InlineData("class=scoped", "<div><NavLink href=\"/a\" class=\"nav\">A</NavLink></div>", "class", "<NavLink")]
    public void An_attribute_on_the_element_with_a_package_attributes_name_is_NWUI003(string attributes, string markup, string name, string tag)
    {
        var template = markup + "\n\n@prop string Title = \"\";\n";
        var result = Compile(attributes, template);

        Assert.Null(result.Source);
        Assert.Equal("NWUI003", result.Diagnostic!.Id);
        Assert.Equal(template.IndexOf(" " + name + (name == "data-X" ? " " : "="), System.StringComparison.Ordinal) + 1, result.Diagnostic.Span.Start);
        Assert.Equal(name.Length, result.Diagnostic.Span.Length);
        Assert.StartsWith($"'{name}' on {tag}> is also an attribute that a package puts on every element of this template (NwUiElementAttributes: ", result.Diagnostic.Message);
        Assert.Contains("In the template, rename or remove", result.Diagnostic.Message);
        Assert.Contains("In the package, use an attribute name of its own", result.Diagnostic.Message);
    }

    [Theory]
    [InlineData("<div @onclick=\"() => { }\"></div>")] // directives aren't attributes of the element
    [InlineData("<div><NavLink href=\"/a\" activeClass=\"on\">A</NavLink></div>")] // activeClass isn't rendered
    [InlineData("<div data-class=\"a\" classes=\"b\"></div>")] // only the whole name counts
    public void Other_names_are_no_clash(string markup)
    {
        var result = Compile("class=scoped activeclass=x", markup + "\n\n@prop string Title = \"\";\n");

        Assert.Null(result.Diagnostic);
    }

    [Fact]
    public void A_splat_joins_its_class_onto_the_package_class_as_onto_the_elements_own()
    {
        var source = Compile("class=scoped style=color:red data-x", "<div @attributes=\"Attributes\"></div>\n").Source!;

        Assert.Contains("<div class=\\\"scoped\\\" style=\\\"color:red\\\" data-x>", source);
        Assert.Contains("}, \"scoped\", \"color:red\")", source);
    }
}
