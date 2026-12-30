using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><c>Html.Watch</c>, and the <c>[Watch]</c> and <c>[Effect]</c> methods of a template.</summary>
public class WatchTests : RendererTest
{
    [Fact]
    public void It_calls_with_the_new_and_old_value_and_not_at_the_start()
    {
        var log = new List<string>();
        var n = new Signal<int>(1);
        var other = new Signal<int>(0);
        Watch(() => n.Value * 10, (now, before) => log.Add(before + ">" + now + ":" + other.Value));
        Assert.Empty(log);

        n.Value = 2;
        other.Value = 5;     // only read in the handler
        n.Value = 3;
        Assert.Equal(["10>20:0", "20>30:5"], log);
    }

    [Fact]
    public void Several_writes_of_one_update_are_one_change_and_none_when_the_value_ends_the_same()
    {
        var log = new List<string>();
        var n = new Signal<int>(1);
        Watch(n, (now, before) => log.Add(before + ">" + now));
        Watch(() => n.Value > 0, now => log.Add("positive " + now));

        Scheduler.Batch(() => { n.Value = 2; n.Value = 3; });
        Scheduler.Batch(() => { n.Value = 9; n.Value = 3; });
        n.Value = -1;
        Assert.Equal(["1>3", "3>-1", "positive False"], log);
    }

    [Fact]
    public void Disposing_the_handle_or_the_component_stops_it()
    {
        var log = new List<string>();
        var n = new Signal<int>(0);
        var show = new Signal<bool>(true);
        var handle = Watch(n, now => log.Add("handle " + now));
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(new Lambda(() =>
        {
            Watch(n, now => log.Add("part " + now));
            return P();
        }))))), "#app");

        n.Value = 1;
        handle.Dispose();
        handle.Dispose();
        n.Value = 2;
        show.Value = false;
        n.Value = 3;
        Assert.Equal(["handle 1", "part 1", "part 2"], log);
    }

    [Fact]
    public void An_error_of_the_handler_goes_to_the_boundary_and_the_watch_goes_on()
    {
        var log = new List<string>();
        var n = new Signal<int>(0);
        App.OnError = ex => log.Add(ex.Message);
        try
        {
            Watch(n, (now, before) => throw new InvalidOperationException(before + ">" + now));
            n.Value = 1;
            n.Value = 2;
        }
        finally
        {
            App.OnError = null;
        }

        Assert.Equal(["0>1", "1>2"], log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_getter_that_throws_is_reported_and_the_watch_goes_on(bool through)
    {
        var log = new List<string>();
        var bad = new Signal<bool>(false);
        var n = new Signal<int>(1);
        int Read() => bad.Value ? throw new InvalidOperationException("bad") : n.Value;
        var part = new Computed<int>(Read);
        App.OnError = ex => log.Add(ex.Message);
        try
        {
            Watch(() => through ? part.Value : Read(), (now, before) => log.Add(before + ">" + now));
            bad.Value = true;
            bad.Value = false;      // the value is the one from before: no call
            n.Value = 2;
            bad.Value = true;
            n.Value = 3;            // not read while bad
            bad.Value = false;
            n.Value = 4;
        }
        finally
        {
            App.OnError = null;
        }

        Assert.Equal(["bad", "1>2", "bad", "2>3", "3>4"], log);
    }

    [Fact]
    public void The_handler_may_write_what_it_watches()
    {
        var log = new List<string>();
        var n = new Signal<int>(0);
        Watch(n, (now, before) =>
        {
            log.Add(before + ">" + now);
            n.Value = Math.Min(now, 5);
        });

        n.Value = 9;
        Assert.Equal(["0>9", "9>5"], log);
    }

    [Fact]
    public void A_templates_methods_start_after_OnInit_and_stop_with_it()
    {
        var host = new WatchHost();
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(host)))), "#app");
        Assert.Equal(["size 1"], host.Log);
        host.Log.Clear();

        host.Size = 2;
        Assert.Equal(["size 2", "1>2"], host.Log);
        host.Log.Clear();

        host.Name.Value = "b";
        Assert.Equal(["any", "name b2"], host.Log);
        host.Part.Open = true;
        Assert.Equal("any", host.Log[^1]);
        Assert.Equal(3, host.Log.Count);

        show.Value = false;
        host.Size = 3;
        host.Name.Value = "c";
        Assert.Equal(3, host.Log.Count);
    }

    [Theory]
    [InlineData("[Effect] void M(int n) { }", "can't have parameters")]
    [InlineData("[Effect] int M() => 1;", "must return void")]
    [InlineData("[Effect] void M<T>() { }", "no type parameters")]
    [InlineData("[Watch(nameof(N))] void M(int a, int b, int c) { }", "takes the new value and the old one")]
    [InlineData("[Watch(nameof(N))] async Task M() { }", "must return void")]
    [InlineData("[Watch] void M() { }", "needs the member to follow")]
    [InlineData("[Watch(\"N + 1\")] void M() { }", "needs the member to follow")]
    [InlineData("class Inner { [Effect] void M() { } }", "a type inside the component")]
    [InlineData("[Watch(nameof(N))] void M() { }", "whose changes nothing can see")]
    [InlineData("string? S { get; set; } [Watch(\"S\")] void M() { }", "whose changes nothing can see")]
    [InlineData("enum E { A } E K; [Watch(nameof(K))] void M() { }", "whose changes nothing can see")]
    [InlineData("void Host() { [Effect] void M() { } M(); }", "a function inside a method")]
    [InlineData("void Host() { [Watch(nameof(N))] void M() { } M(); }", "a function inside a method")]
    public void A_method_that_does_not_fit_is_an_error_at_its_name(string member, string message)
    {
        var t = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@code {\n    int N = 1;\n    " + member + "\n}\n", "App", "C:\\p");

        Assert.Equal("NWUI025", t.Diagnostic!.Id);
        Assert.Contains(message, t.Diagnostic.Message);
        Assert.Equal(3, t.Diagnostic.Lines.Start.Line);

        // As the build reports it: with its own id and title, not those of a syntax error.
        var reported = Assert.Single(Generate("<p></p>\n@code {\n    int N = 1;\n    " + member + "\n}\n", "").Diagnostics);
        Assert.Equal(("NWUI025", "Invalid [Effect] or [Watch] method"), (reported.Id, reported.Descriptor.Title.ToString()));
        Assert.Contains(message, reported.GetMessage());
    }

    // An app's own attribute, in its C# code or in a library, however the template names it. OWN stands for its two classes.
    [Theory]
    [InlineData("", "[Effect] int Boom(int n) => n;", "namespace App { OWN }")]
    [InlineData("", "[Watch(\"some topic\")] void Topic() { }", "namespace App { OWN }")]
    [InlineData("", "[Effect] void Boom() { }", "OWN")]
    [InlineData("", "[App.Game.Effect] void Boom() { }", "namespace App.Game { OWN }")]
    [InlineData("", "[Game.WatchAttribute(\"some topic\")] void Topic() { }", "namespace App.Game { OWN }")]
    [InlineData("", "[global::Game.Effect] void Boom() { }", "namespace Game { OWN }")]
    [InlineData("@using G = Game\n", "[G.Effect] void Boom() { }", "namespace Game { OWN }")]
    [InlineData("@using EffectAttribute = Game.EffectAttribute\n", "[Effect] void Boom() { }", "namespace Game { OWN }")]
    [InlineData("@namespace App.Pages.Deep\n", "[Effect] void Boom() { }", "namespace App.Pages { OWN }")]
    [InlineData("", "[Effect] void Boom() { } OWN", "")]
    public void An_attribute_of_the_apps_own_is_not_the_librarys(string usings, string members, string code)
    {
        const string own = "public class EffectAttribute : System.Attribute { } public class WatchAttribute(string topic) : System.Attribute { public string Topic => topic; }";
        var template = usings + "<p></p>\n@code { " + members.Replace("OWN", own) + " }\n";
        code = code.Replace("OWN", own);
        foreach (var generated in new[] { Generate(template, code), Generate(template, "", [LazyComponentGeneratorTests.Library("Kit", code)]) })
        {
            Assert.Empty(generated.Diagnostics);
            Assert.DoesNotContain("Reactive.Effect(", generated.Source);
            Assert.DoesNotContain("Html.Watch(", generated.Source);
            Assert.Empty(generated.Errors);
        }
    }

    [Theory]
    [InlineData("[Effect]", "namespace Other { public class EffectAttribute : System.Attribute { } }")]
    [InlineData("[Effect]", "namespace App { public class Effect { } }")]                                       // not an attribute
    [InlineData("[NetWasm.UI.Reactive.Effect]", "namespace App { public class EffectAttribute : System.Attribute { } }")]
    [InlineData("[global::NetWasm.UI.Reactive.EffectAttribute]", "namespace App { public class EffectAttribute : System.Attribute { } }")]
    [InlineData("@using R = NetWasm.UI.Reactive\n[R.Effect]", "namespace App { public class EffectAttribute : System.Attribute { } }")]
    [InlineData("@using Run = NetWasm.UI.Reactive.EffectAttribute\n[Run]", "")]
    [InlineData("@namespace NetWasm.UI.Pages\n[Reactive.Effect]", "")]
    public void The_librarys_attribute_is_found_however_it_is_written(string attribute, string code)
    {
        var line = attribute.LastIndexOf('\n') + 1;
        var generated = Generate(attribute[..line] + "<p></p>\n@code { " + attribute[line..] + " void Boom() { } }\n", code);

        Assert.Empty(generated.Diagnostics);
        Assert.Contains("Reactive.Effect(", generated.Source);
        Assert.Empty(generated.Errors);
    }

    [Theory]
    [InlineData("DEBUG", true)]
    [InlineData("TRACE;DEBUG", true)]
    [InlineData("TRACE", false)]
    public void A_method_inside_an_if_starts_when_it_is_compiled(string symbols, bool starts)
    {
        var generated = Generate("<p></p>\n@code {\n#if DEBUG\n    [Effect] void M() { }\n#endif\n}\n", "", symbols: symbols);

        Assert.Empty(generated.Diagnostics);
        Assert.Equal(starts, generated.Source.Contains("Reactive.Effect(", StringComparison.Ordinal));
        Assert.Empty(generated.Errors);
    }

    // Runs the generator over Host.nwui in a project App with the given C# code.
    private static (string Source, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> Errors) Generate(
        string template, string code, MetadataReference[]? extra = null, string symbols = "")
    {
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols(symbols.Split(';', StringSplitOptions.RemoveEmptyEntries));
        var compilation = LazyComponentGeneratorTests.Compilation("App", "", extra ?? []);
        compilation = compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(code, options));
        var run = CSharpGeneratorDriver.Create([new TemplateGenerator().AsSourceGenerator()], [new HostText(template)], options, new HostOptions())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var source = string.Concat(run.GetRunResult().Results.Single().GeneratedSources.Select(s => s.SourceText.ToString()));
        return (source, diagnostics, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList());
    }

    private sealed class HostText(string text) : AdditionalText
    {
        public override string Path => "C:\\p\\Host.nwui";

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) => Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private sealed class HostOptions : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider
    {
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GlobalOptions { get; } = new Values(new() { ["build_property.RootNamespace"] = "App", ["build_property.ProjectDir"] = "C:\\p\\" });

        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values(new());

        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Values(new());

        private sealed class Values(Dictionary<string, string> values) : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
        }
    }

    [Theory]
    [InlineData("[Effect] void M() { }", "new Effect(M);")]
    [InlineData("[Watch(\"X\")] void M() { }", "Watch(() => …, M);")]
    [InlineData("void Outer() { [Effect] void M() { } M(); }", "new Effect(M);")]
    public void In_a_CSharp_file_the_attributes_are_an_error(string member, string instead)
    {
        CSharpGeneratorDriver.Create(new EffectMethodCheck())
            .RunGeneratorsAndUpdateCompilation(
                LazyComponentGeneratorTests.Compilation("App", "using NetWasm.UI.Reactive; class C { " + member + " }"), out _, out var diagnostics);

        var error = Assert.Single(diagnostics);
        Assert.Equal("NWUI025", error.Id);
        Assert.Contains(instead, error.GetMessage());
    }
}
