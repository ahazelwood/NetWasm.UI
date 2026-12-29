using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@bind="Draft"</c> on a <c>[Reactive]</c> property binds the signal behind it (<see cref="ReactiveBinds"/>). The
/// templates go through the real generators and the result is compiled, so a signal that isn't there is a failure.
/// </summary>
public class ReactiveBindTests
{
    private const string Types = """
        using NetWasm.UI;
        using NetWasm.UI.Reactive;
        namespace App;

        [Reactive]
        public partial class Item
        {
            public partial string Name { get; set; }
            public partial bool Done { get; set; }
            [NotReactive] public partial string Plain { get; set; }
            public partial string Locked { get; private set; }
        }

        public partial class Marked { [Reactive("")] public partial string Name { get; set; } }

        // The same names on a class that isn't reactive: they are signals themselves.
        public class Raw { public Signal<string> Name { get; } = new(""); public Signal<bool> Done { get; } = new(false); }

        public class Box : Component
        {
            public Signal<string> Value { get; set; } = new("");
            public Model<string> Model { get; set; }
            public Model<string>? Optional { get; set; }
            protected override Node Build() => Html.P();
        }

        public partial class Host { [Reactive("")] public partial string Behind { get; set; } }
        """;

    private const string Code = """

        @code {
            [Reactive("")] public partial string Draft { get; set; }
            [Reactive(false)] public partial bool On { get; set; }
            public Signal<string> Own { get; } = new("");
            public Item One { get; } = new();
            public Marked Two { get; } = new();
            public Raw Three { get; } = new();
            public SignalList<Item> Items { get; } = new();
            public SignalList<Raw> Raws { get; } = new();
            [Reactive] public partial SignalList<Card> Cards { get; }

            [Reactive]
            public partial class Card
            {
                public partial string Title { get; set; }
            }
        }
        """;

    [Theory]
    // Declared in @code.
    [InlineData("<input @bind=\"Draft\" />", "(DraftSignal)")]
    [InlineData("<input @bind=\"this.Draft\" />", "(this.DraftSignal)")]
    [InlineData("<input type=\"checkbox\" @bind=\"On\" />", "(OnSignal)")]
    [InlineData("<select @bind=\"Draft\"><option value=\"a\">a</option></select>", "(DraftSignal)")]
    [InlineData("<input type=\"radio\" value=\"a\" @bind=\"Draft\" />", "BindRadio(DraftSignal,")]
    // In a C# file: the component's other part, a [Reactive] class, and a property with its own [Reactive].
    [InlineData("<input @bind=\"Behind\" />", "(BehindSignal)")]
    [InlineData("<input @bind=\"One.Name\" />", "(One.NameSignal)")]
    [InlineData("<input @bind=\"Two.Name\" />", "(Two.NameSignal)")]
    [InlineData("@foreach (var item in Items) { <input type=\"checkbox\" @bind=\"item.Done\" /> }", "(item.DoneSignal)")]
    // A [Reactive] class declared in @code, in a list the template compiler creates.
    [InlineData("@foreach (var card in Cards) { <input @bind=\"card.Title\" /> }", "(card.TitleSignal)")]
    // A component's property that takes a signal or a model.
    [InlineData("<Box @bind-Value=\"Draft\" />", "Value=DraftSignal")]
    [InlineData("<Box @bind-Value=\"One.Name\" />", "Value=One.NameSignal")]
    [InlineData("<Box @bind-Model=\"Draft\" />", "Model=DraftSignal")]
    [InlineData("<Box @bind-Optional=\"Draft\" />", "Optional=DraftSignal")]
    public void A_reactive_property_binds_the_signal_behind_it(string markup, string expected)
    {
        var r = Compile("<div>" + markup + "</div>" + Code);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains(expected, r.Source);
    }

    [Theory]
    [InlineData("", "public Signal<string> Value { get; set; } = new(\"\");")]
    [InlineData("", "public Model<string> Value { get; set; }")]
    [InlineData("", "public Model<string>? Value { get; set; }")]
    [InlineData("@using NetWasm.UI.Reactive\n", "public Signal<string> Value { get; set; } = new(\"\");")]
    public void A_component_written_as_a_template_gets_the_signal(string usings, string property)
    {
        var r = Compile(
            "<div><Entry @bind-Value=\"Draft\" /></div>" + Code,
            component: usings + "<p>x</p>\n@code {\n    " + property + "\n}\n");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Value=DraftSignal", r.Source);
    }

    [Theory]
    [InlineData("<input @bind=\"Own\" />", "(Own)")]
    [InlineData("<input @bind=\"DraftSignal\" />", "(DraftSignal)")]
    [InlineData("<input @bind=\"Three.Name\" />", "(Three.Name)")]
    [InlineData("@foreach (var item in Raws) { <input type=\"checkbox\" @bind=\"item.Done\" /> }", "(item.Done)")]
    [InlineData("<Box @bind-Value=\"Own\" />", "Value=Own")]
    public void A_signal_is_bound_as_it_is(string markup, string expected)
    {
        var r = Compile("<div>" + markup + "</div>" + Code);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains(expected, r.Source);
    }

    [Fact]
    public void A_loop_variable_hides_the_property_of_its_name()
    {
        var r = Compile("<div>@foreach (var Draft in Names) { <input @bind=\"Draft\" /> }<input @bind=\"Draft\" /></div>"
            + Code.Replace("public Item One", "public SignalList<Signal<string>> Names { get; } = new(); public Item One"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("(Draft)", r.Source);         // in the loop: the row's own signal
        Assert.Contains("(DraftSignal)", r.Source);   // after it: the property's
    }

    [Theory]
    [InlineData("One.Plain")]     // [NotReactive]: no signal
    [InlineData("One.Locked")]    // private set: its signal is read-only
    public void A_property_without_a_writable_signal_is_still_an_error(string bound)
    {
        var r = Compile("<div><input @bind=\"" + bound + "\" /></div>" + Code);

        Assert.Contains("(" + bound + ")", r.Source);
        Assert.NotEmpty(r.CSharp);
    }

    [Theory]
    [InlineData(false)]   // the library's dll, as in a build
    [InlineData(true)]    // its source, as in an editor
    public void A_property_of_a_referenced_project_needs_the_name_of_its_signal(bool asSource)
    {
        var library = Library(asSource);
        var code = Code.Replace("public Item One", "public Lib.Remote Far { get; } = new(); public Item One");

        // "Name" is also a reactive property of this project, so the types are read and decide.
        var own = Compile("<div><input @bind=\"Far.Name\" /></div>" + code, library: library);
        Assert.Contains("(Far.Name)", own.Source);
        Assert.NotEmpty(own.CSharp);

        var signal = Compile("<div><input @bind=\"Far.NameSignal\" /></div>" + code, library: library);
        Assert.Empty(signal.Template);
        Assert.Empty(signal.CSharp);
    }

    [Fact]
    public void With_model_binding_an_element_assigns_the_property_and_a_signal_property_gets_the_signal()
    {
        var r = Compile("<div><input @bind=\"Draft\" /><Box @bind-Value=\"Draft\" /><Box @bind-Model=\"Draft\" /></div>" + Code, modelBinding: true);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Bind(global::NetWasm.UI.TemplateRuntime.Assign(()=>Draft,", r.Source);
        Assert.Contains("Value=DraftSignal", r.Source);
        Assert.Contains("Model=global::NetWasm.UI.TemplateRuntime.Assign(()=>Draft,", r.Source);
    }

    [Theory]
    [InlineData("<input @bind=\"Draft\" />", "Name|Draft", false)]            // found from @code alone
    [InlineData("<input @bind=\"One.Name\" />", "Name|Draft", true)]
    [InlineData("<Box @bind-Value=\"Draft\" />", "Name|Draft", true)]        // depends on the type of Value
    [InlineData("<input @bind=\"Own\" />", "Name|Draft", false)]
    [InlineData("<input @bind=\"One.NameSignal\" />", "Name|Draft", false)]
    [InlineData("<input @bind=\"One.Name\" />", "", false)]
    [InlineData("<p>@One.Name</p>", "Name|Draft", false)]
    [InlineData("<input @bind=\"One.Name\" /><p>", "Name|Draft", false)]     // doesn't parse
    public void Only_a_template_that_binds_a_reactive_name_needs_types(string markup, string names, bool expected) =>
        Assert.Equal(expected, ReactiveBinds.NeedsTypes("<div>" + markup + "</div>" + Code, null, names));

    private sealed record Result(string Source, IReadOnlyList<Diagnostic> Template, IReadOnlyList<Diagnostic> CSharp);

    private static MetadataReference Library(bool asSource)
    {
        const string source = """
            using NetWasm.UI.Reactive;
            namespace Lib;

            [Reactive]
            public partial class Remote { public partial string Name { get; set; } }
            """;
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "Lib",
            new[] { CSharpSyntaxTree.ParseText(source, parse) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new[] { new ReactiveClassGenerator().AsSourceGenerator() }, parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        if (asSource)
        {
            return output.ToMetadataReference();
        }

        using var dll = new MemoryStream();
        Assert.Empty(output.Emit(dll).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return MetadataReference.CreateFromImage(dll.ToArray());
    }

    private static Result Compile(string template, bool modelBinding = false, MetadataReference? library = null, string? component = null)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(Types, parse, path: "C:\\p\\Types.cs") },
            library is null ? References() : References().Append(library),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var options = new Dictionary<string, string>
        {
            ["build_property.RootNamespace"] = "App",
            ["build_property.ProjectDir"] = "C:\\p\\",
            ["build_property.NetWasmUIModelBinding"] = modelBinding ? "true" : "false",
        };
        var files = new List<AdditionalText> { new InMemoryText("C:\\p\\Host.nwui", template) };
        if (component is not null)
        {
            files.Add(new InMemoryText("C:\\p\\Entry.nwui", component));
        }

        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator(), new ReactiveGenerator().AsSourceGenerator(), new ReactiveClassGenerator().AsSourceGenerator() },
            files,
            parseOptions: parse,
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
