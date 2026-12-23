using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>Prop="@null"</c> or <c>"@default"</c> on a <c>Prop&lt;T&gt;</c> prop: a fixed value passed through
/// <c>Prop(T value)</c>, not a getter, which would be ambiguous between Prop's two getter constructors (CS0121).
/// </summary>
public class PropNullTests : RendererTest
{
    // Defaults, because a @prop without one gives CS1597 on main (fixed in #105).
    private const string Child = "<b>@Title</b>\n@prop string? Title = \"t\";\n@prop int? Count = 0;\n@prop int Level = 0;\n";

    private const string CsComponent =
        "public partial class Box : NetWasm.UI.Component {\n"
        + "  public NetWasm.UI.Prop<string?> Title { get; set; }\n"
        + "  protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"b\");\n"
        + "}\n";

    [Fact]
    public void Null_and_default_props_render_their_fixed_value_and_live_props_still_follow()
    {
        var host = new NullTitleHost();
        App.Mount(host, "#app");
        Assert.Equal(new[] { "none:-", "none:-", "Ada:1" }, Shown());

        host.Name.Value = null;
        host.Number.Value = null;
        Assert.Equal(new[] { "none:-", "none:-", "none:-" }, Shown());

        host.Name.Value = "Bo";
        Assert.Equal(new[] { "none:-", "none:-", "Bo:-" }, Shown());
    }

    // Each span's text, tags and anchors removed.
    private List<string> Shown() =>
        Dom.QueryAll("span").Select(s => System.Text.RegularExpressions.Regex.Replace(s.ToHtml(), "<[^>]*>", string.Empty)).ToList();

    [Theory]
    [InlineData("Title=\"@null\"")]
    [InlineData("Title=\"@default\"")]
    [InlineData("Title=\"@(null)\"")]
    [InlineData("Title=\"@( null )\"")]
    [InlineData("Title=\"@((null))\"")]
    [InlineData("Title=\"@(default)\"")]
    [InlineData("Count=\"@null\"")]
    [InlineData("Count=\"@default\"")]
    [InlineData("Level=\"@default\"")]
    [InlineData("Title=\"@null\" Count=\"@null\" Level=\"@default\"")]
    public void Null_or_default_compiles_for_a_prop_that_accepts_it(string attributes)
    {
        var (gen, errors, source) = Generate(string.Empty, ("Child.nwui", Child), ("User.nwui", "<div><Child " + attributes + " /></div>\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
        Assert.Contains("new(value: ", source);
        Assert.DoesNotContain("new(() => ", source);
    }

    [Fact]
    public void Null_for_a_non_nullable_value_type_is_a_csharp_error_at_the_attribute()
    {
        var (gen, errors, _) = Generate(string.Empty, ("Child.nwui", Child), ("User.nwui", "<div>\n  <Child Level=\"@null\" />\n</div>\n"));

        Assert.Empty(gen);
        var error = Assert.Single(errors);
        Assert.Equal("CS1503", error.Id);   // Argument 1: cannot convert from '<null>' to 'int'
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\User.nwui", mapped.Path);
        Assert.Equal((1, 17), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));   // at "null", after the "@"
    }

    [Theory]
    [InlineData("Title=\"@null\"")]
    [InlineData("Title=\"@default\"")]
    public void Null_or_default_compiles_for_a_csharp_component_prop(string attribute)
    {
        var (gen, errors, source) = Generate(CsComponent, ("User.nwui", "<div><Box " + attribute + " /></div>\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
        Assert.Contains("new(value: ", source);
    }

    [Theory]
    [InlineData("Title=\"@nullTitle\"")]                 // an identifier that starts with "null"
    [InlineData("Title=\"@(null ?? Fallback)\"")]
    [InlineData("Title=\"@(default(string))\"")]
    [InlineData("Title=\"@(Flag ? null : Fallback)\"")]
    [InlineData("Title=\"@((Flag) ? (null) : (Fallback))\"")]   // outer parentheses that don't wrap everything
    public void Other_expressions_stay_live_getters(string attribute)
    {
        var (gen, errors, source) = Generate(
            string.Empty,
            ("Child.nwui", Child),
            ("User.nwui", "<div><Child " + attribute + " /></div>\n@code {\n  string? nullTitle;\n  string Fallback = \"f\";\n  bool Flag;\n}\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
        Assert.Contains("new(() => ", source);
        Assert.DoesNotContain("new(value: ", source);
    }

    [Theory]
    [InlineData("Title=\"null\"")]      // the text "null", a string literal
    public void Text_that_says_null_is_still_text(string attribute)
    {
        var (gen, errors, source) = Generate(string.Empty, ("Child.nwui", Child), ("User.nwui", "<div><Child " + attribute + " /></div>\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
        Assert.DoesNotContain("new(value: ", source);
    }

    private static (IReadOnlyList<Diagnostic> Generator, List<Diagnostic> Errors, string Source) Generate(string csharp, params (string Name, string Text)[] templates)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(csharp) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var texts = templates.Select(t => (AdditionalText)new InMemoryText("C:\\p\\" + t.Name, t.Text)).ToList();
        var run = CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, texts)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var source = string.Join("\n", run.GetRunResult().GeneratedTrees.Where(t => t.FilePath.Contains("User")).Select(t => t.ToString()));
        return (diagnostics, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList(), source);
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
