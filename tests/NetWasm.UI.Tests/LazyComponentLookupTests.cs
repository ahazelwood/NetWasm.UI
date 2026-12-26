using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// How the generator finds the types named <c>Lazy</c> (<see cref="LazyName"/>), and that it reads libraries only when
/// the references change and compiles again only the templates with a <c>&lt;Lazy&gt;</c> tag.
/// </summary>
public class LazyComponentLookupTests
{
    private const string Component = "public string piece { get; set; } = \"\"; protected override NetWasm.UI.Node Build() => null!;";

    private static CSharpCompilation Compilation(params MetadataReference[] extra) =>
        LazyComponentGeneratorTests.Compilation("App", "class C { }", extra);

    [Fact]
    public void A_librarys_types_named_Lazy_are_listed_with_their_namespace_and_kind()
    {
        var kit = LazyComponentGeneratorTests.Library("Kit", $$"""
            namespace Kit.Deep.@class { public sealed class Lazy : NetWasm.UI.Component { {{Component}} } }
            namespace Kit { public abstract class Lazy : NetWasm.UI.Component { } public sealed class Lazy<T> : NetWasm.UI.Component { {{Component}} } }
            namespace Hidden { internal sealed class Lazy : NetWasm.UI.Component { {{Component}} } }
            public struct Lazy { }
            public sealed class Lazier : NetWasm.UI.Component { {{Component}} }
            """);

        var found = LazyName.LibraryTypesOf(Compilation(kit), default).Split('|');

        // Also NetWasm.UI's own Lazy (the built-in view, no component) and the framework's Lazy<T>.
        Assert.Equal(
            new[] { "+Kit.Deep.class.Lazy`0", "+Kit.Lazy`1", "-Kit.Lazy`0", "-Lazy`0", "-NetWasm.UI.Lazy`0", "-System.Lazy`1" },
            found.Where(e => !e.StartsWith("-System.Lazy`2", StringComparison.Ordinal)));
    }

    [Fact]
    public void Entries_are_joined_sorted_and_once()
    {
        Assert.Equal("+A.Lazy`0|-B.Lazy`0", LazyName.Join(new[] { "-B.Lazy`0", null, "+A.Lazy`0", "", "-B.Lazy`0" }));
        Assert.Equal("+My.class.Lazy`2", LazyName.Entry(true, "My.@class", 2));
        Assert.Equal("-Lazy`0", LazyName.Entry(false, null, 0));
    }

    [Theory]
    [InlineData("Lazy = Kit.Lazy", true)]
    [InlineData("Lazy = Card", false)]                        // a type in no namespace, and no component named Lazy
    [InlineData("Kit /* Lazy = Kit.Lazy */", false)]          // an '=', but no alias
    [InlineData("var x = Kit.Lazy", false)]                   // C# reads these two as statements, not as using directives
    [InlineData("(x = Kit.Lazy)", false)]
    public void Only_an_alias_named_Lazy_gives_the_name_a_meaning(string directive, bool component) =>
        Assert.Equal(component, LazyName.IsComponent("+Kit.Lazy`0", "App", new[] { new Directive(directive, 0) }, 0));

    [Fact]
    public void A_template_named_Lazy_is_listed_and_one_that_does_not_parse_is_not()
    {
        Assert.Equal("+App.Pages.Lazy`0", TemplateCompiler.LazyComponentOf("C:\\p\\Pages\\Lazy.nwui", "<div></div>", "App", "C:\\p\\"));
        Assert.Equal("+Kit.Lazy`1", TemplateCompiler.LazyComponentOf("C:\\p\\Lazy.nwui", "@namespace Kit\n@typeparam T\n<div></div>", "App", "C:\\p\\"));
        Assert.Null(TemplateCompiler.LazyComponentOf("C:\\p\\Lazy.nwui", "<div>", "App", "C:\\p\\"));
        Assert.Null(TemplateCompiler.LazyComponentOf("C:\\p\\Lazier.nwui", "<div></div>", "App", "C:\\p\\"));
    }

    [Fact]
    public void The_libraries_are_read_again_only_when_the_references_change()
    {
        var kit = LazyComponentGeneratorTests.Library("Kit", $$"""namespace Kit { public sealed class Lazy : NetWasm.UI.Component { {{Component}} } }""");
        var other = CSharpSyntaxTree.ParseText("public static class Helpers { public static int Twice(int x) => x * 2; }");
        var compilation = Compilation(kit).AddSyntaxTrees(other);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) },
            new AdditionalText[] { new Text("C:\\p\\Host.nwui", "@namespace Kit\n<div><Lazy piece=\"help\"></Lazy></div>") },
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        Assert.Contains("+Kit.Lazy`0", (string)Output(driver, LazyName.Step).Value);
        Assert.Contains("new Lazy", Host(driver));

        // An edit to an unrelated C# file: the references are the same, so the libraries aren't read and the set is kept.
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText("public static class Helpers { }")));
        Assert.Equal(IncrementalStepRunReason.Cached, Output(driver, LazyName.LibraryStep).Reason);
        Assert.Equal(IncrementalStepRunReason.Cached, Output(driver, LazyName.Step).Reason);

        // Without the library the component is gone.
        driver = driver.RunGenerators(Compilation());
        Assert.DoesNotContain("Kit.Lazy", (string)Output(driver, LazyName.Step).Value);

        static (object Value, IncrementalStepRunReason Reason) Output(GeneratorDriver d, string step) =>
            Assert.Single(d.GetRunResult().Results.Single().TrackedSteps[step]).Outputs.Single();
        static string Host(GeneratorDriver d) => Assert.Single(d.GetRunResult().Results.Single().GeneratedSources).SourceText.ToString();
    }

    [Fact]
    public void Only_a_template_with_a_Lazy_tag_compiles_from_them()
    {
        static TemplateInput Input(string text, string types) => new("C:\\p\\Host.nwui", text, null, null, false, "", "", "", "", "", lazyTypes: types);

        Assert.Equal(Input("<div></div>", ""), Input("<div></div>", "+Kit.Lazy`0"));
        Assert.NotEqual(Input("<div><Lazy /></div>", ""), Input("<div><Lazy /></div>", "+Kit.Lazy`0"));
        Assert.Equal(string.Empty, new TemplateInput("C:\\p\\Host.nwui", "<Lazy />", null, null, false, "", "", "", "", "").LazyTypes);
    }

    [Fact]
    public void A_template_emitted_without_the_projects_components_still_looks_the_name_up()
    {
        const string text = "<div><Lazy piece=\"help\"><p></p></Lazy></div>";

        Assert.Contains("new Lazy", TemplateEmitter.Emit(TemplateParser.Parse(text), text, "Host.nwui", "App", "Host", lazyTypes: "+App.Lazy`0"));
        Assert.Contains("Html.Lazy(", TemplateEmitter.Emit(TemplateParser.Parse(text), text, "Host.nwui", "App", "Host"));
    }

    [Fact]
    public void References_without_a_compilation_or_whose_compilation_is_gone_give_nothing()
    {
        Assert.Equal(string.Empty, LibraryReferences.None.LazyTypes(default));

        var gone = Unrooted();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(string.Empty, gone.LazyTypes(default));
    }

    // Made in a method of its own, so no local of the test keeps the compilation alive.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static LibraryReferences Unrooted() => new(Compilation());

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }
}
