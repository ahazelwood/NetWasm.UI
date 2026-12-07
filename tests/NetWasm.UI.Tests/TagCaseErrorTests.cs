using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Errors caused by a tag written in the wrong case point at the template and say why: a closing tag that differs only
/// in case, the closing tag of a void element (<c>&lt;link&gt;…&lt;/link&gt;</c> for the router's <c>&lt;Link&gt;</c>),
/// and a capitalized tag that names no component (the C# error maps to the tag).
/// </summary>
public class TagCaseErrorTests
{
    private static CompiledTemplate Compile(string template) =>
        TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

    [Theory]
    [InlineData("p", "P")]
    [InlineData("section", "Section")]
    [InlineData("div", "DIV")]
    [InlineData("Card", "card")]
    public void A_closing_tag_in_another_case_says_names_are_case_sensitive(string open, string close)
    {
        var result = Compile($"<div>\n  <{open}>x</{close}>\n</div>");

        Assert.Null(result.Source);
        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains($"Expected '</{open}>' but found '</{close}>'.", result.Diagnostic.Message);
        Assert.Contains($"Tag names are case-sensitive in .nwui templates, so <{open}> is closed by '</{open}>'.", result.Diagnostic.Message);
        Assert.Equal((1, 2 + open.Length + 3), (result.Diagnostic.Lines.Start.Line, result.Diagnostic.Lines.Start.Character));
    }

    [Fact]
    public void A_lower_case_link_with_a_closing_tag_suggests_the_router_link()
    {
        var result = Compile("<nav>\n  <link href=\"/a\">Home</link>\n</nav>");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("Expected '</nav>' but found '</link>'.", result.Diagnostic.Message);
        Assert.Contains("<link> is a void HTML element, so it has no closing tag; remove '</link>'.", result.Diagnostic.Message);
        Assert.Contains("For a router link, write <Link href=\"…\">…</Link>.", result.Diagnostic.Message);
        Assert.Equal((1, 22), (result.Diagnostic.Lines.Start.Line, result.Diagnostic.Lines.Start.Character));
    }

    [Theory]
    [InlineData("<p>a<br></br>b</p>", "br")]
    [InlineData("<p><img src=\"a.png\"></img></p>", "img")]
    [InlineData("<p><input type=\"text\"></input></p>", "input")]
    public void The_closing_tag_of_a_void_element_says_to_remove_it(string template, string tag)
    {
        var result = Compile(template);

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains($"<{tag}> is a void HTML element, so it has no closing tag; remove '</{tag}>'.", result.Diagnostic.Message);
        Assert.DoesNotContain("router link", result.Diagnostic.Message);
    }

    [Fact]
    public void A_void_closing_tag_at_the_top_level_says_to_remove_it()
    {
        var result = Compile("<p>a</p>\n</br>");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("Unexpected closing tag '</br>'.", result.Diagnostic.Message);
        Assert.Contains("<br> is a void HTML element, so it has no closing tag; remove '</br>'.", result.Diagnostic.Message);
    }

    [Fact]
    public void A_void_closing_tag_in_a_block_says_to_remove_it()
    {
        var result = Compile("<div>@if (true) { <link href=\"/a\">A</link> }</div>");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("Unexpected closing tag '</link>'.", result.Diagnostic.Message);
        Assert.Contains("For a router link", result.Diagnostic.Message);
    }

    [Theory]
    [InlineData("<div><p>x</div>", "Expected '</p>' but found '</div>'.")]
    [InlineData("<div>a</div>\n</span>", "Unexpected closing tag '</span>'.")]
    public void Other_mismatches_keep_their_message(string template, string message)
    {
        var result = Compile(template);

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Equal(message, result.Diagnostic.Message);
    }

    [Theory]
    [InlineData("<div>\n  <Div class=\"a\">x</Div>\n</div>\n", "Div", 1, 3)]
    [InlineData("<div>\n    <Button>Go</Button>\n</div>\n", "Button", 1, 5)]
    [InlineData("<div>\n  <p><Navlink href=\"/a\">A</Navlink></p>\n</div>\n", "Navlink", 1, 6)]
    [InlineData("<Stpper />\n", "Stpper", 0, 1)]
    public void A_capitalized_tag_that_names_no_component_reports_at_the_tag(string template, string tag, int line, int column)
    {
        var errors = Errors(template);

        var error = Assert.Single(errors);
        Assert.Equal("CS0246", error.Id);
        Assert.Contains($"'{tag}'", error.GetMessage());
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\Page.nwui", mapped.Path);
        Assert.Equal((line, column), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
        Assert.Equal(tag.Length, mapped.EndLinePosition.Character - mapped.StartLinePosition.Character);
    }

    [Fact]
    public void Components_still_compile_with_constructor_injection_and_type_arguments() =>
        Assert.Empty(Errors(
            "<div>\n  <Plain />\n  <Box TItem=\"int\" />\n  <Needs />\n</div>\n",
            "public sealed class Svc { }\n"
            + "public partial class Box<TItem> : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"b\"); }\n"
            + "public partial class Needs : NetWasm.UI.Component { public Needs(Svc s) { } protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"n\"); }\n",
            ("C:\\p\\Plain.nwui", "<b>x</b>")));

    private static List<Diagnostic> Errors(string page, string? csharp = null, params (string Path, string Text)[] others)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            csharp is null ? Array.Empty<SyntaxTree>() : new[] { CSharpSyntaxTree.ParseText(csharp) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var texts = new List<AdditionalText> { new InMemoryText("C:\\p\\Page.nwui", page) };
        texts.AddRange(others.Select(o => (AdditionalText)new InMemoryText(o.Path, o.Text)));
        var driver = CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, texts);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        return output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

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
}
