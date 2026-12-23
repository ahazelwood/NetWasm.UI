using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Edge cases of <c>@switch</c> and one-line blocks: a switch with only a default, duplicate and subsumed labels (the
/// C# error points at the label in the template), a switch in a component's slot and a slotted component in a case,
/// and one-line bodies with non-ASCII text and surrogate pairs.
/// </summary>
public class SwitchEdgeCaseTests
{
    private const string Card =
        "public partial class Card : NetWasm.UI.Component {\n"
        + "  public NetWasm.UI.Slot? Header { get; set; }\n"
        + "  public NetWasm.UI.Slot? ChildContent { get; set; }\n"
        + "  protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\");\n"
        + "}\n";

    private static CompiledTemplate Compile(string template) =>
        TemplateCompiler.Compile("C:\\p\\Page.nwui", template, "App", "C:\\p\\");

    // A page with an int N and a string S, the way a template's @code would declare them.
    private static string Page(string markup) => markup + "\n@code {\n  int N = 1;\n  string S = \"\";\n}\n";

    [Fact]
    public void A_switch_with_only_a_default_always_shows_it()
    {
        var result = Compile("<p>@switch (N) { default: <b>any</b> }</p>");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("default: return 0;", result.Source);
        Assert.DoesNotContain("return -1;", result.Source);
        Assert.Empty(Errors(Page("<p>@switch (N) { default: <b>any</b> }</p>")));
    }

    [Theory]
    [InlineData("<p>@switch (N) { default: }</p>")]
    [InlineData("<p>@switch (N) { default: break; }</p>")]
    public void A_switch_with_only_an_empty_default_renders_nothing(string template)
    {
        var result = Compile(template);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Text(\"\")", result.Source);
        Assert.Empty(Errors(Page(template)));
    }

    [Theory]
    [InlineData("<p>@switch (N) { case 1: <b/> case 1: <i/> }</p>", "CS0152", 0, 30)]
    [InlineData("<p>\n  @switch (N) {\n    case 1: <b/>\n    case 1: <i/>\n  }\n</p>", "CS0152", 3, 4)]
    [InlineData("<p>@switch (N) { case int: <b/> case 1: <i/> }</p>", "CS8120", 0, 37)]   // at the subsumed pattern
    [InlineData("<p>@switch (S) { case \"😀\": <b/> case \"😀\": <i/> }</p>", "CS0152", 0, 33)]   // UTF-16 columns, as C# counts them
    public void Duplicate_or_subsumed_labels_are_reported_at_the_label_in_the_template(string template, string id, int line, int column)
    {
        Assert.Null(Compile(template).Diagnostic?.Message);

        var error = Assert.Single(Errors(Page(template)));
        Assert.Equal(id, error.Id);
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\Page.nwui", mapped.Path);
        Assert.Equal((line, column), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
    }

    [Fact]
    public void Duplicate_labels_in_one_stack_are_a_csharp_error_too()
    {
        const string template = "<p>@switch (N) { case 1: case 1: <i/> }</p>";
        Assert.Null(Compile(template).Diagnostic?.Message);

        Assert.Equal("CS0152", Assert.Single(Errors(Page(template))).Id);
    }

    [Theory]
    [InlineData("<p>@switch (N) { Case 1: <b/> }</p>", "Expected 'case' or 'default'")]
    [InlineData("<p>@switch (N) { DEFAULT: <b/> }</p>", "Expected 'case' or 'default'")]
    public void Labels_are_case_sensitive_like_csharp(string template, string message)
    {
        var result = Compile(template);

        Assert.NotNull(result.Diagnostic);
        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Fact]
    public void Label_words_in_other_cases_stay_text_in_a_case_body()
    {
        var result = Compile("<p>@switch (N) { case 1: Case 2: DEFAULT: x }</p>");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("\"Case 2: DEFAULT: x \"", result.Source);
    }

    [Theory]
    [InlineData("<Card>@switch (N) { case 1: <b>one</b> default: <i>other</i> }</Card>")]
    [InlineData("<Card>\n  <template slot=\"Header\">@switch (N) { case 1: one default: other }</template>\n  <p>body</p>\n</Card>")]
    [InlineData("<div>\n  @switch (N) {\n    case 1:\n      <Card><template slot=\"Header\"><b>h</b></template><p>@N</p></Card>\n    default:\n      <Card>@switch (S) { case \"a\": <i>a</i> }</Card>\n  }\n</div>")]
    [InlineData("<div>@foreach (var i in new[] { 1, 2 }) { <Card>@switch (i) { case 1: <b/> default: <i/> }</Card> }</div>")]
    public void Switches_in_slots_and_slots_in_cases_compile(string template)
    {
        Assert.Null(Compile(template).Diagnostic?.Message);
        Assert.Empty(Errors(Page(template), Card));
    }

    [Fact]
    public void A_case_pattern_variable_is_visible_in_a_slot_inside_its_case()
    {
        const string template =
            "<div>@switch ((object)N) { case int n when n > 0: <Card><template slot=\"Header\"><b>@n</b></template></Card> }</div>";

        Assert.Null(Compile(template).Diagnostic?.Message);
        Assert.Empty(Errors(Page(template), Card));
    }

    [Theory]
    [InlineData("<p>@if (true) { 😀 é ‮ }</p>", "\" 😀 é ‮ \"")]
    [InlineData("<p>@if (true) {😀}</p>", "\"😀\"")]
    [InlineData("<p>@switch (N) { case 1: 𝔘𝔫𝔦 case 2: 中文 default: ✓ }</p>", "\"𝔘𝔫𝔦 \"")]
    [InlineData("<p>@switch (S) { case \"𝔘\": <b>𝔘</b> default: x }</p>", "case \"𝔘\":")]
    [InlineData("<p>@foreach (var c in new[] { 1 }) { \U0001F600 }</p>", "\" \U0001F600 \"")]
    public void One_line_bodies_keep_non_ascii_text_and_surrogate_pairs_whole(string template, string expected)
    {
        var result = Compile(template);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains(expected, result.Source);
        Assert.Empty(Errors(Page(template)));
    }

    [Fact]
    public void A_label_after_text_with_surrogate_pairs_starts_the_next_case()
    {
        var result = Compile("<p>@switch (N) { case 1: 😀😀 case 2: 🎉 }</p>");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("\"😀😀 \"", result.Source);
        Assert.Contains("\"🎉 \"", result.Source);
    }

    [Fact]
    public void A_lone_surrogate_in_a_case_body_does_not_throw()
    {
        var result = Compile("<p>@switch (N) { case 1: \uD83D case 2: \uDE00 }</p>");

        Assert.Null(result.Diagnostic?.Message);
    }

    // ---- label and break forms the other tests don't reach ----

    [Theory]
    [InlineData("case : <p/>")]
    [InlineData("case   : <p/>")]
    [InlineData("case\t: <p/>")]
    public void A_case_with_no_pattern_is_an_error_at_the_label(string body)
    {
        var result = Compile("<p>@switch (N) { " + body + " }</p>");

        Assert.NotNull(result.Diagnostic);
        Assert.Contains("Expected a pattern after 'case'", result.Diagnostic!.Message);
        Assert.Equal("<p>@switch (N) { ".Length, result.Diagnostic.Span.Start);
    }

    [Theory]
    [InlineData("case 1: x case : y", "\"x case : y \"")]           // no pattern mid-line: text
    [InlineData("case 1: x defaultx: y", "\"x defaultx: y \"")]     // 'default' as part of a longer word
    public void Label_words_without_a_label_mid_line_stay_text(string body, string text)
    {
        var result = Compile("<p>@switch (N) { " + body + " }</p>");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains(text, result.Source);
        Assert.Contains("return 0; default: return -1;", result.Source);   // one case only
    }

    [Theory]
    [InlineData("case 1: x case int: y", "case int:")]
    [InlineData("case 1: x case string: y", "case string:")]
    [InlineData("case 1: x case int[]: y", "case int[]:")]
    [InlineData("case 1: x case System.String: y", "case System.String:")]
    public void A_type_pattern_mid_line_is_a_label(string body, string label)
    {
        var result = Compile("<p>@switch ((object)N) { " + body + " }</p>");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains(label, result.Source);
        Assert.Contains("\"x \"", result.Source);
        Assert.Contains("\"y \"", result.Source);
    }

    [Theory]
    [InlineData("case 1: <b/> break ; case 2: <i/>")]
    [InlineData("case 1: x break ; case 2: y")]
    [InlineData("case 1: x break\n ; case 2: y")]
    public void Break_may_have_spaces_before_its_semicolon(string body)
    {
        var template = "<p>@switch (N) { " + body + " }</p>";
        var result = Compile(template);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("case 2:", result.Source);
        Assert.DoesNotContain("break", result.Source!.Substring(result.Source.IndexOf("Chain(", System.StringComparison.Ordinal)).Replace("break;", string.Empty));
        Assert.Empty(Errors(Page(template)));
    }

    [Theory]
    [InlineData("case 1: @* c *@ }")]
    [InlineData("case 1: <!-- c --> }")]
    [InlineData("case 1:\n}")]
    public void A_label_followed_only_by_a_comment_is_an_empty_case(string body)
    {
        var result = Compile("<p>@switch (N) { " + body.TrimEnd('}') + " }</p>");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Text(\"\")", result.Source);
    }

    private static List<Diagnostic> Errors(string page, string? csharp = null)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            csharp is null ? Array.Empty<SyntaxTree>() : new[] { CSharpSyntaxTree.ParseText(csharp) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new AdditionalText[] { new InMemoryText("C:\\p\\Page.nwui", page) });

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
