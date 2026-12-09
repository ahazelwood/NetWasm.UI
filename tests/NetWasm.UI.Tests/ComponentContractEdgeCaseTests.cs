using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Edge cases of declared events and required props: required props with a default in any spelling, other spacing and
/// nullable types, a required prop on a component nested in a slot, and declared events given null handlers.
/// </summary>
public class ComponentContractEdgeCaseTests
{
    private const string Picker =
        "@event System.Action<string> Pick;\n<div><button @onclick='() => OnPick?.Invoke(\"a\")'>a</button></div>\n";

    private const string Card =
        "public partial class Card : NetWasm.UI.Component {\n"
        + "  public NetWasm.UI.Slot? ChildContent { get; set; }\n"
        + "  protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\");\n"
        + "}\n";

    [Theory]
    [InlineData("@prop required string Title = \"x\";")]
    [InlineData("@prop required string Title = default;")]
    [InlineData("@prop required string Title=\"x\";")]
    [InlineData("@prop required  string  Title = \"x\";")]
    [InlineData("@prop required int Count = 0")]
    public void A_required_prop_with_a_default_is_an_error_at_the_default(string declaration)
    {
        var text = "<p></p>\n" + declaration + "\n";
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", text, "App", "C:\\p\\");

        Assert.NotNull(result.Diagnostic);
        Assert.Contains("cannot have a default", result.Diagnostic!.Message);
        var value = declaration.Substring(declaration.IndexOf('=') + 1).TrimStart();
        Assert.Equal(text.IndexOf(value, text.IndexOf('='), System.StringComparison.Ordinal), result.Diagnostic.Span.Start);
    }

    [Theory]
    [InlineData("@prop required string? Title;", "string? Title")]
    [InlineData("@prop required  string Title;", "string Title")]
    [InlineData("@prop required System.Collections.Generic.List<int> Items;", "System.Collections.Generic.List<int> Items")]
    public void Required_props_in_other_spellings_compile_to_required_members(string declaration, string member)
    {
        var (gen, errors) = Generate(
            string.Empty,
            ("Titled.nwui", "<h2>t</h2>\n" + declaration + "\n"),
            ("User.nwui", "<div><Titled /></div>\n"));

        Assert.Empty(gen);
        var error = Assert.Single(errors);
        Assert.Equal("CS9035", error.Id);
        Assert.Contains(member.Substring(member.LastIndexOf(' ') + 1), error.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    // A bare '@null' is ambiguous between Prop<T>'s two constructors (CS0121) for any @prop, required or not, so the
    // null is typed here.
    [Theory]
    [InlineData("@prop required string? Title;")]
    [InlineData("@prop string? Title;")]
    public void A_prop_set_to_null_compiles_for_a_nullable_type(string declaration)
    {
        var (gen, errors) = Generate(
            string.Empty,
            ("Titled.nwui", "<h2>t</h2>\n" + declaration + "\n"),
            ("User.nwui", "<div><Titled Title=\"@((string?)null)\" /></div>\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
    }

    [Fact]
    public void A_required_prop_left_out_inside_a_slot_points_at_the_inner_tag()
    {
        var (gen, errors) = Generate(
            Card,
            ("Titled.nwui", "<h2>t</h2>\n@prop required string Title;\n"),
            ("User.nwui", "<div>\n  <Card>\n    <Titled />\n  </Card>\n</div>\n"));

        Assert.Empty(gen);
        var error = Assert.Single(errors);
        Assert.Equal("CS9035", error.Id);
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\User.nwui", mapped.Path);
        Assert.Equal((2, 5), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
    }

    [Theory]
    [InlineData("@onpick=\"null\"")]
    [InlineData("@onpick=\"@null\"")]
    [InlineData("@onpick=\"Handler\"")]
    [InlineData("OnPick=\"@null\"")]
    [InlineData("")]
    public void A_declared_event_accepts_a_null_handler(string attribute)
    {
        var (gen, errors) = Generate(
            string.Empty,
            ("Picker.nwui", Picker),
            ("User.nwui", "<div><Picker " + attribute + " /></div>\n@code {\n  System.Action<string>? Handler;\n}\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
    }

    [Fact]
    public void A_parameterless_event_accepts_a_null_handler_and_a_method_group()
    {
        var (gen, errors) = Generate(
            string.Empty,
            ("Shut.nwui", "@event System.Action Closed;\n<div></div>\n"),
            ("User.nwui", "<div><Shut @onclosed=\"null\" /><Shut @onClosed=\"Done\" /></div>\n@code {\n  void Done() { }\n}\n"));

        Assert.Empty(gen);
        Assert.Empty(errors);
    }

    private static (IReadOnlyList<Diagnostic> Generator, List<Diagnostic> Errors) Generate(string csharp, params (string Name, string Text)[] templates)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(csharp) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var texts = templates.Select(t => (AdditionalText)new InMemoryText("C:\\p\\" + t.Name, t.Text)).ToList();
        CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, texts)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return (diagnostics, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList());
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
