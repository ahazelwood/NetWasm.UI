using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>[MirrorsProperties]</c>: with model binding on, <c>@bind</c> binds a property another generator adds, for a class
/// carrying an attribute whose class is marked. A small generator of the test's own (<see cref="SnapshotGenerator"/>)
/// plays the other generator, so the extension point is tested as any package would use it.
/// </summary>
public class MirroredBindTests
{
    private const string Types = """
        namespace Shop
        {
            [NetWasm.UI.MirrorsProperties]
            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class SnapshotAttribute : System.Attribute { public SnapshotAttribute(System.Type source) { } }

            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class UnmarkedAttribute : System.Attribute { public UnmarkedAttribute(System.Type source) { } }

            [NetWasm.UI.MirrorsProperties]
            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class NamedAttribute : System.Attribute { public NamedAttribute(string name) { } }

            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class TagAttribute : System.Attribute { }

            public class EntityDto { public int Id { get; set; } }

            public sealed class OrderDto : EntityDto
            {
                public string Status { get; set; } = "";
                public CustomerDto Customer { get; set; } = new();
                public System.Collections.Generic.List<CustomerDto> Others { get; set; } = new();
                internal string Secret { get; set; } = "";
                public static string Shared { get; set; } = "";
            }

            public sealed class CustomerDto { public decimal Discount { get; set; } }

            [Tag, Snapshot(typeof(OrderDto))] public partial class OrderSnap { public string Note { get; set; } = ""; }
            [Snapshot(typeof(CustomerDto))] public partial class CustomerSnap;
            [Unmarked(typeof(OrderDto))] public partial class PlainSnap { public string Status { get => ""; set { } } public string Other => ""; }
            [Named("x")] public partial class NamedSnap { public string Status { get; set; } = ""; }
        }
        """;

    private const string Code = """

        @code {
            public Shop.OrderSnap Edit { get; } = new();
            public Shop.PlainSnap Plain { get; } = new();
            public Shop.NamedSnap Named { get; } = new();
        }
        """;

    [Fact]
    public void A_mirrored_value_is_assigned_through_a_model_and_the_app_compiles()
    {
        var r = Compile("<div><input @bind=\"Edit.Status\" /><input type=\"number\" @bind=\"Edit.Id\" /><input @bind=\"Edit.Note\" /></div>" + Code);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Assign(()=>Edit.Status,__nwuiValue=>Edit.Status=__nwuiValue)", r.Source);   // generated
        Assert.Contains("Assign(()=>Edit.Id,__nwuiValue=>Edit.Id=__nwuiValue)", r.Source);           // from the source's base type
        Assert.Contains("Assign(()=>Edit.Note,__nwuiValue=>Edit.Note=__nwuiValue)", r.Source);       // declared by hand, typed as before
    }

    [Fact]
    public void A_chain_follows_the_source_types_through_a_nested_mirror()
    {
        var r = Compile("<div><input type=\"number\" @bind=\"Edit.Customer.Discount\" /></div>" + Code);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Assign(()=>Edit.Customer.Discount,__nwuiValue=>Edit.Customer.Discount=__nwuiValue)", r.Source);
    }

    [Fact]
    public void A_chain_with_a_null_forgiving_operator_is_followed_too()
    {
        var r = Compile("<div><input type=\"number\" @bind=\"Edit.Customer!.Discount\" /></div>" + Code);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Assign(()=>Edit.Customer!.Discount,__nwuiValue=>Edit.Customer!.Discount=__nwuiValue)", r.Source);
    }

    [Fact]
    public void A_generated_member_the_source_does_not_have_is_passed_as_it_is()
    {
        var r = Compile("<div><input @bind=\"Edit.StatusSignal\" /></div>" + Code);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("TemplateRuntime.Bind(Edit.StatusSignal)", r.Source);
    }

    [Theory]
    // The attribute's class isn't marked.
    [InlineData("Plain.Missing")]
    // Marked, but its first argument isn't a type.
    [InlineData("Named.Missing")]
    // Not a property the source shows: internal, static, or a name it doesn't have.
    [InlineData("Edit.Secret")]
    [InlineData("Edit.Shared")]
    [InlineData("Edit.Nothing")]
    [InlineData("Edit.Customer.Nothing")]
    // Not a plain member chain: an element access, or a chain that starts at nothing known.
    [InlineData("Edit.Others[0].Discount")]
    [InlineData("Missing.Status")]
    // A method group: no type at all, and no property of that name on the source.
    [InlineData("Edit.ToString")]
    public void Anything_else_of_unknown_type_is_passed_as_it_is(string bound)
    {
        var r = Compile("<div><input @bind=\"" + bound + "\" /></div>" + Code);

        Assert.Empty(r.Template);
        Assert.Contains("TemplateRuntime.Bind(" + bound + ")", r.Source);
        Assert.DoesNotContain("Assign(", r.Source);
    }

    private sealed record Result(string Source, IReadOnlyList<Diagnostic> Template, IReadOnlyList<Diagnostic> CSharp);

    private static Result Compile(string template)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(Types, path: "C:\\p\\Types.cs") },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var options = new Dictionary<string, string>
        {
            ["build_property.RootNamespace"] = "App",
            ["build_property.ProjectDir"] = "C:\\p\\",
            ["build_property.NetWasmUIModelBinding"] = "true",
        };
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator(), new SnapshotGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Host.nwui", template) },
            optionsProvider: new Options(options));

        var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);
        var host = run.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString();

        // Without #line directives and white space, as TypedBindTemplateTests compares generated code.
        var source = string.Concat(host.Split('\n')
            .Where(line => !line.TrimStart().StartsWith("#line", StringComparison.Ordinal))
            .SelectMany(line => line.Where(c => !char.IsWhiteSpace(c))));
        return new Result(source, genDiagnostics, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList());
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

    /// <summary>
    /// The other generator: <c>[Snapshot(typeof(T))] partial class X</c> gets a signal-backed property for each public
    /// property of <c>T</c> it doesn't declare itself, a <c>NameSignal</c> for each, and the snapshot class of a
    /// property's type where there is one.
    /// </summary>
    private sealed class SnapshotGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var snapshots = context.SyntaxProvider.ForAttributeWithMetadataName(
                "Shop.SnapshotAttribute",
                static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
                static (ctx, _) => ((INamedTypeSymbol)ctx.TargetSymbol, (INamedTypeSymbol)ctx.Attributes[0].ConstructorArguments[0].Value!)).Collect();

            context.RegisterSourceOutput(snapshots, static (spc, all) =>
            {
                var snapshotOf = all.ToDictionary(s => s.Item2.ToDisplayString(), s => s.Item1.ToDisplayString(), StringComparer.Ordinal);
                foreach (var (snapshot, source) in all)
                {
                    var b = new StringBuilder("namespace ").Append(snapshot.ContainingNamespace.ToDisplayString()).Append(" { partial class ").Append(snapshot.Name).Append(" {\n");
                    for (var t = source; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
                    {
                        foreach (var p in t.GetMembers().OfType<IPropertySymbol>())
                        {
                            if (p.IsStatic || p.DeclaredAccessibility != Accessibility.Public || !snapshot.GetMembers(p.Name).IsEmpty)
                            {
                                continue;
                            }

                            var type = p.Type.ToDisplayString();
                            if (snapshotOf.TryGetValue(type, out var nested))
                            {
                                b.Append("public ").Append(nested).Append(' ').Append(p.Name).Append(" { get; set; } = new();\n");
                                continue;
                            }

                            b.Append("private readonly global::NetWasm.UI.Reactive.Signal<").Append(type).Append("> __").Append(p.Name).Append(" = new(default!);\n");
                            b.Append("public ").Append(type).Append(' ').Append(p.Name).Append(" { get => __").Append(p.Name).Append(".Value; set => __").Append(p.Name).Append(".Value = value; }\n");
                            b.Append("public global::NetWasm.UI.Reactive.Signal<").Append(type).Append("> ").Append(p.Name).Append("Signal => __").Append(p.Name).Append(";\n");
                        }
                    }

                    spc.AddSource(snapshot.Name + ".g.cs", b.Append("} }\n").ToString());
                }
            });
        }
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class Options(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values(new());

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Values(new());
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
