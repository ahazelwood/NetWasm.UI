using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// How the generator finds components named <c>Lazy</c> in referenced libraries
/// (<see cref="TemplateCompiler.LibraryLazyPropertiesOf"/>), and that it reads them only when the references change.
/// </summary>
public class LazyComponentLookupTests
{
    private static CSharpCompilation Compilation(params MetadataReference[] extra) =>
        CSharpCompilation.Create(
            "App",
            new[] { CSharpSyntaxTree.ParseText("class C { }") },
            new MetadataReference[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Component).Assembly.Location),
            }.Concat(extra),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private const string Component = "protected override NetWasm.UI.Node Build() => null!;";

    [Fact]
    public void A_public_component_named_Lazy_in_any_namespace_gives_its_properties()
    {
        var kit = LazyComponentGeneratorTests.Library("Kit", $$"""
            namespace Kit.Deep.Inner { public sealed class Lazy : NetWasm.UI.Component { public string Piece { get; set; } = ""; {{Component}} } }
            public sealed class Other : NetWasm.UI.Component { public string Piece { get; set; } = ""; {{Component}} }
            """);

        var found = TemplateCompiler.LibraryLazyPropertiesOf(Compilation(kit), default).Split('|');

        Assert.Contains("Lazy.Piece", found);
        Assert.Contains("Lazy.Attributes", found);   // inherited from Component
        Assert.DoesNotContain(found, p => p.StartsWith("Other.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("internal sealed class Lazy : NetWasm.UI.Component { public string Piece { get; set; } = \"\"; " + Component + " }")]
    [InlineData("public abstract class Lazy : NetWasm.UI.Component { public string Piece { get; set; } = \"\"; }")]
    [InlineData("public sealed class Lazy { public string Piece { get; set; } = \"\"; }")]                               // not a component
    [InlineData("public struct Lazy { public string Piece { get; set; } }")]
    [InlineData("public sealed class Lazier : NetWasm.UI.Component { public string Piece { get; set; } = \"\"; " + Component + " }")]
    public void A_type_a_tag_cannot_create_gives_nothing(string code)
    {
        var kit = LazyComponentGeneratorTests.Library("Kit", code);

        Assert.Equal(string.Empty, TemplateCompiler.LibraryLazyPropertiesOf(Compilation(kit), default));
    }

    [Fact]
    public void A_library_that_does_not_use_NetWasm_UI_and_NetWasm_UI_itself_give_nothing()
    {
        // NetWasm.UI's own Lazy is the built-in view (a Fragment), so a plain app finds no component of that name.
        Assert.Equal(string.Empty, TemplateCompiler.LibraryLazyPropertiesOf(Compilation(), default));

        var other = LazyComponentGeneratorTests.Library("Other", "public sealed class Lazy { public string Piece { get; set; } = \"\"; }", usesNetWasmUI: false);
        Assert.Equal(string.Empty, TemplateCompiler.LibraryLazyPropertiesOf(Compilation(other), default));
    }

    [Fact]
    public void Lazy_entries_are_kept_sorted_once_and_others_dropped()
    {
        Assert.Equal(
            "Lazy.|Lazy.Delay|Lazy.Piece",
            TemplateCompiler.LazyEntries(new[] { "Card.Title|Lazy.Piece||Lazy.", "Lazy.Piece|Lazy.Delay|Lazyish.X|lazy.Piece", "" }));
        Assert.Equal(string.Empty, TemplateCompiler.LazyEntries(Array.Empty<string>()));
    }

    [Fact]
    public void The_libraries_are_read_again_only_when_the_references_change()
    {
        var kit = LazyComponentGeneratorTests.Library("Kit", $$"""namespace Kit { public sealed class Lazy : NetWasm.UI.Component { public string Piece { get; set; } = ""; {{Component}} } }""");
        var other = CSharpSyntaxTree.ParseText("public static class Helpers { public static int Twice(int x) => x * 2; }");
        var compilation = Compilation(kit).AddSyntaxTrees(other);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) },
            new AdditionalText[] { new Text("C:\\p\\Host.nwui", "<div><Lazy piece=\"help\"><p></p></Lazy></div>") },
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        Assert.Equal("Lazy.Attributes|Lazy.Piece", Output(driver, TemplateCompiler.ComponentPropsStep).Value);

        // An edit to an unrelated C# file: the references are the same, so the libraries aren't read and the set is kept.
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText("public static class Helpers { }")));
        Assert.Equal(IncrementalStepRunReason.Cached, Output(driver, TemplateCompiler.LibraryLazyStep).Reason);
        Assert.Equal(IncrementalStepRunReason.Cached, Output(driver, TemplateCompiler.ComponentPropsStep).Reason);

        // Without the library the tag is the built-in view again.
        driver = driver.RunGenerators(Compilation());
        Assert.Equal(string.Empty, Output(driver, TemplateCompiler.ComponentPropsStep).Value);

        static (object Value, IncrementalStepRunReason Reason) Output(GeneratorDriver d, string step) =>
            Assert.Single(d.GetRunResult().Results.Single().TrackedSteps[step]).Outputs.Single();
    }

    [Fact]
    public void References_without_a_compilation_or_whose_compilation_is_gone_give_nothing()
    {
        Assert.Equal(string.Empty, LibraryReferences.None.LazyProperties(default));

        var gone = Unrooted();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(string.Empty, gone.LazyProperties(default));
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
