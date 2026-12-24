using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>&lt;Lazy piece="…"&gt;</c> is the built-in lazy view only while no component class is named <c>Lazy</c>: a C#
/// component of this project or of a referenced library keeps its tag, also in an app where no template uses
/// <c>@bind-</c> (which alone used to bring in the components' properties).
/// </summary>
public class LazyComponentGeneratorTests
{
    private const string Template = "<div><Lazy piece=\"help\"><p></p></Lazy></div>";

    private const string LazyComponent = """
        namespace Kit
        {
            public sealed class Lazy : NetWasm.UI.Component
            {
                public string Piece { get; set; } = "";
                public NetWasm.UI.Slot? ChildContent { get; set; }
                protected override NetWasm.UI.Node Build() => null!;
            }
        }
        """;

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    // The runtime's own assemblies only: NetWasm.UI.dll refers to System.Runtime, so CoreLib alone can't compile a
    // class deriving from Component. The test project's other assemblies are left out, so that none of them can add a
    // component named Lazy to a case that expects to find none. Built once, as there are a couple of hundred.
    internal static readonly MetadataReference[] Framework = FrameworkReferences();

    private static MetadataReference[] FrameworkReferences()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => string.Equals(Path.GetDirectoryName(p), runtime, StringComparison.OrdinalIgnoreCase))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }

    internal static CSharpCompilation Compilation(string name, string code, params MetadataReference[] extra) =>
        CSharpCompilation.Create(
            name,
            new[] { CSharpSyntaxTree.ParseText(code) },
            Framework.Append(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location)).Concat(extra),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    // A library built from code, referenced from its image like a package's assembly.
    internal static MetadataReference Library(string name, string code, bool usesNetWasmUI = true)
    {
        var library = usesNetWasmUI
            ? Compilation(name, code)
            : CSharpCompilation.Create(
                name,
                new[] { CSharpSyntaxTree.ParseText(code) },
                Framework,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = library.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static GeneratorDriver Driver(string template) =>
        CSharpGeneratorDriver.Create(
            new[] { GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) },
            new AdditionalText[] { new Text("C:\\p\\Host.nwui", template) },
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    private static string Generated(GeneratorDriver driver) =>
        Assert.Single(driver.GetRunResult().Results.Single().GeneratedSources, s => s.HintName == "Host.nwui.g.cs").SourceText.ToString();

    [Fact]
    public void Without_a_component_named_Lazy_the_tag_is_the_built_in_lazy_view()
    {
        var driver = Driver(Template).RunGenerators(Compilation("App", "class C { }"));

        Assert.Contains("global::NetWasm.UI.Html.Lazy(\"help\"", Generated(driver));
    }

    [Fact]
    public void A_csharp_component_named_Lazy_keeps_its_tag_without_bind()
    {
        var driver = Driver(Template).RunGenerators(Compilation("App", LazyComponent));

        var source = Generated(driver);
        Assert.DoesNotContain("Html.Lazy(", source);
        Assert.Contains("new Lazy", source);
    }

    [Fact]
    public void A_library_component_named_Lazy_keeps_its_tag_without_bind()
    {
        var driver = Driver(Template).RunGenerators(Compilation("App", "class C { }", Library("Kit", LazyComponent)));

        var source = Generated(driver);
        Assert.DoesNotContain("Html.Lazy(", source);
        Assert.Contains("new Lazy", source);
    }

    [Fact]
    public void A_library_component_named_Lazy_keeps_its_tag_with_bind_too()
    {
        // With @bind- the libraries' properties were already read; the Lazy entries come from both steps, once.
        // One root element: the Card goes inside the div, beside the Lazy tag.
        var template = Template.Replace("</div>", "<Card @bind-title=\"T\" /></div>") + "\n@code { public string T { get; set; } = \"\"; }";
        const string card = "public sealed class Card : NetWasm.UI.Component { public string Title { get; set; } = \"\"; protected override NetWasm.UI.Node Build() => null!; }";
        var driver = Driver(template).RunGenerators(Compilation("App", card, Library("Kit", LazyComponent)));

        var source = Generated(driver);
        Assert.DoesNotContain("Html.Lazy(", source);
        Assert.Contains("new Lazy", source);
    }
}
