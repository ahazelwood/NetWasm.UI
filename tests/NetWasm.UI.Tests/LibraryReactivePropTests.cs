using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>Prop&lt;T&gt;</c> properties of components from referenced assemblies: a tag passes a getter, as for the project's
/// own components, so the component follows the expression. Every case compiles the generated code.
/// </summary>
public class LibraryReactivePropTests
{
    private const string Build = " protected override NetWasm.UI.Node Build() => null!; }";

    private const string Kit =
        "namespace Kit { public abstract class Base : NetWasm.UI.Component { public NetWasm.UI.Prop<bool> Busy { get; set; } }"
        + " public sealed class Bar : Base { public NetWasm.UI.Prop<int> Value { get; set; } public NetWasm.UI.Prop<string?> Label { get; set; } public int Max { get; set; }" + Build
        + " public sealed class Rows<T> : Base { public T? First { get; set; }" + Build + " }";

    private const string Code = "\n@code { NetWasm.UI.Reactive.Signal<int> Count = new(1); int N() { return 1; } }";

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private static GeneratorDriver Driver(params (string Name, string Text)[] templates) =>
        CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            templates.Select(t => (AdditionalText)new Text("C:\\p\\" + t.Name + ".nwui", t.Text)),
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    // The code generated for the template, on one line; it must compile.
    private static string Compile(string host, string[] libraries, string code = "", params (string Name, string Text)[] templates)
    {
        var references = libraries.Select((l, i) => LazyComponentGeneratorTests.Library("Kit" + i, l)).ToArray();
        var run = Driver(templates.Prepend(("Host", host + Code)).ToArray())
            .RunGeneratorsAndUpdateCompilation(LazyComponentGeneratorTests.Compilation("App", code, references), out var output, out var generator);

        Assert.Empty(generator);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var source = run.GetRunResult().Results.Single().GeneratedSources.Single(s => s.HintName.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).SourceText.ToString();
        return string.Join(" ", source.Split('\n').Where(l => !l.StartsWith('#')).Select(l => l.Trim()));
    }

    [Theory]
    [InlineData("<Bar Value=\"@(N() + 1)\" />", "() => N() + 1")]
    [InlineData("<Bar Value=\"@Count\" />", "() => Count")]
    [InlineData("<Bar Label=\"n: @N()\" />", "() => ")]
    [InlineData("<Bar Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<Rows T=\"int\" Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<Rows First=\"@N()\" Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    public void A_tag_passes_a_getter(string tag, string getter) =>
        Assert.Contains(getter, Compile("@using Kit\n<div>" + tag + "</div>", new[] { Kit }));

    [Theory]
    [InlineData("<Bar Max=\"@N()\" />")]
    [InlineData("<Bar Busy=\"@true\" Value=\"@(5)\" />")]
    [InlineData("<Bar Busy Label=\"@null\" />")]
    public void A_plain_property_or_a_fixed_value_gets_none(string tag) =>
        Assert.DoesNotContain("() =>", Compile("@using Kit\n<div>" + tag + "</div>", new[] { Kit }));

    [Theory]
    [InlineData("new(() => N())")]
    [InlineData("new NetWasm.UI.Prop<int>(() => N())")]
    public void A_prop_made_in_the_attribute_still_compiles(string value) =>
        Assert.Contains("() => N()", Compile("@using Kit\n<div><Bar Value=\"@(" + value + ")\" /></div>", new[] { Kit }));

    [Fact]
    public void The_projects_own_component_wins_over_a_librarys()
    {
        const string host = "<div><Bar Value=\"@N()\" /></div>";

        Assert.DoesNotContain("() =>", Compile(host, new[] { Kit }, "public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; }" + Build));
        Assert.DoesNotContain("() =>", Compile(host, new[] { Kit }, templates: ("Bar", "<b></b>\n@code { public int Value { get; set; } }")));
    }

    [Fact]
    public void Libraries_that_disagree_on_a_property_get_its_value()
    {
        const string other = "namespace Other { public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; } public NetWasm.UI.Prop<bool> Busy { get; set; }" + Build + " }";
        const string host = "<div><Bar Value=\"@N()\" Busy=\"@(N() > 1)\" /></div>";

        foreach (var ns in new[] { "Kit", "Other" })
        {
            var source = Compile("@using " + ns + "\n" + host, new[] { Kit, other });
            Assert.Contains("() => N() > 1", source);
            Assert.DoesNotContain("() => N() }", source);
            Assert.DoesNotContain("() => N())", source);
        }
    }

    [Fact]
    public void An_alias_means_the_component_it_names()
    {
        const string other = "namespace Other { public sealed class Meter : NetWasm.UI.Component { public int Value { get; set; }" + Build + " }";

        Assert.Contains("() => N()", Compile("@using Gauge = Kit.Bar\n<div><Gauge Value=\"@N()\" /></div>", new[] { Kit }));
        Assert.DoesNotContain("() =>", Compile("@using Bar = Other.Meter\n<div><Bar Value=\"@N()\" /></div>", new[] { Kit, other }));
        Assert.DoesNotContain("() =>", Compile("<div><Bar Value=\"@N()\" /></div>", new[] { Kit, other }, "global using Bar = Other.Meter;"));
    }

    [Fact]
    public void An_unrelated_edit_reads_no_library_again()
    {
        const string code = "class Other { int X() => 1; }";
        var compilation = LazyComponentGeneratorTests.Compilation("App", code, LazyComponentGeneratorTests.Library("Kit", Kit));
        var driver = Driver(("Host", "@using Kit\n<div><Bar Value=\"@N()\" /></div>" + Code)).RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(code.Replace("=> 1", "=> 2"))));

        var steps = driver.GetRunResult().Results.Single().TrackedSteps;
        Assert.Equal(IncrementalStepRunReason.Cached, steps[TemplateCompiler.LibraryReactivePropsStep].Single().Outputs.Single().Reason);
        Assert.Contains(steps[TemplateCompiler.ReactivePropsStep].Single().Outputs.Single().Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged });
    }
}