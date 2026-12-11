using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// A literal value on a component property takes the property's type (<c>Count="2"</c>, <c>Shade="Green"</c>) with
/// <c>NetWasmUIModelBinding</c> on, for components written in C# and as <c>.nwui</c> templates. Without the property, a
/// literal is a string, as before.
/// </summary>
public class TemplateLiteralTests
{
    private const string LiteralComponent = """
        namespace Lib
        {
            public enum Shade { Red, Green }
            [System.Flags] public enum Style { None = 0, Bold = 1, Italic = 2 }
        }

        public sealed class Rows<TItem> : NetWasm.UI.Component
        {
            public System.Collections.Generic.IReadOnlyList<TItem> Items { get; set; } = System.Array.Empty<TItem>();
            public int Count { get; set; }
            public Lib.Shade Shade { get; set; }
            protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("r");
        }

        public sealed class Editor<TValue> : NetWasm.UI.Component
        {
            public NetWasm.UI.Model<TValue> Value { get; set; }
            public int Count { get; set; }
            public Lib.Shade Shade { get; set; }
            protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("e");
        }

        public sealed class Knobs : NetWasm.UI.Component
        {
            public int Count { get; set; }
            public long Big { get; set; }
            public byte Small { get; set; }
            public short Tiny { get; set; }
            public double Ratio { get; set; }
            public float Half { get; set; }
            public decimal Price { get; set; }
            public bool? Flag { get; set; }
            public int? Maybe { get; set; }
            public char Letter { get; set; }
            public Lib.Shade Shade { get; set; }
            public Lib.Shade? MaybeShade { get; set; }
            public Lib.Style Style { get; set; }
            public NetWasm.UI.Prop<int> Level { get; set; }
            public string Title { get; set; } = "";
            protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("k");
        }
        """;

    private sealed record Result(string Source, IReadOnlyList<Diagnostic> Template, IReadOnlyList<Diagnostic> CSharp);

    private static Result Compile(string host, bool modelBinding = true, params (string Path, string Text)[] templates)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(LiteralComponent) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var texts = new List<AdditionalText> { new InMemoryText("C:\\p\\Host.nwui", host) };
        texts.AddRange(templates.Select(t => (AdditionalText)new InMemoryText(t.Path, t.Text)));
        var options = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App", ["build_property.ProjectDir"] = "C:\\p\\" };
        if (modelBinding)
        {
            options["build_property.NetWasmUIModelBinding"] = "true";
        }

        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            texts,
            optionsProvider: new Options(options));

        var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);
        var hostTree = run.GetRunResult().GeneratedTrees.FirstOrDefault(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal));

        // The #line lines that map each property name back to the template are dropped, so "Count = 2" reads as one.
        var source = System.Text.RegularExpressions.Regex.Replace(hostTree?.ToString() ?? string.Empty, @"\s*#line[^\n]*\n\s*", " ");
        return new Result(source, genDiagnostics, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList());
    }

    [Fact]
    public void A_false_literal_is_false()
    {
        var r = Compile("<div><Knobs Flag=\"false\" /></div>");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Flag = false", r.Source);
    }

    [Fact]
    public void A_short_literal_is_cast_and_a_negative_one_parenthesized()
    {
        var r = Compile("<div><Knobs Tiny=\"-2\" /></div>");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Tiny = (short)(-2)", r.Source);
    }

    [Fact]
    public void A_literal_inside_a_foreach_takes_the_property_type()
    {
        var r = Compile("<ul>@foreach (var i in new[] { 1, 2 }) {<li @key=\"i\"><Knobs Count=\"2\" /></li>}</ul>");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Count = 2", r.Source);
    }

    [Fact]
    public void A_literal_on_a_generic_tag_with_inferred_type_arguments_takes_the_property_type()
    {
        // Items infers TItem; Count and Shade are passed to the generated inference method as parameters of their type.
        var r = Compile("<div><Rows Items=\"@(new[] { 1, 2 })\" Count=\"2\" Shade=\"Green\" /></div>");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("2, global::Lib.Shade.Green)", r.Source);
    }

    [Fact]
    public void A_literal_next_to_a_bind_on_a_generic_tag_with_inferred_type_arguments_takes_the_property_type()
    {
        // #158 passes the bound value to the inference method as a Model<T>; the literals beside it keep their types.
        var r = Compile(
            "<div><Editor @bind-Value=\"Person.Name\" Count=\"2\" Shade=\"Green\" /><Editor @bind-Value=\"Nick\" Count=\"3\" /></div>\n"
            + "@code {\n"
            + "    public sealed class Person_ { public string Name { get; set; } = \"Ada\"; }\n"
            + "    public Person_ Person { get; } = new();\n"
            + "    public NetWasm.UI.Reactive.Signal<string> Nick { get; } = new(\"ace\");\n"
            + "}");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        var code = System.Text.RegularExpressions.Regex.Replace(r.Source, @"\s+", "");
        Assert.Contains("__nwInfer0(global::NetWasm.UI.TemplateRuntime.Assign(()=>Person.Name,__nwuiValue=>Person.Name=__nwuiValue),2,global::Lib.Shade.Green)", code);
        Assert.Contains("__nwInfer1(global::NetWasm.UI.TemplateRuntime.ModelOf(Nick),3)", code);
        Assert.Contains("__nwInfer0<__nwTValue>(global::NetWasm.UI.Model<__nwTValue>__nwA0,int__nwR0,global::Lib.Shade__nwR1)", code);
    }

    [Fact]
    public void A_literal_on_a_generic_tag_with_inferred_type_arguments_that_does_not_convert_is_an_error()
    {
        var r = Compile("<div><Rows Items=\"@(new[] { 1, 2 })\" Count=\"two\" /></div>");

        var error = Assert.Single(r.Template);
        Assert.Equal("NWUI001", error.Id);
        Assert.Contains("'Count' is an int: \"two\" isn't one.", error.GetMessage());
    }

    [Fact]
    public void A_literal_in_a_switch_case_takes_the_property_type()
    {
        // The only literal is in the second case, so this also checks the template is compiled with the types for it.
        const string Host = "<div>@switch (System.DateTime.Now.Second % 2) {\ncase 0: <p>even</p>\ncase 1: <Knobs Count=\"2\" />\n}</div>";

        var r = Compile(Host);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Count = 2", r.Source);
        Assert.True(TemplateCompiler.HasTypedLiterals(Host));
    }

    [Fact]
    public void A_literal_in_a_slots_fallback_content_takes_the_property_type()
    {
        // The only literal is in the fallback, so this also checks the template is compiled with the types for it.
        var r = Compile("<div>@render(Header) {<Knobs Count=\"2\" />}</div>");

        Assert.Empty(r.Template);
        Assert.Contains("Count = 2", r.Source);
        Assert.True(TemplateCompiler.HasTypedLiterals("<div>@render(Header) {<Knobs Count=\"2\" />}</div>"));
    }

    [Fact]
    public void A_property_of_no_type_has_no_literal_form() => Assert.Null(LiteralType.Of(null));

    [Fact]
    public void Template_components_are_compared_by_their_declarations()
    {
        TemplateComponents Of(params (string Path, string? Stub)[] stubs) => new(System.Collections.Immutable.ImmutableArray.Create(stubs));

        var a = Of(("A.nwui", "class A {}"), ("B.nwui", null));
        Assert.Equal(a, Of(("B.nwui", null), ("A.nwui", "class A {}")));
        Assert.Equal(a.GetHashCode(), Of(("B.nwui", null), ("A.nwui", "class A {}")).GetHashCode());
        Assert.True(a.Equals((object)Of(("A.nwui", "class A {}"), ("B.nwui", null))));
        Assert.NotEqual(a, Of(("A.nwui", "class A {}")));
        Assert.NotEqual(a, Of(("A.nwui", "class A { int x; }"), ("B.nwui", null)));
        Assert.NotEqual(a, Of(("A.nwui", "class A {}"), ("C.nwui", null)));
        Assert.False(a.Equals(null));
        Assert.False(a.Equals("A"));
    }

    [Fact]
    public void Literal_values_take_the_property_type_with_model_binding_on()
    {
        var r = Compile(
            "<div><Knobs Count=\"2\" Big=\"-3\" Small=\"255\" Ratio=\"0.5\" Half=\"1e3\" Price=\"1.25\" Flag=\"true\" Maybe=\"7\" "
            + "Shade=\"Green\" MaybeShade=\"Red\" Style=\"Bold, Italic\" Level=\"4\" Title=\"Hello\" /></div>");

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Count = 2", r.Source);
        Assert.Contains("Big = (-3L)", r.Source);
        Assert.Contains("Small = (byte)255", r.Source);
        Assert.Contains("Ratio = 0.5d", r.Source);
        Assert.Contains("Half = 1000f", r.Source);
        Assert.Contains("Price = 1.25m", r.Source);
        Assert.Contains("Flag = true", r.Source);
        Assert.Contains("Maybe = 7", r.Source);
        Assert.Contains("Shade = global::Lib.Shade.Green", r.Source);
        Assert.Contains("MaybeShade = global::Lib.Shade.Red", r.Source);
        Assert.Contains("Style = (global::Lib.Style.Bold | global::Lib.Style.Italic)", r.Source);
        Assert.Contains("Level = 4", r.Source);
        Assert.Contains("Title = \"Hello\"", r.Source);
        Assert.DoesNotContain(TemplateEmitter.LiteralProbeMethod, r.Source);
    }

    [Fact]
    public void Without_model_binding_a_literal_stays_a_string_as_before()
    {
        var off = Compile("<div><Knobs Count=\"2\" Title=\"Hello\" /></div>", modelBinding: false);

        Assert.Empty(off.Template);
        Assert.Contains("Count = \"2\"", off.Source);
        Assert.Contains("Title = \"Hello\"", off.Source);
        Assert.Equal("CS0029", Assert.Single(off.CSharp).Id);
    }

    [Fact]
    public void Without_model_binding_a_template_is_compiled_without_the_compilation()
    {
        var input = new TemplateInput("C:\\p\\Host.nwui", "<div><Knobs Count=\"2\" /></div>", "App", "C:\\p\\", modelBinding: false, "", "", "", "", "");
        var on = new TemplateInput("C:\\p\\Host.nwui", "<div><Knobs Count=\"2\" /></div>", "App", "C:\\p\\", modelBinding: true, "", "", "", "", "");
        var plain = new TemplateInput("C:\\p\\Host.nwui", "<div><Knobs class=\"k\" Count=\"@(2)\" /></div>", "App", "C:\\p\\", modelBinding: true, "", "", "", "", "");

        Assert.False(input.NeedsTypes);
        Assert.True(on.NeedsTypes);
        Assert.False(plain.NeedsTypes);
    }

    [Theory]
    [InlineData("Count=\"two\"", "'Count' is an int: \"two\" isn't one.")]
    [InlineData("Count=\"2147483648\"", "'Count' is an int: \"2147483648\" isn't one.")]
    [InlineData("Small=\"256\"", "'Small' is a byte: \"256\" isn't one.")]
    [InlineData("Small=\"-1\"", "'Small' is a byte: \"-1\" isn't one.")]
    [InlineData("Ratio=\"1e400\"", "'Ratio' is a double: \"1e400\" isn't one.")]
    [InlineData("Tiny=\"40000\"", "'Tiny' is a short: \"40000\" isn't one.")]
    [InlineData("Big=\"9223372036854775808\"", "'Big' is a long: \"9223372036854775808\" isn't one.")]
    [InlineData("Half=\"1e40\"", "'Half' is a float: \"1e40\" isn't one.")] // infinite as a float
    [InlineData("Half=\"NaN\"", "'Half' is a float: \"NaN\" isn't one.")]
    [InlineData("Ratio=\"NaN\"", "'Ratio' is a double: \"NaN\" isn't one.")]
    [InlineData("Price=\"1,5\"", "'Price' is a decimal: \"1,5\" isn't one. Numbers are written as in C#, with a '.' for decimals.")]
    [InlineData("Flag=\"yes\"", "'Flag' is a bool: \"yes\" isn't one. Use true or false.")]
    [InlineData("Shade=\"Blue\"", "'Shade' is a Shade: \"Blue\" isn't one. Use one of: Red, Green.")]
    [InlineData("Shade=\"green\"", "'Shade' is a Shade: \"green\" isn't one. Use one of: Red, Green.")]
    public void A_literal_that_does_not_convert_is_a_template_error(string attribute, string message)
    {
        var r = Compile("<div>\n  <Knobs " + attribute + " />\n</div>");

        var d = Assert.Single(r.Template);
        Assert.Equal("NWUI001", d.Id);
        Assert.StartsWith(message, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1, d.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal(9, d.Location.GetLineSpan().StartLinePosition.Character);
    }

    [Theory]
    [InlineData("Count=\"２\"")] // a full-width digit: not a C# number, so it stays text
    [InlineData("Letter=\"x\"")] // char has no literal form here
    [InlineData("Count=\"\"")]
    [InlineData("Style=\"Bold,,Italic\"")] // not a list of names, so not taken for one
    public void A_literal_with_no_literal_form_stays_text_for_the_compiler_to_report(string attribute)
    {
        var r = Compile("<div><Knobs " + attribute + " /></div>");

        Assert.Empty(r.Template);
        Assert.Equal("CS0029", Assert.Single(r.CSharp).Id);
    }

    [Fact]
    public void A_literal_for_an_unknown_property_stays_text_for_the_compiler_to_report()
    {
        var r = Compile("<div><Knobs Missing=\"2\" /></div>");

        Assert.Empty(r.Template);
        Assert.Equal("CS0117", Assert.Single(r.CSharp).Id);
    }

    [Fact]
    public void Props_of_a_template_component_take_their_type()
    {
        var r = Compile(
            "<div><Stepper Step=\"2\" Tone=\"Green\" Wide=\"true\" Size=\"M\" Label=\"Guests\" /></div>",
            modelBinding: true,
            ("C:\\p\\Stepper.nwui", """
                @using Lib
                @prop int Step = 1;
                @prop Shade Tone = Shade.Red;
                @prop string Label = "";
                <span>@Label @Step</span>
                @code {
                    public enum Sizes { S, M }
                    public bool Wide { get; set; }
                    public Sizes Size { get; set; }
                }
                """));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Step = 2", r.Source);
        Assert.Contains("Tone = global::Lib.Shade.Green", r.Source);
        Assert.Contains("Wide = true", r.Source);
        Assert.Contains("Size = global::App.Stepper.Sizes.M", r.Source);
        Assert.Contains("Label = \"Guests\"", r.Source);
    }

    [Fact]
    public void Props_of_a_template_component_in_another_namespace_or_folder_take_their_type()
    {
        var r = Compile(
            "@using App.Parts\n@using Other\n<div><Counter Start=\"3\" /><Gauge Max=\"9.5\" /></div>",
            modelBinding: true,
            ("C:\\p\\Parts\\Counter.nwui", "@prop int Start = 0;\n<b>@Start</b>"),
            ("C:\\p\\Gauge.nwui", "@namespace Other\n@prop double Max = 1;\n<i>@Max</i>"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Start = 3", r.Source);
        Assert.Contains("Max = 9.5d", r.Source);
    }

    [Fact]
    public void Without_a_root_namespace_a_template_components_declaration_takes_its_folders_namespace()
    {
        const string Dial = "@prop int Step = 0;\n<p>@Step</p>";

        Assert.Contains("namespace Parts.Knobs;", TemplateCompiler.ComponentStubOf("C:\\p\\Parts\\Knobs\\Dial.nwui", Dial, null, "C:\\p\\"));
        Assert.DoesNotContain("namespace", TemplateCompiler.ComponentStubOf("C:\\p\\Dial.nwui", Dial, null, "C:\\p\\"));
    }

    [Fact]
    public void A_generic_template_component_and_one_that_renders_itself_take_their_type()
    {
        var r = Compile(
            "<div><Tree Depth=\"2\" /><Pick TItem=\"string\" Max=\"3\" /></div>",
            modelBinding: true,
            ("C:\\p\\Tree.nwui", "@prop int Depth = 0;\n<ul>@if (Depth > 0) {<li><Tree Depth=\"0\" /></li>}</ul>"),
            ("C:\\p\\Pick.nwui", "@typeparam TItem\n@prop int Max = 0;\n<p>@Max</p>"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("Depth = 2", r.Source);
        Assert.Contains("Max = 3", r.Source);
    }

    [Fact]
    public void A_template_component_that_does_not_parse_leaves_its_literals_as_text()
    {
        var r = Compile(
            "<div><Broken Step=\"2\" /></div>",
            modelBinding: true,
            ("C:\\p\\Broken.nwui", "@prop int Step = 0;\n<div><p></div>"));

        Assert.Contains("Step = \"2\"", r.Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_template_too_deep_for_the_build_hosts_stack_is_its_own_error_not_the_generators(bool modelBinding)
    {
        // At the nesting limit, on a small stack the parser's stack check trips. Every step that parses the template must
        // leave that to the compile's NWUI002, or the generator fails with CS8785 and no template is generated. The
        // TemplateCompiler tests show that a shallow template works on this budget; through a whole generator run the
        // driver's own frames come out of it too, and those depend on what the JIT has optimized by then, so here a
        // shallow template may run out as well. It must then be its own NWUI002, like the deep one.
        var deep = TemplateNestingTests.Nested("div", TemplateParser.MaxDepth, code: false).Replace("<b>x</b>", "<Knobs Count=\"2\" />");
        var driver = Driver(modelBinding, track: false, ("C:\\p\\Deep.nwui", deep), ("C:\\p\\Other.nwui", "<p>hi</p>"));
        var compilation = Compilation();

        var result = TemplateNestingTests.OnSmallStack(() => driver.RunGenerators(compilation).GetRunResult().Results[0]);

        Assert.Null(result.Exception);
        Assert.All(result.Diagnostics, d => Assert.Equal("NWUI002", d.Id));
        var error = Assert.Single(result.Diagnostics, d => d.Location.GetLineSpan().Path.EndsWith("Deep.nwui", StringComparison.Ordinal));
        Assert.Contains("too deeply to compile on this build host", error.GetMessage());
        Assert.DoesNotContain(result.GeneratedSources, s => s.HintName.EndsWith("Deep.nwui.g.cs", StringComparison.Ordinal));
        Assert.True(
            result.GeneratedSources.Any(s => s.HintName.EndsWith("Other.nwui.g.cs", StringComparison.Ordinal))
                ^ result.Diagnostics.Any(d => d.Location.GetLineSpan().Path.EndsWith("Other.nwui", StringComparison.Ordinal)),
            "Other.nwui is either generated or has its own error.");
    }

    [Fact]
    public void With_model_binding_each_template_is_declared_once_for_the_typing_pass()
    {
        // Without model binding no template needs types, so the step is filtered out before it parses anything. Roslyn's
        // step tracking can't show that: it leaves out steps feeding a Combine whose other side is empty, run or not.
        var templates = new[] { ("C:\\p\\Host.nwui", "<div><Dial Step=\"2\" /></div>"), ("C:\\p\\Dial.nwui", "@prop int Step = 0;\n<p>@Step</p>") };

        var stubs = StubOutputs(Driver(modelBinding: true, track: true, templates).RunGenerators(Compilation()));

        Assert.Equal(2, stubs.Count);
        Assert.Contains(stubs, s => ((ValueTuple<string, string?>)s.Value).Item2?.Contains("Prop<int> Step") == true);
    }

    [Fact]
    public void Without_model_binding_templates_stay_cached_through_a_csharp_edit()
    {
        var host = new InMemoryText("C:\\p\\Host.nwui", "<div><Knobs Count=\"2\" Title=\"Hello\" /></div>");
        var driver = Driver(modelBinding: false, track: true, ("C:\\p\\Dial.nwui", "@prop int Step = 0;\n<p>@Step</p>"));
        driver = driver.AddAdditionalTexts(System.Collections.Immutable.ImmutableArray.Create<AdditionalText>(host));
        var compilation = Compilation();
        driver = driver.RunGenerators(compilation);

        // A C# edit: every template's output is reused.
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Edited { }")));
        var outputs = driver.GetRunResult().Results[0].TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs).ToList();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, o => Assert.Contains(o.Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged }));

        // A template edit: compiled again, its literal still a string.
        driver = driver.ReplaceAdditionalText(host, new InMemoryText(host.Path, "<div><Knobs Count=\"3\" /></div>")).RunGenerators(compilation);
        Assert.Contains("\"3\"", driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString());
    }

    private static CSharpCompilation Compilation() => CSharpCompilation.Create(
        "T",
        new[] { CSharpSyntaxTree.ParseText(LiteralComponent) },
        References(),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static GeneratorDriver Driver(bool modelBinding, bool track, params (string Path, string Text)[] templates)
    {
        var options = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App", ["build_property.ProjectDir"] = "C:\\p\\" };
        if (modelBinding)
        {
            options["build_property.NetWasmUIModelBinding"] = "true";
        }

        return CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            templates.Select(t => (AdditionalText)new InMemoryText(t.Path, t.Text)),
            optionsProvider: new Options(options),
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: track));
    }

    // What the stub step produced in the last run: a declaration, or null, for each template.
    private static List<(object Value, IncrementalStepRunReason Reason)> StubOutputs(GeneratorDriver driver) =>
        driver.GetRunResult().Results[0].TrackedSteps.TryGetValue(TemplateGenerator.ComponentStubsStep, out var steps)
            ? steps.SelectMany(s => s.Outputs).ToList()
            : new();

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
