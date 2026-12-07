using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Deeply nested markup must become a template error, never a stack overflow: an overflow can't be caught,
/// so it would take the whole compiler process down. The parser caps nesting at TemplateParser.MaxDepth,
/// and the parser and emitter check the remaining stack as a second guard for hosts with small stacks.
/// </summary>
public class TemplateNestingTests
{
    private const int Max = TemplateParser.MaxDepth;
    private const string Q = "\"";

    // One level of each construct that nests, as (opening, closing) markup around the next level.
    public static TheoryData<string> Constructs => new()
    {
        "div", "svg", "if", "ifelse", "foreach", "component", "slot", "contextslot", "errorboundary", "suspense", "mixed",
    };

    private static (string Open, string Close) Level(string kind, int i) => kind switch
    {
        "div" => ("<div>", "</div>"),
        "svg" => ("<g>", "</g>"),
        "if" => ($"@if (Flag) {{\n<div>", "</div>\n}\n"),
        "ifelse" => ($"@if (Flag) {{\n<div>", "</div>\n} else {\n<span>no</span>\n}\n"),
        "foreach" => ($"@foreach (var a{i} in Items) {{\n<div>", "</div>\n}\n"),
        "component" => ("<Box>", "</Box>"),
        "slot" => ($"<Box><template slot={Q}ChildContent{Q}>", "</template></Box>"),
        "contextslot" => ($"<Lister><template slot={Q}Row{Q} context={Q}r{i}{Q}>", "</template></Lister>"),
        "errorboundary" => ("<ErrorBoundary><div>", $"</div><template slot={Q}Fallback{Q} context={Q}e{i}{Q}><p>err</p></template></ErrorBoundary>"),
        "suspense" => ("<Suspense><div>", $"</div><template slot={Q}Fallback{Q}><p>wait</p></template></Suspense>"),
        "mixed" => Level(new[] { "div", "if", "foreach", "slot", "contextslot", "errorboundary" }[i % 6], i),
        _ => throw new System.ArgumentException(kind),
    };

    /// <summary>A template whose markup nests <paramref name="levels"/> deep (the root element counts as one).</summary>
    internal static string Nested(string kind, int levels)
    {
        var open = new System.Text.StringBuilder();
        var close = new System.Text.StringBuilder();
        var depth = 2; // the root element and the innermost <b>
        var i = 0;
        while (depth < levels)
        {
            var (o, c) = Level(kind, i++);
            // Count the levels this construct opens: each element and each { } block.
            var opens = CountLevels(o);
            if (depth + opens > levels)
            {
                // Top up with plain elements to land exactly on the requested depth.
                (o, c, opens) = (kind == "svg" ? "<g>" : "<div>", kind == "svg" ? "</g>" : "</div>", 1);
            }

            open.Append(o);
            close.Insert(0, c);
            depth += opens;
        }

        Assert.Equal(levels, depth);
        var root = kind == "svg" ? "svg" : "div";
        return $"<{root}>\n{open}<b>x</b>{close}</{root}>\n@code {{\n    public bool Flag {{ get; set; }}\n    public List<int> Items {{ get; }} = new();\n}}\n";
    }

    // Elements (not counting closing tags) plus '{' blocks in a fragment of markup.
    private static int CountLevels(string markup)
    {
        var n = 0;
        for (var k = 0; k < markup.Length; k++)
        {
            if (markup[k] == '<' && k + 1 < markup.Length && char.IsLetter(markup[k + 1]))
            {
                n++;
            }
            else if (markup[k] == '{')
            {
                n++;
            }
        }

        return n;
    }

    private static CompiledTemplate Compile(string text) =>
        TemplateCompiler.Compile("C:\\p\\Deep.nwui", text, "App", "C:\\p\\");

    /// <summary>Runs <paramref name="action"/> on a thread with a small stack, like a constrained build host.</summary>
    private static T OnThread<T>(int stackBytes, System.Func<T> action)
    {
        T result = default!;
        System.Exception? error = null;
        var thread = new System.Threading.Thread(
            () =>
            {
                try
                {
                    result = action();
                }
                catch (System.Exception ex)
                {
                    error = ex;
                }
            },
            stackBytes);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw new System.InvalidOperationException("The action threw on the small-stack thread.", error);
        }

        return result;
    }

    [Theory]
    [MemberData(nameof(Constructs))]
    public void Every_construct_compiles_at_the_limit_on_a_1_MB_stack(string kind)
    {
        // 1 MB is the default thread stack on 64-bit Windows; generator hosts don't go below it.
        var result = OnThread(1024 * 1024, () => Compile(Nested(kind, Max)));

        Assert.Null(result.Diagnostic);
        Assert.NotNull(result.Source);
    }

    [Theory]
    [MemberData(nameof(Constructs))]
    public void One_level_past_the_limit_is_an_error_at_the_element_or_block_that_went_over(string kind)
    {
        var text = Nested(kind, Max + 1);

        var result = Compile(text);

        Assert.Null(result.Source);
        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains($"nested more than {Max} levels", result.Diagnostic.Message);
        var at = text.Substring(result.Diagnostic.Span.Start, result.Diagnostic.Span.Length);
        Assert.True(at.StartsWith("<", System.StringComparison.Ordinal) || at == "{", $"Error points at '{at}'.");
    }

    [Theory]
    [InlineData("div", 100_000)]
    [InlineData("if", 50_000)]
    public void Very_deep_markup_is_an_error_not_a_crash(string kind, int levels)
    {
        var text = Nested(kind, levels);

        var result = OnThread(1024 * 1024, () => Compile(text));

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains($"nested more than {Max} levels", result.Diagnostic.Message);
    }

    [Fact]
    public void Deep_unclosed_markup_is_still_a_nesting_error()
    {
        // Never closed: the nesting limit trips before the parser reaches the end of the file.
        var text = string.Concat(Enumerable.Repeat("<div>", 10_000));

        var result = Compile(text);

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
    }

    [Fact]
    public void A_host_with_too_small_a_stack_gets_an_error_not_a_crash()
    {
        // The limit is sized for ordinary stacks; on a far smaller one the stack checks trip first.
        var result = OnThread(192 * 1024, () => Compile(Nested("mixed", Max)));

        Assert.Null(result.Source);
        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains("too deeply to compile on this build host", result.Diagnostic.Message);
    }

    [Fact]
    public void Props_and_type_parameters_of_a_too_deep_template_are_skipped_quietly()
    {
        // These read other templates for their props and @typeparam; Compile reports that file's error.
        var text = "@typeparam T\n" + Nested("div", Max + 1);

        Assert.Empty(TemplateCompiler.PropsOf("C:\\p\\Deep.nwui", text));
        Assert.Null(TemplateCompiler.GenericComponentOf("C:\\p\\Deep.nwui", text));
    }

    [Fact]
    public void The_generator_reports_too_deep_markup_against_the_template()
    {
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Deep.nwui", Nested("div", 5_000)) });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        var error = Assert.Single(diagnostics);
        Assert.Equal("NWUI002", error.Id);
        Assert.Equal("C:\\p\\Deep.nwui", error.Location.GetLineSpan().Path);
    }

    // Constructs whose generated code doesn't nest Slot lambdas. Nested slots also compile at the limit, but
    // only once their lambdas name the Content[] overload (#114); until then 30 nested slots take hours.
    public static TheoryData<string> SlotFreeConstructs => new()
    {
        "div", "svg", "if", "ifelse", "foreach", "errorboundary", "suspense",
    };

    [Theory]
    [MemberData(nameof(SlotFreeConstructs))]
    public void Generated_code_at_the_limit_compiles_on_a_1_MB_stack(string kind)
    {
        // The limit also has to keep the generated C# within what the C# compiler can bind: deeper
        // components get CS8078 and deeper @if blocks overflow the compiler's own stack.
        var errors = OnThread(1024 * 1024, () => CompileGenerated(Nested(kind, Max)));

        Assert.Empty(errors);
    }

    private static List<Diagnostic> CompileGenerated(string deep)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        var compilation = CSharpCompilation.Create("T", Array.Empty<SyntaxTree>(), refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Box.nwui", "<div>@render(ChildContent)</div>\n@code {\n    public Slot? ChildContent { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Lister.nwui", "<div>@render(Row, 1)</div>\n@code {\n    public Slot<int>? Row { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Deep.nwui", deep),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);
        return genDiagnostics.Concat(output.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }
}
