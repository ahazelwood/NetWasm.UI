using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Generic type inference: a generic component tag that gives no type arguments gets them from its attributes.
/// Rendered through the components generated from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    [Fact]
    public void Generic_tags_infer_their_type_arguments()
    {
        var host = new InferHost();
        App.Mount(host, "#app");

        Assert.Equal(new[] { "Ada", "Bo" }, Dom.QueryAll("b").Select(b => b.Children[0].Text));
        var items = Dom.QueryAll("li");
        Assert.Equal("true", items[1].Attributes["aria-selected"]);
        Fire(items[0], "click");
        Assert.Equal("Ada", host.Picked.Value);   // @bind-Selected is the host's signal

        var pills = Dom.QueryAll("span", Has("pills"));
        Assert.Equal("1+2", pills[0].Children[0].Text);
        Assert.Equal("1,2", pills[1].Children[0].Text);

        // A Prop<T> given an @expr is passed as a getter, so it still follows the parent's signal.
        host.Numbers.Value = new[] { 3 };
        Assert.Equal("3", pills[0].Children[0].Text);
    }

    [Fact]
    public void A_prop_given_a_signal_infers_the_signals_value_type()
    {
        var host = new InferHost();
        App.Mount(host, "#app");

        // Items="@Numbers" (a Signal<IReadOnlyList<int>>) infers T = int, not Signal<…>, and follows the signal.
        var pills = Dom.QueryAll("span", Has("pills"));
        Assert.Equal("1-2", pills[2].Children[0].Text);

        // Value="@Count" and @bind-Value="Count" (a Signal<int>) infer T = Int32; the first also sets an
        // init-only Prop<T>, which the generated method's initializer allows.
        var chosen = Dom.QueryAll("span", Has("chosen"));
        Assert.Equal("c:Int32=5", chosen[0].Children[0].Text);
        Assert.Equal("Int32=5", chosen[1].Children[0].Text);

        host.Numbers.Value = new[] { 4, 5, 6 };
        host.Count.Value = 7;
        Assert.Equal("4-5-6", pills[2].Children[0].Text);
        Assert.Equal("c:Int32=7", chosen[0].Children[0].Text);
        Assert.Equal("Int32=7", chosen[1].Children[0].Text);
    }

    [Fact]
    public void Bind_on_a_prop_passes_the_bound_expression_to_BoundSignal()
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui",
            "<div>\n  <Box @bind-Value=\"count\" />\n</div>",
            "App",
            "C:\\p\\",
            genericComponents: new GenericComponent("Box", new[] { "T" }) { CanInfer = true, Props = { ["Value"] = new InferableProp("T", reactive: true) } }.Serialize());

        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!.Replace("\r\n", "\n");

        // Of(count), not Of(() => count): no getter around the signal. .Of maps to the attribute (column 7).
        Assert.Matches("global::NetWasm\\.UI\\.TemplateRuntime\\.BoundSignal\n#line 2 \"C:\\\\p\\\\Host.nwui\"\n {6}\\.Of\n#line hidden\n\\(\n", source);
        Assert.DoesNotContain("SignalGetter", source);
        Assert.Contains("{ Value = new global::NetWasm.UI.Prop<__nwT>(__nwA0) }", source);
    }

    [Fact]
    public void BoundSignal_reads_a_signal_a_prop_or_a_plain_value()
    {
        var count = new Signal<int>(1);
        var fromSignal = TemplateRuntime.BoundSignal.Of(count);
        var fromReadOnly = TemplateRuntime.BoundSignal.Of((IReadOnlySignal<int>)count);
        var fromProp = TemplateRuntime.BoundSignal.Of(new Prop<int>(() => count.Value * 10));
        var fromValue = TemplateRuntime.BoundSignal.Of(7);

        Assert.Equal((1, 1, 10, 7), (fromSignal(), fromReadOnly(), fromProp(), fromValue()));
        count.Value = 2;
        Assert.Equal((2, 2, 20, 7), (fromSignal(), fromReadOnly(), fromProp(), fromValue()));

        // A signal goes to the signal overload (T is its value type), never to the base class's plain value.
        Func<int> typed = TemplateRuntime.BoundSignal.Of(new Computed<int>(() => count.Value + 1));
        Assert.Equal(3, typed());
    }

    [Fact]
    public void A_signal_getter_is_passed_through_SignalGetter_and_the_call_is_mapped_to_the_tag()
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui",
            "<div>\n  <Box Value=\"@count\" />\n</div>",
            "App",
            "C:\\p\\",
            genericComponents: new GenericComponent("Box", new[] { "T" }) { CanInfer = true, Props = { ["Value"] = new InferableProp("T", reactive: true) } }.Serialize());

        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!.Replace("\r\n", "\n");
        Assert.Contains("private static Box<__nwT> __nwInfer0<__nwT>(global::System.Func<__nwT> __nwA0)", source);

        // A CS0411 on the call lands on the tag (line 2, column 4: "Box"), not in the .g.cs file; one on
        // SignalGetter.Of (an expression without a type) lands on the attribute (column 7: "Value").
        Assert.Matches("#line 2 \"C:\\\\p\\\\Host.nwui\"\n {3}__nwInfer0\n", source);
        Assert.Matches("global::NetWasm\\.UI\\.TemplateRuntime\\.SignalGetter\n#line 2 \"C:\\\\p\\\\Host.nwui\"\n {6}\\.Of\n#line hidden\n\\(\\(\\) => ", source);
    }

    [Theory]
    [InlineData("<div><Box Format=\"@(v => v.ToString())\" /></div>", "no attribute here sets a property that uses 'T'")]
    [InlineData("<div><Box Format=\"@((v) => v.ToString())\" /></div>", "no attribute here sets a property that uses 'T'")]
    [InlineData("<div><Box Value=\"@null\" /></div>", "no attribute here sets a property that uses 'T'")]
    [InlineData("<div><Box Value=\"@default\" /></div>", "no attribute here sets a property that uses 'T'")]
    [InlineData("<div><Box Live=\"@null\" /></div>", "no attribute here sets a property that uses 'T'")]
    public void Only_positions_that_can_fix_a_type_parameter_count(string template, string message)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\", genericComponents: Box().Serialize());

        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("<div><Box Make=\"@(() => 1)\" /></div>")]                         // a lambda fixes a Func's return type
    [InlineData("<div><Box Value=\"@v\" Format=\"@(v => v.ToString())\" /></div>")]  // the lambda takes T from Value
    [InlineData("<div><Box Live=\"@n\" Value=\"@null\" /></div>")]
    public void Arguments_that_fix_a_type_parameter_infer_it(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Ok.nwui", template, "App", "C:\\p\\", genericComponents: Box().Serialize());

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("__nwInfer0<__nwT>(", result.Source);
    }

    [Theory]
    [InlineData("<div><Box Value=\"@v\" Label=\"x\" /></div>", "property 'Label' is init-only")]
    [InlineData("<div><Box Value=\"@v\"><template slot=\"Footer\">x</template></Box></div>", "property 'Footer' is init-only")]
    public void Init_only_properties_must_be_inferring_attributes(string template, string message)
    {
        var box = Box();
        box.InitOnly.Add("Label");
        box.InitOnly.Add("Footer");
        box.InitOnly.Add("Value");

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\", genericComponents: box.Serialize());

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains(message, result.Diagnostic!.Message);

        Assert.Contains("its type can't be written here", result.Diagnostic!.Message);

        // An init-only property that infers is set in the generated method's initializer: fine.
        var ok = TemplateCompiler.Compile("C:\\p\\Ok.nwui", "<div><Box Value=\"@v\" /></div>", "App", "C:\\p\\", genericComponents: box.Serialize());
        Assert.Null(ok.Diagnostic?.Message);

        // So is one that doesn't, once its type is known: the factory takes it as a parameter.
        box.Settable["Label"] = "string";
        box.Settable["Footer"] = "global::NetWasm.UI.Slot?";
        var known = TemplateCompiler.Compile("C:\\p\\Ok.nwui", template, "App", "C:\\p\\", genericComponents: box.Serialize());
        Assert.Null(known.Diagnostic?.Message);
        Assert.DoesNotContain("TemplateRuntime.With(", known.Source);
        Assert.Matches(@"\{ Value = __nwA0, (Label|Footer) = __nwR0 \}", known.Source);
    }

    [Fact]
    public void Init_only_properties_survive_serialization()
    {
        var box = Box();
        box.InitOnly.Add("Label");

        var read = GenericComponent.ParseAll(box.Serialize())["Box"];

        Assert.Equal(new[] { "Label" }, read.InitOnly);
        Assert.Empty(GenericComponent.ParseAll("Box\tT")["Box"].InitOnly);
    }

    [Fact]
    public void An_inferred_tag_sets_events_attributes_and_required_props_through_its_factory()
    {
        var host = new GenericPickerHost();
        App.Mount(host, "#app");

        // The first tag passes Label, OnPick and class to __nwInfer0, the second Label and OnPick to __nwInfer1 and
        // sets Note, whose type the factory can't name, afterwards.
        var buttons = Dom.QueryAll("button");
        Assert.Equal(2, buttons.Count);
        Assert.Equal("n", string.Concat(buttons[0].Children.Select(c => c.Text)));
        Assert.Equal("gp gp-a", buttons[0].Attributes["class"]);   // class="gp-a" reached Attributes
        Assert.Equal("s!", string.Concat(buttons[1].Children.Select(c => c.Text)));

        Fire(buttons[0], "click");
        Assert.Equal(6, host.Count.Value);     // @onpick got Value (5), typed int by inference
        Fire(buttons[1], "click");
        Assert.Equal("aa", host.Name);          // ... and string here
    }

    [Fact]
    public void Settable_lists_every_property_a_template_can_name_with_its_full_type()
    {
        const string text = "@typeparam T\n@prop T Value;\n@prop string Label;\n@event Action<T> Pick;\n@event Action? Done;\n<b />\n"
            + "@code {\n public List<T> Items { get; set; } = new();\n public int Count { get; init; }\n public Foo Other { get; set; } = new();\n"
            + " public string Hidden { get; private set; } = \"\";\n private int Mine { get; set; }\n public static int Shared { get; set; }\n}\n";
        var g = GenericComponent.FromTemplate(TemplateParser.Parse(text), "Box");

        Assert.Equal("global::NetWasm.UI.Prop<T>", g.Settable["Value"]);
        Assert.Equal("global::NetWasm.UI.Prop<string>", g.Settable["Label"]);
        Assert.Equal("global::System.Action<T>?", g.Settable["OnPick"]);
        Assert.Equal("global::System.Action?", g.Settable["OnDone"]);           // already nullable: no second '?'
        Assert.Equal("global::System.Collections.Generic.List<T>", g.Settable["Items"]);
        Assert.Equal("int", g.Settable["Count"]);
        Assert.Equal("global::NetWasm.UI.Content[]", g.Settable["Attributes"]);
        Assert.DoesNotContain("Other", g.Settable.Keys);                        // a type the parent's file can't name
        Assert.DoesNotContain("Hidden", g.Settable.Keys);
        Assert.DoesNotContain("Mine", g.Settable.Keys);
        Assert.DoesNotContain("Shared", g.Settable.Keys);
        Assert.DoesNotContain("OnPick", g.Props.Keys);                          // events never infer
    }

    [Fact]
    public void Settable_from_a_csharp_component_includes_its_base_classes()
    {
        const string extra = """

            public class Base<T> : Leaf { public virtual T? Shadowed { get; set; } public string Note { private get; set; } = ""; }
            public sealed class Derived<T> : Base<T> { public new int Shadowed { get; set; } }
            """;
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(InferComponents + extra) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var g = GenericComponent.FromSymbol(compilation.GetTypeByMetadataName("Derived`1")!);

        Assert.Equal("int", g.Settable["Shadowed"]);                             // the most derived declaration wins
        Assert.Equal("string", g.Settable["Note"]);                             // a public setter is enough
        Assert.Equal("global::NetWasm.UI.Content[]", g.Settable["Attributes"]); // from Component
    }

    [Fact]
    public void Settable_survives_serialization_and_merging()
    {
        var box = Box();
        box.Settable["Label"] = "string";
        box.Settable["Row"] = "global::NetWasm.UI.Slot<T>?";

        var read = GenericComponent.ParseAll(box.Serialize())["Box"];
        Assert.Equal(new Dictionary<string, string> { ["Label"] = "string", ["Row"] = "global::NetWasm.UI.Slot<T>?" }, read.Settable);

        // A line written before Settable existed still reads, with none.
        Assert.Empty(GenericComponent.ParseAll("Box\tT")["Box"].Settable);

        // A template and a C# part of the same class: each side's properties are kept, the first one's type wins.
        var other = Box();
        other.Settable["Label"] = "int";
        other.Settable["Extra"] = "bool";
        var merged = GenericComponent.ParseAll(box.Serialize() + "\n" + other.Serialize())["Box"];
        Assert.Equal("string", merged.Settable["Label"]);
        Assert.Equal("bool", merged.Settable["Extra"]);
        Assert.Equal(3, merged.Settable.Count);
    }

    [Fact]
    public void A_property_the_factory_cant_name_is_set_after_construction()
    {
        var box = Box();
        box.Settable["Label"] = "string";

        var result = TemplateCompiler.Compile("C:\\p\\Late.nwui", "<div><Box Value=\"@v\" Label=\"x\" Other=\"@o\" class=\"c\" /></div>", "App", "C:\\p\\", genericComponents: box.Serialize());

        Assert.Null(result.Diagnostic?.Message);
        var source = result.Source!.Replace("\r\n", "\n");
        Assert.Contains("TemplateRuntime.With(", source);
        Assert.Contains("{ Value = __nwA0, Label = __nwR0 }", source);         // what it can name goes to the factory
        Assert.Matches(@"__nwC\.\n#line [^\n]*\n\s*Other\n", source);             // the rest after it
        Assert.Contains("__nwC.Attributes = new global::NetWasm.UI.Content[]", source);   // Attributes isn't Settable here
    }

    // A component with a plain T, a Prop<T>, a Func<T, string> and a Func<T>.
    private static GenericComponent Box() => new("Box", new[] { "T" })
    {
        CanInfer = true,
        Props =
        {
            ["Value"] = new InferableProp("T", reactive: false),
            ["Live"] = new InferableProp("T", reactive: true),
            ["Format"] = new InferableProp("global::System.Func<T, string>", reactive: false),
            ["Make"] = new InferableProp("global::System.Func<T>", reactive: false),
        },
    };

    [Fact]
    public void A_generic_parent_infers_a_child_from_its_own_type_parameter()
    {
        var parent = new GenericParent<int> { Items = new(new[] { 7, 8 }) };
        App.Mount(parent, "#app");

        Assert.Equal(new[] { "7", "8" }, Dom.QueryAll("i").Select(i => i.Children[0].Text));
    }

    [Fact]
    public void Inference_emits_a_generic_method_with_renamed_type_parameters()
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui",
            "<div><DataList Items=\"@names\" Busy=\"@true\" /></div>",
            "App",
            "C:\\p\\",
            genericComponents: new GenericComponent("DataList", new[] { "TItem" })
            {
                CanInfer = true,
                Constraints = " where TItem : notnull",
                Props = { ["Items"] = new InferableProp("global::System.Collections.Generic.IReadOnlyList<TItem>", reactive: false) },
            }.Serialize());

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("private static DataList<__nwTItem> __nwInfer0<__nwTItem>(global::System.Collections.Generic.IReadOnlyList<__nwTItem> __nwA0) where __nwTItem : notnull", result.Source);
        Assert.Contains("=> new DataList<__nwTItem> { Items = __nwA0 };", result.Source);
        Assert.Matches(@"global::NetWasm\.UI\.TemplateRuntime\.With\(\s*#line \d+ ""[^""]+""\s+__nwInfer0\s+#line hidden\s+\(", result.Source);
        Assert.Contains("__nwC.", result.Source);
    }

    [Theory]
    [InlineData("<div><Pair First=\"@a\" /></div>", "no attribute here sets a property that uses 'TSecond'")]
    [InlineData("<div><Pair First=\"@a\" TSecond=\"int\" /></div>", "give all of its type arguments")]
    [InlineData("<div><Pair First=\"@a\" Second=\"@b\" @ref=\"pair\" /></div>", "'@ref' on <Pair> needs its type arguments")]
    public void Inference_errors_say_why(string template, string message)
    {
        var pair = new GenericComponent("Pair", new[] { "TFirst", "TSecond" })
        {
            CanInfer = true,
            Props =
            {
                ["First"] = new InferableProp("TFirst", reactive: false),
                ["Second"] = new InferableProp("TSecond", reactive: false),
            },
        };

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\", genericComponents: pair.Serialize());

        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Fact]
    public void Inference_needs_every_required_property_among_the_inferring_attributes()
    {
        var box = new GenericComponent("Box", new[] { "T" }) { CanInfer = true, Props = { ["Value"] = new InferableProp("T", reactive: false) } };
        box.Required.Add("Label");

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<div><Box Value=\"@v\" Label=\"x\" /></div>", "App", "C:\\p\\", genericComponents: box.Serialize());

        Assert.Contains("required property 'Label'", result.Diagnostic!.Message);
    }

    private const string Tagged = "@typeparam T\n@prop T Value;\n@prop required string Label;\n<b>@Label</b>\n";

    [Fact]
    public void A_required_template_prop_is_set_by_the_factory_and_must_be_given()
    {
        // '@prop required' on a generic template: the factory's object initializer sets it, whether or not its
        // attribute infers a type argument, so a tag that gives it compiles and one that leaves it out is NWUI002
        // at the tag, not CS9035 in generated code.
        var tagged = GenericComponent.FromTemplate(TemplateParser.Parse(Tagged), "Tagged");
        Assert.Contains("Label", tagged.Required);
        Assert.DoesNotContain("Value", tagged.Required);
        Assert.Equal("global::NetWasm.UI.Prop<string>", tagged.Settable["Label"]);

        var (generator, output) = RunTagged("<div>\n  <Tagged Value=\"@n\" Label=\"x\" />\n</div>\n@code { int n; }\n");
        Assert.DoesNotContain(generator, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(output.SyntaxTrees, t => t.ToString().Contains(", Label = __nwR0 };", StringComparison.Ordinal));

        var (missing, missingOutput) = RunTagged("<div>\n  <Tagged Value=\"@n\" />\n</div>\n@code { int n; }\n");
        var error = Assert.Single(missing, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("NWUI002", error.Id);
        Assert.Contains("required property 'Label'", error.GetMessage());
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);   // the <Tagged> line in Host.nwui
        Assert.DoesNotContain(missingOutput.GetDiagnostics(), d => d.Id == "CS9035");

        // With explicit type arguments the same tag compiles: the object initializer sets Label.
        var (explicitGenerator, explicitOutput) = RunTagged("<div>\n  <Tagged T=\"int\" Value=\"@n\" Label=\"x\" />\n</div>\n@code { int n; }\n");
        Assert.DoesNotContain(explicitGenerator, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(explicitOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }

    private static (IReadOnlyList<Diagnostic> Generator, Compilation Output) RunTagged(string host)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText(@"C:\p\Tagged.nwui", Tagged), new InMemoryText(@"C:\p\Host.nwui", host) });
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generator);
        return (generator, output);
    }

    [Theory]
    [InlineData("IReadOnlyList<TItem>", "global::System.Collections.Generic.IReadOnlyList<TItem>")]
    [InlineData("Signal<IReadOnlyList<TItem>?>", "global::NetWasm.UI.Reactive.Signal<global::System.Collections.Generic.IReadOnlyList<TItem>?>")]
    [InlineData("Func<TItem, string>", "global::System.Func<TItem, string>")]
    [InlineData("TItem[]", "TItem[]")]
    [InlineData("(TItem Item, int Index)", "(TItem Item, int Index)")]
    [InlineData("Func<TItem, Content>", "global::System.Func<TItem, global::NetWasm.UI.Content>")]
    [InlineData("System.Collections.Generic.IReadOnlyList<TItem>", "global::System.Collections.Generic.IReadOnlyList<TItem>")]
    [InlineData("global::System.Func<TItem, bool>", "global::System.Func<TItem, bool>")]
    [InlineData("Fruit<TItem>", null)]
    [InlineData("IReadOnlyList<Fruit>", null)]
    [InlineData("My.IReadOnlyList<TItem>", null)]
    public void Template_property_types_are_qualified_from_well_known_names_only(string type, string? expected)
    {
        Assert.Equal(expected, GenericComponent.Qualify(type, new HashSet<string> { "TItem" }));
    }

    // ---- compiled end to end: the generator on a template, then C# on the result ----

    [Fact]
    public void A_template_passing_on_its_own_prop_infers_the_props_value_type()
    {
        var level = new Signal<int>(3);
        App.Mount(new PropForward { Level = level }, "#app");

        // Value="@Level" (a Prop<int>) infers T = Int32, not Prop<Int32>, and still follows the parent's signal.
        var chosen = Dom.Query("span")!;
        Assert.Equal("f:Int32=3", chosen.Children[0].Text);
        level.Value = 9;
        Assert.Equal("f:Int32=9", chosen.Children[0].Text);
    }

    // C# components for the end-to-end checks; each one isolates a shape of property or constraint.
    private const string InferComponents = """
        global using System;
        global using System.Collections.Generic;
        global using NetWasm.UI;
        global using NetWasm.UI.Reactive;
        public interface IFoo { }
        public sealed class Foo : IFoo { }
        public abstract class Leaf : Component { protected override Node Build() => Html.Text("x"); }
        public sealed class Box<T> : Leaf { public Prop<T> Value { get; set; } public string Label { get; set; } = ""; public Func<T, string>? Format { get; set; } public T? Plain { get; set; } }
        public sealed class Pair<A, C> : Leaf { public A? First { get; set; } public C? Second { get; set; } public Func<A, C>? Map { get; set; } }
        public sealed class Cls<T> : Leaf where T : class { public T? V { get; set; } }
        public sealed class Str<T> : Leaf where T : struct { public T V { get; set; } }
        public sealed class Ctor<T> : Leaf where T : new() { public T? V { get; set; } }
        public sealed class Iface<T> : Leaf where T : IFoo { public T? V { get; set; } }
        public sealed class Keyed<TItem, TKey> : Leaf where TKey : IComparable<TKey> { public List<TItem>? Items { get; set; } public Func<TItem, TKey>? KeyOf { get; set; } }
        public sealed class Rows<T> : Leaf { public Signal<T> Sel { get; set; } = new(default!); public Slot<T>? Row { get; set; } public string Note { get; set; } = ""; }
        public sealed class SlotOnly<T> : Leaf { public Slot<T>? Row { get; set; } }
        public sealed class Init<T> : Leaf { public required T V { get; init; } public string L { get; init; } = ""; public string M { get; set; } = ""; }
        public sealed class PropList<T> : Leaf { public Prop<IReadOnlyList<T>> Items { get; set; } }
        public sealed class PropSig<T> : Leaf { public Prop<IReadOnlySignal<T>> S { get; set; } }
        public sealed class PropSignal<T> : Leaf { public Prop<Signal<T>> S { get; set; } }
        public sealed class PropProp<T> : Leaf { public Prop<Prop<T>> P { get; set; } }
        public sealed class PropMine<T> : Leaf { public Prop<Mine<T>> S { get; set; } }
        public sealed class PropFn<T> : Leaf { public Prop<Func<int, T>> F { get; set; } }
        public sealed class Tup<T> : Leaf { public (T, int) V { get; set; } }
        public sealed class Zero<T0> : Leaf { public T0? V { get; set; } }
        public class Mine<T> : IReadOnlySignal<T> { public T Value => default!; public T Peek() => default!; }
        """;

    // The host's members that the templates below use.
    private const string InferHostCode = """

        @prop int Level = 5;
        @code {
            public Signal<int> count = new(1);
            public Computed<int> comp = null!;
            public IReadOnlySignal<int> ro = null!;
            public Mine<int> mine = new();
            public Signal<int>? maybe;
            public Signal<Signal<int>> nested = null!;
            public Signal<List<int>> slist = new(new());
            public Func<int> fn = () => 1;
            public object obj = 1;
            public string str = "";
            public Foo foo = new();
            public List<int> list = new();
            public bool flag;
            public int num;
            public Signal<int> GetSignal() => count;
            static string Conv(int x) => x.ToString();
        }
        """;

    /// <summary>
    /// Runs the generator on <paramref name="template"/> (plus <see cref="InferHostCode"/>) against
    /// <see cref="InferComponents"/> and compiles the result: the generator's diagnostics, the C# errors (id, mapped
    /// path, line, column), the type arguments C# chose for each <c>__nwInferN</c> call, and the generated source.
    /// </summary>
    private static (IReadOnlyList<Diagnostic> Generator, List<(string Id, string Path, int Line, int Column)> Errors, List<string> Inferred, string Source)
        CompileInferred(string template, string hostCode = InferHostCode)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(InferComponents) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Host.nwui", template + hostCode) });

        var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generator);
        var errors = output.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Id, d.Location.GetMappedLineSpan()))
            .Select(e => (e.Id, e.Item2.Path, e.Item2.StartLinePosition.Line, e.Item2.StartLinePosition.Character))
            .ToList();
        var inferred = new List<string>();
        foreach (var tree in output.SyntaxTrees)
        {
            var model = output.GetSemanticModel(tree);
            foreach (var call in tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(call).Symbol is IMethodSymbol m && m.Name.StartsWith("__nwInfer", StringComparison.Ordinal))
                {
                    inferred.Add(m.Name + "<" + string.Join(", ", m.TypeArguments.Select(t => t.ToDisplayString())) + ">");
                }
            }
        }

        var source = string.Join("\n", run.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
        return (generator, errors, inferred, source);
    }

    [Theory]
    // A Prop<T> given a signal of any kind, or @bind- to one: T is the value's type, as on an explicit tag.
    [InlineData("<div><Box Value=\"@count\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box Value=\"@comp\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box Value=\"@ro\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box Value=\"@mine\" /></div>", "__nwInfer0<int>")]                 // a user type implementing IReadOnlySignal<T>
    [InlineData("<div><Box Value=\"@GetSignal()\" /></div>", "__nwInfer0<int>")]          // a method returning a signal
    [InlineData("<div><Box Value=\"@maybe\" /></div>", "__nwInfer0<int>")]                // a nullable signal
    [InlineData("<div><Box @bind-Value=\"count\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box @bind-Value=\"num\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box @bind-Value=\"Level\" Label=\"q\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box Value=\"@Level\" /></div>", "__nwInfer0<int>")]                // the template's own @prop (a Prop<int>)
    [InlineData("<div><PropList Items=\"@slist\" /></div>", "__nwInfer0<int>")]           // Signal<List<int>> to Prop<IReadOnlyList<T>>
    [InlineData("<div><PropList Items=\"@list\" /></div>", "__nwInfer0<int>")]
    // Whatever isn't a signal keeps its own type, as new Prop<X>(() => expr) would with that X.
    [InlineData("<div><Box Value=\"@nested\" /></div>", "__nwInfer0<NetWasm.UI.Reactive.Signal<int>>")]
    [InlineData("<div><Box Value=\"@obj\" /></div>", "__nwInfer0<object>")]
    [InlineData("<div><Box Value=\"@fn\" /></div>", "__nwInfer0<System.Func<int>>")]
    [InlineData("<div><Box Value=\"@(new { A = 1 })\" /></div>", "__nwInfer0<<anonymous type: int A>>")]
    [InlineData("<div><Box Value=\"@((1, str))\" /></div>", "__nwInfer0<(int, string str)>")]
    [InlineData("<div><Box Value=\"@default(int)\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box Value=\"@(flag ? 1 : 2)\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Box Value=\"hello\" /></div>", "__nwInfer0<string>")]
    [InlineData("<div><Box Value=\"a @str\" /></div>", "__nwInfer0<string>")]
    // A Prop whose value type is itself a signal or a Prop keeps the expression's own type, as an explicit tag does.
    [InlineData("<div><PropSig S=\"@count\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><PropSig S=\"@comp\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><PropSignal S=\"@count\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><PropProp P=\"@Level\" /></div>", "__nwInfer0<int>")]
    // Several type parameters, constraints, nested generics, and lambdas that take a type parameter fixed elsewhere.
    [InlineData("<div><Pair First=\"@(1)\" Second=\"@str\" /></div>", "__nwInfer0<int, string>")]
    [InlineData("<div><Pair First=\"@(1)\" Map=\"@(x => x.ToString())\" /></div>", "__nwInfer0<int, string>")]  // a nullable Func's return type
    [InlineData("<div><Pair First=\"@(1)\" Map=\"@Conv\" /></div>", "__nwInfer0<int, string>")]                  // a method group
    [InlineData("<div><Keyed Items=\"@list\" KeyOf=\"@(x => x.ToString())\" /></div>", "__nwInfer0<int, string>")]
    [InlineData("<div><Cls V=\"@str\" /></div>", "__nwInfer0<string>")]
    [InlineData("<div><Str V=\"@(1)\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Iface V=\"@foo\" /></div>", "__nwInfer0<Foo>")]
    [InlineData("<div><Tup V=\"@((str, 1))\" /></div>", "__nwInfer0<string>")]
    [InlineData("<div><Init V=\"@(1)\" M=\"x\" /></div>", "__nwInfer0<int>")]           // required + init V infers; M is settable
    [InlineData("<div><p>x</p><Zero V=\"@(1)\" /></div>", "__nwInfer0<int>")]           // __nwT0 is also the static template's name
    [InlineData("<Box Value=\"@(1)\" Label=\"r\" />", "__nwInfer0<int>")]
    // Init-only and required properties, inferring or not, are all set in the factory's object initializer.
    [InlineData("<div><Init V=\"@(1)\" L=\"x\" /></div>", "__nwInfer0<int>")]
    [InlineData("<div><Init V=\"@(1)\" L=\"x\" M=\"y\" class=\"c\" /></div>", "__nwInfer0<int>")]                // the template's root
    [InlineData("<div><Box Value=\"@(1)\" class=\"c\" @onclick=\"() => {}\" /></div>", "__nwInfer0<int>")]
    public void Inferred_type_arguments_are_the_ones_an_explicit_tag_would_need(string template, string expected)
    {
        var (generator, errors, inferred, _) = CompileInferred(template);

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(new[] { expected }, inferred);
    }

    // Host members with nested generic and nullable types, for the theory below.
    private const string NestedHostCode = """

        @code {
            public Signal<Dictionary<string, List<int?>>> dict = new(new());
            public Signal<List<int?>> nlist = new(new());
            public List<List<int>> lists = new();
            public List<int?> plain = new();
            public Signal<int?> sn = new(null);
            public int? ni;
            public string? ns;
            public KeyValuePair<string, List<int>> kv;
            public Signal<(int A, List<string?> B)> tup = new(default);
        }
        """;

    [Theory]
    // Nested generic arguments: the whole type is inferred, through a signal and through IReadOnlyList<T>.
    [InlineData("<div><Box Value=\"@dict\" /></div>", "__nwInfer0<System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int?>>>")]
    [InlineData("<div><PropList Items=\"@lists\" /></div>", "__nwInfer0<System.Collections.Generic.List<int>>")]
    [InlineData("<div><Box Value=\"@(new List<Dictionary<int, string>>())\" /></div>", "__nwInfer0<System.Collections.Generic.List<System.Collections.Generic.Dictionary<int, string>>>")]
    [InlineData("<div><Pair First=\"@kv\" Second=\"@(kv.Value)\" /></div>", "__nwInfer0<System.Collections.Generic.KeyValuePair<string, System.Collections.Generic.List<int>>, System.Collections.Generic.List<int>>")]
    [InlineData("<div><Box Value=\"@tup\" /></div>", "__nwInfer0<(int A, System.Collections.Generic.List<string?> B)>")]
    // Nullable arguments: a nullable value type stays nullable, in a signal, a list or a plain field.
    [InlineData("<div><PropList Items=\"@nlist\" /></div>", "__nwInfer0<int?>")]
    [InlineData("<div><PropList Items=\"@plain\" /></div>", "__nwInfer0<int?>")]
    [InlineData("<div><Box Value=\"@sn\" /></div>", "__nwInfer0<int?>")]
    [InlineData("<div><Box Value=\"@ni\" /></div>", "__nwInfer0<int?>")]
    [InlineData("<div><Box @bind-Value=\"sn\" /></div>", "__nwInfer0<int?>")]
    [InlineData("<div><Box Value=\"@ns\" /></div>", "__nwInfer0<string?>")]
    [InlineData("<div><Keyed Items=\"@plain\" KeyOf=\"@(x => x ?? 0)\" /></div>", "__nwInfer0<int?, int>")]
    public void Nested_generic_and_nullable_arguments_infer_the_whole_type(string template, string expected)
    {
        var (generator, errors, inferred, _) = CompileInferred(template, NestedHostCode);

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(new[] { expected }, inferred);
    }

    [Fact]
    public void Inferred_tags_get_one_method_each_inside_blocks_slots_and_other_inferred_tags()
    {
        const string template = """
            <div>
                <Box Value="@(1)" /><Box Value="@str" />
                @foreach (var i in list) {
                    <Box Value="@i" />
                }
                @if (flag) {
                    <Box Value="@flag" />
                }
                <Rows Sel="@count" Note="a">
                    <template slot="Row" context="v">
                        <Rows Sel="@nested" Note="b">
                            <template slot="Row" context="w"><Box Value="@w" Label="z" /></template>
                        </Rows>
                    </template>
                </Rows>
            </div>
            """;

        var (generator, errors, inferred, source) = CompileInferred(template);

        Assert.Empty(generator);
        Assert.Empty(errors);
        // The inner <Rows> gets Signal<int> from Sel="@nested"; its row's w is that Signal<int>, so the <Box> is int.
        Assert.Equal(
            new[] { "__nwInfer0<int>", "__nwInfer1<string>", "__nwInfer2<int>", "__nwInfer3<bool>", "__nwInfer4<int>", "__nwInfer5<NetWasm.UI.Reactive.Signal<int>>", "__nwInfer6<int>" },
            inferred.OrderBy(n => n, StringComparer.Ordinal));

        // Every attribute and slot here has a type the factories can name, so all of them, the nested slots
        // included, are arguments of the __nwInferN calls: no TemplateRuntime.With and no lambda after construction.
        Assert.DoesNotContain("TemplateRuntime.With(", source);
        Assert.Contains("Row = __nwR", source);
        Assert.Contains("Note = __nwR", source);
    }

    [Theory]
    // Constraints the arguments break: C# reports them on the generated call, which is mapped to the tag.
    [InlineData("<div><Cls V=\"@(1)\" /></div>", "CS0452", 0, 6)]
    [InlineData("<div><Str V=\"@str\" /></div>", "CS0453", 0, 6)]
    [InlineData("<div><Ctor V=\"@str\" /></div>", "CS0310", 0, 6)]
    [InlineData("<div><Iface V=\"@(1)\" /></div>", "CS0315", 0, 6)]
    [InlineData("<div><Keyed Items=\"@list\" KeyOf=\"@(x => foo)\" /></div>", "CS0311", 0, 6)]
    // What the text-based checks can't see (a method group's type, a user's own signal type): CS0411 at the tag.
    [InlineData("<div><Pair Map=\"@Conv\" /></div>", "CS0411", 0, 6)]
    [InlineData("<div><PropMine S=\"@mine\" /></div>", "CS0411", 0, 6)]
    [InlineData("<div>\n  <Pair\n    Map=\"@Conv\" /></div>", "CS0411", 1, 3)]
    // An expression without a type given to a Prop: CS0411 on SignalGetter.Of, mapped to the attribute.
    [InlineData("<div><PropFn F=\"@Conv\" /></div>", "CS0411", 0, 13)]
    // Errors in the arguments themselves stay where they are in the template.
    [InlineData("<div><Box Value=\"@null\" Plain=\"@(1)\" /></div>", "CS0037", 0, 18)]
    [InlineData("<div><Box Value=\"@List<int\" /></div>", "CS0305", 0, 18)]
    [InlineData("<div><Box Value=\"@missing\" /></div>", "CS0103", 0, 18)]
    public void Csharp_errors_on_inferred_tags_point_at_the_template(string template, string id, int line, int column)
    {
        var (generator, errors, _, _) = CompileInferred(template);

        Assert.Empty(generator);
        Assert.Contains((id, "C:\\p\\Host.nwui", line, column), errors);
        Assert.All(errors, e => Assert.Equal("C:\\p\\Host.nwui", e.Path));
    }

    [Theory]
    [InlineData("<div><Box Format=\"@(v => v.ToString())\" /></div>", "uses 'T'")]                 // a lambda's parameter
    [InlineData("<div><Pair Map=\"@((int x) => x.ToString())\" /></div>", "uses 'A'")]          // explicit types: a known limitation
    [InlineData("<div><Pair First=\"@(1)\" /></div>", "uses 'C'")]
    [InlineData("<div><SlotOnly><template slot=\"Row\" context=\"r\">@r</template></SlotOnly></div>", "uses 'T'")]  // only a slot uses T
    [InlineData("<div><Box Plain=\"@new()\" /></div>", "uses 'T'")]
    [InlineData("<div><Box Plain=\"@((null))\" /></div>", "uses 'T'")]
    [InlineData("<div><Init M=\"x\" /></div>", "uses 'T'")]
    [InlineData("<div><Pair A=\"int\" First=\"@(1)\" Second=\"@str\" /></div>", "give all of its type arguments")]  // explicit mixed with inferred
    public void Template_errors_on_inferred_tags_point_at_the_tag(string template, string message)
    {
        var (generator, _, _, _) = CompileInferred(template);

        var d = Assert.Single(generator);
        Assert.Equal("NWUI002", d.Id);
        Assert.Contains(message, d.GetMessage());
        var span = d.Location.GetLineSpan();
        Assert.Equal("C:\\p\\Host.nwui", span.Path);
        Assert.Equal((0, 5), (span.StartLinePosition.Line, span.StartLinePosition.Character));
    }

    [Theory]
    [InlineData("<div><Box T=\"int\" Value=\"@count\" /></div>", "new Box<int> {")]
    [InlineData("<div><Box T=\"int\" Value=\"@Level\" @bind-Plain=\"num\" /></div>", "new Box<int> {")]
    [InlineData("<div><PropSig T=\"int\" S=\"@count\" /></div>", "new PropSig<int> {")]
    [InlineData("<div><Init T=\"int\" V=\"@(1)\" L=\"x\" /></div>", "new Init<int> {")]
    [InlineData("<div><Pair A=\"int\" C=\"string\" Map=\"@(x => x.ToString())\" /></div>", "new Pair<int, string> {")]
    public void Tags_with_type_arguments_are_built_directly_as_before(string template, string expected)
    {
        var (generator, errors, inferred, source) = CompileInferred(template);

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Empty(inferred);
        Assert.Contains(expected, source);
        Assert.DoesNotContain("__nwInfer", source);
        Assert.DoesNotContain("SignalGetter", source);
    }

    // ---- adversarial templates: diagnostics or code, never a hang or an exception in the generator ----

    [Fact]
    public void Hundreds_of_inferred_tags_get_distinct_methods()
    {
        var tags = string.Concat(Enumerable.Range(0, 300).Select(i => $"<Box Value=\"@({i})\" />"));

        var (generator, errors, inferred, _) = CompileInferred("<div>" + tags + "</div>");

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(300, inferred.Distinct().Count());
    }

    [Fact]
    public void Deeply_nested_inferred_tags_compile()
    {
        // C# compile time grows about 1.5-2x per level of nested slots, explicit tags included (nested lambdas
        // that each need binding against their target), so C# is checked at a modest depth and the generator deeper.
        static string Nest(int depth) =>
            "<div>" + string.Concat(Enumerable.Range(0, depth).Select(i => $"<Rows Sel=\"@count\"><template slot=\"Row\" context=\"v{i}\">"))
            + "<Box Value=\"@v0\" />" + string.Concat(Enumerable.Repeat("</template></Rows>", depth)) + "</div>";

        var (generator, errors, inferred, _) = CompileInferred(Nest(8));
        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(9, inferred.Count);

        var rows = new GenericComponent("Rows", new[] { "T" }) { CanInfer = true, Props = { ["Sel"] = new InferableProp("global::NetWasm.UI.Reactive.Signal<T>", reactive: false) } };
        var box = new GenericComponent("Box", new[] { "T" }) { CanInfer = true, Props = { ["Value"] = new InferableProp("T", reactive: true) } };

        // Each level is a component and a <template>, two levels of code nesting, so the generator is checked right at the
        // limit (#116) and one level past it, where it reports NWUI002 rather than inferring anything.
        const int levels = TemplateParser.MaxCodeDepth / 2;
        var components = rows.Serialize() + "\n" + box.Serialize();
        var result = TemplateCompiler.Compile("C:\\p\\Deep.nwui", Nest(levels), "App", "C:\\p\\", genericComponents: components);
        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("__nwInfer" + levels + "<", result.Source);

        var tooDeep = TemplateCompiler.Compile("C:\\p\\Deep.nwui", Nest(levels + 1), "App", "C:\\p\\", genericComponents: components);
        Assert.Equal("NWUI002", tooDeep.Diagnostic?.Id);
        Assert.Null(tooDeep.Source);
    }

    [Fact]
    public void Long_and_deeply_parenthesized_expressions_are_classified_in_linear_time()
    {
        // 200k parentheses: peeling them one level at a time with a rescan would take minutes.
        const int depth = 100_000;
        var deep = new string('(', depth) + "x => 1" + new string(')', depth);
        Assert.Equal("x => 1", TemplateEmitter.StripOuterParens(deep));

        var result = TemplateCompiler.Compile("C:\\p\\Deep.nwui", "<div><Box Make=\"@" + deep + "\" /></div>", "App", "C:\\p\\", genericComponents: Box().Serialize());
        Assert.Null(result.Diagnostic?.Message);

        var sum = "(" + string.Join(" + ", Enumerable.Repeat("1", 50_000)) + ")";
        var (generator, errors, inferred, _) = CompileInferred("<div><Box Value=\"@" + sum + "\" /></div>");
        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(new[] { "__nwInfer0<int>" }, inferred);
    }

    [Theory]
    [InlineData("<div><Box Value=\"@(1\" /></div>", "NWUI001")]
    [InlineData("<div><Box Value=\"@((x => 1)\" /></div>", "NWUI001")]
    [InlineData("<div><Box Format=\"@(()\" /></div>", "NWUI001")]
    public void Unbalanced_attribute_expressions_are_template_errors(string template, string id)
    {
        var (generator, _, _, _) = CompileInferred(template);

        Assert.Equal(id, Assert.Single(generator).Id);
    }

    [Theory]
    [InlineData("x", "x")]
    [InlineData(" ( x ) ", "x")]
    [InlineData("((x => 1))", "x => 1")]
    [InlineData("( ( null ) )", "null")]
    [InlineData("(a) + (b)", "(a) + (b)")]
    [InlineData("(x) => x", "(x) => x")]
    [InlineData("((a), (b))", "(a), (b)")]
    [InlineData("()", "")]
    [InlineData("(()", "(()")]
    [InlineData("())", "())")]
    [InlineData(")(", ")(")]
    [InlineData("", "")]
    public void Outer_parentheses_are_stripped_only_when_they_wrap_everything(string code, string expected)
    {
        Assert.Equal(expected, TemplateEmitter.StripOuterParens(code));
    }

    [Fact]
    public void The_generated_method_is_built_from_the_component_not_the_template_text()
    {
        // Attribute text only ever appears as the call's arguments, under #line; the method's name, type parameters,
        // parameter types and initializer come from the component's own names and a counter.
        const string template = "<div><Box Value=\"@(\"*/ } class Evil { \")\" Format=\"@(v => \"} void Evil2() {\")\" /></div>";
        var (generator, errors, inferred, source) = CompileInferred(template);

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(new[] { "__nwInfer0<string>" }, inferred);
        var method = Regex.Match(source.Replace("\r\n", "\n"), @"// Infers the type arguments of <Box> at line 1\.\n.*\n.*\n").Value;
        Assert.Equal(
            "// Infers the type arguments of <Box> at line 1.\n" +
            "    private static Box<__nwT> __nwInfer0<__nwT>(global::System.Func<__nwT> __nwA0, global::System.Func<__nwT, string>? __nwA1)\n" +
            "        => new Box<__nwT> { Value = new global::NetWasm.UI.Prop<__nwT>(__nwA0), Format = __nwA1 };\n",
            method);
    }
}
