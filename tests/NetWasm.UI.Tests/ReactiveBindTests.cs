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

        public partial class Host { [Reactive("")] public partial string Behind { get; set; } public object Obj { get; } = new Signal<string>(""); }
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

    // Both templates need types, so each one's first pass is what the other sees of it.
    [Fact]
    public void Two_templates_that_need_types_see_each_other()
    {
        var r = Compile(
            "<div><Entry @bind-Value=\"Draft\" /><input @bind=\"One.Name\" /></div>" + Code,
            component: "<input @bind=\"Of.Name\" />\n@code { public Signal<string> Value { get; set; } = new(\"\"); public Item Of { get; } = new(); }");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Value=DraftSignal", r.Source);
        Assert.Contains("(One.NameSignal)", r.Source);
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
    [InlineData("@foreach (var @Draft in Names) { <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Obj) { case Signal<string> Draft: <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Obj) { case Signal<string> @Draft: <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Pair) { case { Key: Signal<string> Draft }: <input @bind=\"Draft\" /> }")]
    // The body is compiled with the value and the 'when' condition in scope too.
    [InlineData("@switch (Obj) { case object o when o is Signal<string> Draft: <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Make(out var Draft)) { case { } made: <input @bind=\"Draft\" /> }")]
    public void A_variable_of_the_template_hides_the_property_of_its_name(string markup)
    {
        var r = Compile("<div>" + markup + "<input @bind=\"Draft\" /></div>"
            + Code.Replace("public Item One", "public SignalList<Signal<string>> Names { get; } = new(); public KeyValuePair<object, int> Pair { get; } = new(new Signal<string>(\"\"), 0); private static object Make(out Signal<string> s) => s = new(\"\"); public Item One"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("(Draft)", r.Source);
        Assert.Contains("(DraftSignal)", r.Source);   // outside: the property's
    }

    [Theory]
    [InlineData("@using SS = NetWasm.UI.Reactive.Signal<string>\n", "")]                 // in the template
    [InlineData("", "global using SS = NetWasm.UI.Reactive.Signal<string>;\n")]          // for the project
    public void A_property_whose_type_is_an_alias_of_a_signal_is_bound_as_it_is(string templateUsing, string globalUsing)
    {
        var r = Compile(
            templateUsing + "<div><input @bind=\"Al\" /></div>\n@code { [Reactive] public partial SS Al { get; set; } }",
            globalUsing: globalUsing);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("(Al)", r.Source);
    }

    // "Kind" has a type that only another generator declares. The types are read for One.Name, and must not lose it.
    [Fact]
    public void A_property_of_a_type_not_known_yet_still_binds_its_signal()
    {
        var r = Compile("<div><input @bind=\"Kind\" /><input @bind=\"One.Name\" /></div>"
            + Code.Replace("public Item One", "[Reactive] public partial MadeLater Kind { get; set; } public Item One"));

        Assert.Empty(r.Template);
        Assert.Contains("(KindSignal)", r.Source);
        Assert.Contains("(One.NameSignal)", r.Source);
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
    // The names are those of properties in other classes: a member of the template itself is found from its text.
    [InlineData("<input @bind=\"Own\" />", "Own", false)]
    [InlineData("<input @bind=\"this.Own\" />", "Own", false)]
    [InlineData("<Box @bind-Value=\"Own\" />", "Own", false)]
    [InlineData("<input @bind=\"raw\" />", "raw", false)]
    [InlineData("<input @bind=\"Given\" />", "Given", false)]                // @prop
    [InlineData("<input @bind=\"Service\" />", "Service", false)]            // @inject
    [InlineData("<input @bind=\"Behind\" />", "Behind", true)]               // in the component's C# file
    [InlineData("<input @bind=\"Split\" />", "Split", true)]                 // may be marked in the C# file
    [InlineData("@foreach (var Own in Raws) { <input @bind=\"Own\" /> }", "Own", true)]
    [InlineData("@switch (One) { case { } Own: <input @bind=\"Own\" /> }", "Own", true)]
    public void Only_a_template_that_binds_a_reactive_name_needs_types(string markup, string names, bool expected) =>
        Assert.Equal(expected, ReactiveBinds.NeedsTypes(
            "@prop string Given;\n@inject Raw Service\n<div>" + markup + "</div>"
            + Code.Replace("public Item One", "private Signal<string> raw = new(\"\"); public partial string Split { get; set; } public Item One"), null, names));

    // A template that binds its own signal compiles from its text, also while another class has a [Reactive] property of
    // that name. One that needs types has them read on each C# edit, and is emitted again only when they changed.
    [Theory]
    [InlineData("Name")]
    [InlineData("One.Name", IncrementalStepRunReason.Unchanged)]
    public void Editing_other_CSharp_emits_no_template_again(string bound, params IncrementalStepRunReason[] typesRead)
    {
        var (driver, compilation) = Incremental(bound);
        var other = compilation.SyntaxTrees[1];
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText("class Other { int b; }", (CSharpParseOptions)other.Options)));

        var result = driver.GetRunResult().Results[0];
        var read = result.TrackedSteps.TryGetValue(TemplateCompiler.BindTypesStep, out var steps) ? steps.SelectMany(s => s.Outputs).Select(o => o.Reason) : [];
        Assert.Equal(typesRead, read);
    }

    [Fact]
    public void A_property_that_stops_being_reactive_is_bound_as_it_is()
    {
        var (driver, compilation) = Incremental("One.Name");
        Assert.Contains("One.NameSignal", driver.GetRunResult().GeneratedTrees[0].ToString());

        // 'Marked' still has a [Reactive] Name, so the template still needs types: they are what changed.
        var types = compilation.SyntaxTrees[0];
        const string Name = "public partial string Name { get; set; }";
        var at = Types.IndexOf(Name, StringComparison.Ordinal);   // the first one: Item's
        var plain = Types.Remove(at, Name.Length).Insert(at, "public Signal<string> Name { get; } = new(\"\");");
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(types, CSharpSyntaxTree.ParseText(plain, (CSharpParseOptions)types.Options)));

        Assert.DoesNotContain("One.NameSignal", driver.GetRunResult().GeneratedTrees[0].ToString());
    }

    private static (GeneratorDriver Driver, CSharpCompilation Compilation) Incremental(string bound)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(Types, parse), CSharpSyntaxTree.ParseText("class Other { int a; }", parse) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var template = "<div><input @bind=\"" + bound + "\" /></div>\n@code { public Signal<string> Name { get; } = new(\"\"); public Item One { get; } = new(); }";
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { new InMemoryText("C:\\p\\Host.nwui", template) },
            parse,
            new Options(new Dictionary<string, string> { ["build_property.RootNamespace"] = "App", ["build_property.ProjectDir"] = "C:\\p\\" }),
            new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        return (driver.RunGenerators(compilation), compilation);
    }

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

    private static Result Compile(string template, bool modelBinding = false, MetadataReference? library = null, string? component = null, string globalUsing = "")
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(globalUsing + Types, parse, path: "C:\\p\\Types.cs") },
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
