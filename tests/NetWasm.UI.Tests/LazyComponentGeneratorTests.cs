using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>&lt;Lazy piece="…"&gt;</c> makes a component named <c>Lazy</c> only where the generated <c>new Lazy</c> means it: in
/// the component's namespace or one inside it, or through an alias. Anywhere else it is the built-in lazy view, whatever
/// the project and its libraries declare. Every case compiles the generated code, since the wrong choice only shows there.
/// </summary>
public class LazyComponentGeneratorTests
{
    private const string Tag = "<div><Lazy piece=\"help\"><p></p></Lazy></div>";

    private const string Members = "public string piece { get; set; } = \"\"; public NetWasm.UI.Slot? ChildContent { get; set; } protected override NetWasm.UI.Node Build() => null!;";

    private const string KitLazy = "namespace Kit { public sealed class Lazy : NetWasm.UI.Component { " + Members + " } }";

    private const string Card = "public sealed class Card : NetWasm.UI.Component { public string Title { get; set; } = \"\"; protected override NetWasm.UI.Node Build() => null!; }";

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private sealed class Options(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
        }

        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    internal static readonly AnalyzerConfigOptionsProvider ModelBindingOptions =
        new Options(new() { ["build_property.NetWasmUIModelBinding"] = "true" });

    // The runtime's own assemblies only: NetWasm.UI.dll refers to System.Runtime, so CoreLib alone can't compile a
    // class deriving from Component. The test project's other assemblies are left out, so that none of them can add a
    // type named Lazy to a case that expects to find none. Built once, as there are a couple of hundred.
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
    internal static MetadataReference Library(string name, string code)
    {
        using var image = new MemoryStream();
        var emitted = Compilation(name, code).Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    /// <summary>
    /// Runs the generator over Host.nwui (and <paramref name="lazy"/> as Lazy.nwui), requires the result to compile, and
    /// checks what the tag became. Each case also runs beside a template with <c>@bind-</c>, which makes the generator
    /// read every component's properties, and with model binding, where a template is compiled in two passes.
    /// </summary>
    private static void Check(bool component, string host, string code = "", string? library = KitLazy, string? lazy = null, string path = "Host.nwui")
    {
        var references = library is null ? Array.Empty<MetadataReference>() : new[] { Library("Kit", library) };
        foreach (var mode in new[] { "plain", "bind", "model" })
        {
            var texts = new List<AdditionalText> { new Text("C:\\p\\" + path, mode == "model" ? host.Replace("</div>", "<input @bind=\"Name\"></div>") + "\n@code { public string Name = \"\"; }" : host) };
            if (lazy is not null)
            {
                texts.Add(new Text("C:\\p\\Lazy.nwui", lazy));
            }

            if (mode == "bind")
            {
                texts.Add(new Text("C:\\p\\Binder.nwui", "<div><Card @bind-title=\"T\" /></div>\n@code { public string T { get; set; } = \"\"; }"));
            }

            var options = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App", ["build_property.ProjectDir"] = "C:\\p\\" };
            if (mode == "model")
            {
                options["build_property.NetWasmUIModelBinding"] = "true";
            }

            var run = CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, texts, optionsProvider: new Options(options))
                .RunGeneratorsAndUpdateCompilation(Compilation("App", code + "\n" + Card, references), out var output, out var generator);

            Assert.Empty(generator);
            var source = Assert.Single(run.GetRunResult().Results.Single().GeneratedSources, s => s.HintName.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).SourceText.ToString();
            var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
            Assert.True(!errors.Any(), mode + ": " + string.Join("\n", errors));
            Assert.Equal((mode, component), (mode, source.Contains("new Lazy", StringComparison.Ordinal)));
            Assert.Equal((mode, !component), (mode, source.Contains("global::NetWasm.UI.Html.Lazy(\"help\"", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void Without_a_component_named_Lazy_the_tag_is_the_built_in_lazy_view() => Check(component: false, Tag, library: null);

    [Theory]
    [InlineData("")]
    [InlineData("@using Kit\n")]
    [InlineData("@namespace Kitchen\n")]                      // starts with "Kit", but isn't in it
    [InlineData("@namespace App.Kit\n")]
    [InlineData("@namespace NetWasm.UI.Pages\n")]             // the built-in view's own namespace is around it
    [InlineData("@using Other = Kit.Lazy\n")]
    [InlineData("@using Lazy = NetWasm.UI.Lazy\n")]
    [InlineData("@using Lazy = System.String\n")]
    [InlineData("@using Lazy = (int A, int B)\n")]
    public void A_library_component_named_Lazy_leaves_the_built_in_tag_elsewhere(string header) => Check(component: false, header + Tag);

    [Theory]
    [InlineData("@using Lazy = Kit.Lazy\n")]
    [InlineData("@using Lazy = global::Kit.Lazy\n")]
    [InlineData("@using Kit\n@using Lazy = Kit.Lazy\n")]
    [InlineData("@namespace Other\n@using Lazy=Kit.Lazy\n")]
    [InlineData("@namespace Kit\n")]
    [InlineData("@namespace Kit.App\n")]
    [InlineData("@namespace Kit.App.Pages\n")]
    public void A_library_component_named_Lazy_wins_where_the_name_means_it(string header) => Check(component: true, header + Tag);

    [Theory]
    [InlineData("", true)]                                    // the root namespace, App
    [InlineData("@namespace App.Pages\n", true)]
    [InlineData("@namespace Other\n", false)]
    [InlineData("@namespace Other\n@using App\n", false)]
    [InlineData("@namespace Other\n@using Lazy = App.Lazy\n", true)]
    public void The_projects_own_component_follows_the_same_rule(string header, bool component)
    {
        const string code = "namespace App { public sealed class Lazy : NetWasm.UI.Component { " + Members + " } }";
        const string template = "<b>lazy</b>\n@code { public string piece { get; set; } = \"\"; public Slot? ChildContent { get; set; } }";

        Check(component, header + Tag, code);
        Check(component, header + Tag, lazy: template);

        // With a code-behind, whose base class the generator can't see: the template says that it is a component.
        Check(component, header + Tag, "namespace App { public partial class Lazy { public int Extra; } }", lazy: template);
        Check(component, header + Tag, lazy: "@namespace App\n" + template);
    }

    [Fact]
    public void The_namespace_a_folder_gives_counts_too()
    {
        const string pages = "namespace App.Pages { public sealed class Lazy : NetWasm.UI.Component { " + Members + " } }";

        Check(component: true, Tag, pages, path: "Pages\\Host.nwui");
        Check(component: true, Tag, pages, path: "Pages\\Admin\\Host.nwui");
        Check(component: false, Tag, pages);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("@namespace Other.Deep\n", true)]
    [InlineData("@namespace NetWasm.UI.Pages\n", false)]      // NetWasm.UI.Lazy is nearer
    public void A_component_in_the_global_namespace_is_found_from_everywhere(string header, bool component) =>
        Check(component, header + Tag, "public sealed class Lazy : NetWasm.UI.Component { " + Members + " }");

    [Theory]
    [InlineData("public sealed class Lazy { }")]
    [InlineData("public struct Lazy { }")]
    [InlineData("public enum Lazy { }")]
    [InlineData("public delegate void Lazy();")]
    [InlineData("public abstract class Lazy : NetWasm.UI.Component { }")]
    public void A_nearer_type_that_a_tag_cannot_create_hides_the_component(string type)
    {
        Check(component: false, "@namespace Kit.App\n" + Tag, "namespace Kit.App { " + type + " }");
        Check(component: false, "@namespace Kit.App\n" + Tag, library: KitLazy + " namespace Kit.App { " + type + " }");
    }

    [Theory]
    [InlineData("file sealed class Lazy : NetWasm.UI.Component { " + Members + " }")]
    [InlineData("public class Outer { public sealed class Lazy : NetWasm.UI.Component { " + Members + " } }")]
    [InlineData("public sealed class Lazier : NetWasm.UI.Component { " + Members + " }")]
    public void A_type_the_template_cannot_name_Lazy_changes_nothing(string type)
    {
        Check(component: false, Tag, "namespace App { " + type + " }", library: null);
        Check(component: true, "@namespace Kit.App\n" + Tag, "namespace Kit.App { " + type + " }");
    }

    [Fact]
    public void An_internal_library_component_counts_only_for_a_friend_project()
    {
        const string code = "namespace Kit { internal sealed class Lazy : NetWasm.UI.Component { " + Members + " } }";

        Check(component: false, "@namespace Kit\n" + Tag, library: code);
        Check(component: true, "@namespace Kit\n" + Tag, library: "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App\")]\n" + code);
    }

    [Fact]
    public void A_global_alias_in_the_projects_code_counts_and_a_files_own_does_not()
    {
        Check(component: true, Tag, "global using Lazy = Kit.Lazy;");
        Check(component: false, Tag, "global using Kit;");
        Check(component: false, Tag, "using Lazy = Kit.Lazy;");
        Check(component: true, "@namespace Kit\n" + Tag, "global using Lazy = System.String;");   // the namespace comes first
    }

    [Fact]
    public void A_generic_component_named_Lazy_follows_the_same_rule()
    {
        const string generic = "namespace App { public sealed class Lazy<T> : NetWasm.UI.Component { " + Members + " } }";

        Check(component: true, Tag.Replace("<Lazy", "<Lazy T=\"int\""), generic, library: null);
        Check(component: false, "@namespace Other\n" + Tag, generic);

        // An alias takes no type arguments, and a tag can't give a library's component any.
        Check(component: false, "@namespace Other\n@using Lazy = Kit.Lazy\n" + Tag, generic);
        Check(component: false, "@namespace Kit\n" + Tag, library: generic.Replace("namespace App", "namespace Kit"));
        Check(component: true, "@using Lazy = Kit.Lazy<int>\n" + Tag, library: generic.Replace("namespace App", "namespace Kit"));
    }
}
