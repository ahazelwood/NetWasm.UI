using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// The generator passes content that is only text as <see cref="Slot(string)"/> only to slot properties marked
/// <see cref="SlotTextAttribute"/>, found in this project's components and in referenced libraries; every other slot
/// keeps the lambda form, so apps that don't use such components compile as before.
/// </summary>
public class SlotTextGeneratorTests
{
    private const string Components = """
        public sealed class Card : NetWasm.UI.Component
        {
            public NetWasm.UI.Slot? ChildContent { get; set; }
            protected override NetWasm.UI.Node Build() => null!;
        }
        public sealed class Option : NetWasm.UI.Component
        {
            [NetWasm.UI.SlotText] public NetWasm.UI.Slot? ChildContent { get; set; }
            protected override NetWasm.UI.Node Build() => null!;
        }
        public abstract class Labeled : NetWasm.UI.Component
        {
            [NetWasm.UI.SlotText] public NetWasm.UI.Slot? Label { get; set; }
        }
        public sealed class Field : Labeled
        {
            protected override NetWasm.UI.Node Build() => null!;
        }
        public static class Helpers { public static int Twice(int x) => x * 2; }
        """;

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private static CSharpCompilation Compilation(string code, bool primitives = true)
    {
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Component).Assembly.Location),
        };
        if (primitives)
        {
            references.Add(MetadataReference.CreateFromFile(typeof(NetWasm.UI.Primitives.SelectItem).Assembly.Location));
        }

        return CSharpCompilation.Create("T", new[] { CSharpSyntaxTree.ParseText(code) }, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static GeneratorDriver Driver(string template) =>
        CSharpGeneratorDriver.Create(
            new[] { GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) },
            new AdditionalText[] { new Text("C:\\p\\Host.nwui", template) },
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    private static string Source(GeneratorDriver driver) =>
        driver.GetRunResult().Results.Single().GeneratedSources.Single().SourceText.ToString();

    private static IncrementalGeneratorRunStep Step(GeneratorDriver driver, string name) =>
        Assert.Single(driver.GetRunResult().Results.Single().TrackedSteps[name]);

    [Fact]
    public void Only_slots_marked_SlotText_get_the_text_form()
    {
        var driver = Driver("""
            @using NetWasm.UI.Primitives
            <div>
                <Card>Plain</Card>
                <Option>Marked</Option>
                <Field><template slot="Label">Inherited</template></Field>
                <SelectItem Value="fr">France</SelectItem>
                <MenuItem>Save</MenuItem>
                <MenuCheckboxItem>Wrap</MenuCheckboxItem>
                <MenuRadioItem Value="a">Alpha</MenuRadioItem>
                <MenuLabel>Label</MenuLabel>
            </div>
            """).RunGenerators(Compilation(Components));
        var source = Source(driver);

        Assert.Contains("new global::NetWasm.UI.Slot(\"Marked\")", source);
        Assert.Contains("new global::NetWasm.UI.Slot(\"Inherited\")", source);
        Assert.Contains("new global::NetWasm.UI.Slot(\"France\")", source);
        Assert.Contains("new global::NetWasm.UI.Slot(\"Save\")", source);
        Assert.Contains("new global::NetWasm.UI.Slot(\"Wrap\")", source);
        Assert.Contains("new global::NetWasm.UI.Slot(\"Alpha\")", source);
        Assert.DoesNotContain("Slot(\"Plain\")", source);
        Assert.DoesNotContain("Slot(\"Label\")", source);
    }

    [Fact]
    public void Without_any_SlotText_property_text_content_keeps_the_lambda()
    {
        var driver = Driver("<div><Card>Plain</Card><button>Go</button></div>")
            .RunGenerators(Compilation(Components.Replace("[NetWasm.UI.SlotText] ", string.Empty), primitives: false));

        Assert.Equal(string.Empty, Step(driver, TemplateCompiler.TextSlotsStep).Outputs.Single().Value);
        Assert.Contains(
            "new global::NetWasm.UI.Slot((global::System.Func<global::NetWasm.UI.Content[]>)(() => new global::NetWasm.UI.Content[] {",
            Source(driver));
        Assert.DoesNotContain("Slot(\"Plain\")", Source(driver));
    }

    [Fact]
    public void A_referenced_library_gives_its_SlotText_properties()
    {
        var slots = TemplateCompiler.LibraryTextSlotsOf(Compilation("class C { }"), default).Split('|');

        Assert.Equal(
            new[] { "MenuCheckboxItem.ChildContent", "MenuItem.ChildContent", "MenuRadioItem.ChildContent", "SelectItem.ChildContent" },
            slots.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void An_unrelated_edit_reads_no_library_again_and_keeps_the_set()
    {
        var compilation = Compilation(Components);
        var driver = Driver("<div><Option>Marked</Option></div>").RunGenerators(compilation);
        Assert.Contains("Option.ChildContent", (string)Step(driver, TemplateCompiler.TextSlotsStep).Outputs.Single().Value!);

        var tree = compilation.SyntaxTrees.Single();
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(Components.Replace("x * 2", "x * 3"))));

        Assert.Equal(IncrementalStepRunReason.Cached, Step(driver, TemplateCompiler.LibraryTextSlotsStep).Outputs.Single().Reason);
        Assert.Contains(Step(driver, TemplateCompiler.TextSlotsStep).Outputs.Single().Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged });
    }
}
