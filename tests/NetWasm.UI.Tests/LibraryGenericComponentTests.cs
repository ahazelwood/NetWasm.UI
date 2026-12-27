using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Generic components from referenced assemblies: a tag gives their type arguments or infers them, as for the
/// project's own. Every case compiles the generated code, which is where a wrong choice shows (CS0305).
/// </summary>
public class LibraryGenericComponentTests
{
    private const string Build = " protected override NetWasm.UI.Node Build() => null!; }";

    private const string Kit = """
        namespace Kit
        {
            public sealed class Table<TRow> : NetWasm.UI.Component where TRow : notnull
            {
                public required System.Collections.Generic.IReadOnlyList<TRow> Items { get; init; }
                public NetWasm.UI.Prop<TRow?> Current { get; set; }
                public string Caption { get; set; } = "";
                public NetWasm.UI.Slot<TRow>? Row { get; set; }
                protected override NetWasm.UI.Node Build() => null!;
            }
        }
        """;

    private const string Code = "@code { public string[] Names = { }; public string Name() => \"\"; }";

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

    // The code generated for the template, which must compile.
    private static string Compile(string host, string code, string[] libraries, params (string Name, string Text)[] templates)
    {
        var references = libraries.Select((l, i) => LazyComponentGeneratorTests.Library("Kit" + i, l)).ToArray();
        var run = Driver(templates.Prepend(("Host", host)).ToArray())
            .RunGeneratorsAndUpdateCompilation(LazyComponentGeneratorTests.Compilation("App", code, references), out var output, out var generator);

        Assert.Empty(generator);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return run.GetRunResult().Results.Single().GeneratedSources.Single(s => s.HintName.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).SourceText.ToString();
    }

    [Theory]
    [InlineData("TRow=\"string\" ")]
    [InlineData("")]
    public void A_tag_gives_the_type_arguments_or_infers_them(string typeArguments)
    {
        var source = Compile(
            "@using Kit\n<div><Table " + typeArguments + "Items=\"@Names\" Current=\"@Name()\" Caption=\"All\"><template slot=\"Row\" context=\"row\"><b>@row.Length</b></template></Table></div>\n" + Code,
            string.Empty,
            new[] { Kit });

        // Both forms pass a Prop<T> as a getter, so that the component follows the expression.
        var code = string.Join(" ", source.Split('\n').Where(l => !l.StartsWith('#')).Select(l => l.Trim()));
        Assert.Contains("() => Name()", code);
    }

    [Fact]
    public void The_projects_own_component_wins_over_a_librarys()
    {
        const string plain = "public sealed class Table : NetWasm.UI.Component { public string Items { get; set; } = \"\";" + Build;
        const string generic = "public sealed class Table<T> : NetWasm.UI.Component { public T? Items { get; set; }" + Build;

        Compile("<div><Table Items=\"a\" /></div>", plain, new[] { Kit });
        Compile("<div><Table Items=\"a\" /></div>", string.Empty, new[] { Kit }, ("Table", "<b></b>\n@code { public string Items { get; set; } = \"\"; }"));
        Assert.Contains("Table<int>", Compile("<div><Table T=\"int\" Items=\"@(1)\" /></div>", generic, new[] { Kit }));
    }

    [Fact]
    public void A_component_without_type_parameters_may_share_the_name()
    {
        const string plain = "namespace Kit { public sealed class Table : NetWasm.UI.Component { public string Title { get; set; } = \"\";" + Build + " }";
        const string host = "@using Kit\n<div><Table Title=\"a\" /><Table TRow=\"string\" Items=\"@Names\" /></div>\n" + Code;

        Compile(host, string.Empty, new[] { Kit + plain });
        Compile(host, string.Empty, new[] { Kit, plain });
    }

    [Fact]
    public void Two_libraries_may_have_a_component_of_the_same_name()
    {
        const string other = "namespace Other { public sealed class Table<TRow> : NetWasm.UI.Component { public TRow? Items { get; set; }" + Build + " }";

        Compile("@using Kit\n<div><Table TRow=\"string\" Items=\"@Names\" /></div>\n" + Code, string.Empty, new[] { Kit, other });
        Compile("@using Other\n<div><Table TRow=\"string[]\" Items=\"@Names\" /></div>\n" + Code, string.Empty, new[] { Kit, other });
    }

    [Theory]
    [InlineData("@using Table = Kit.Table<string>\n", "")]
    [InlineData("", "global using Table = Kit.Table<string>;")]
    public void An_alias_of_a_librarys_component_still_works(string directive, string code) =>
        Compile(directive + "<div><Table Items=\"@Names\" Current=\"@Name()\" /></div>\n" + Code, code, new[] { Kit });

    [Fact]
    public void An_unrelated_edit_reads_no_library_again_and_compiles_no_template()
    {
        const string code = "class Other { int X() => 1; } class Base { } class Derived : Base { }";
        var compilation = LazyComponentGeneratorTests.Compilation("App", code, LazyComponentGeneratorTests.Library("Kit", Kit));
        var driver = Driver(("Host", "@using Kit\n<div><Table Items=\"@Names\" /></div>\n" + Code)).RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(code.Replace("=> 1", "=> 2"))));

        var steps = driver.GetRunResult().Results.Single().TrackedSteps;
        Assert.Equal(IncrementalStepRunReason.Cached, steps[TemplateCompiler.LibraryGenericsStep].Single().Outputs.Single().Reason);
        Assert.Contains(steps[TemplateCompiler.GenericsStep].Single().Outputs.Single().Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged });
    }
}
