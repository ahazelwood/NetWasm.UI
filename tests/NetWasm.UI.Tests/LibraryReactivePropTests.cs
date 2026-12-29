using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>Prop&lt;T&gt;</c> properties of components from referenced assemblies: a tag passes a getter, as for the project's
/// own components, so the component follows the expression. The same for those the project's own components inherit.
/// Every case compiles the generated code.
/// </summary>
public class LibraryReactivePropTests
{
    private const string Build = " protected override NetWasm.UI.Node Build() => null!; }";

    private const string Kit =
        "namespace Kit { public abstract class Base : NetWasm.UI.Component { public NetWasm.UI.Prop<bool> Busy { get; set; } }"
        + " public sealed class Bar : Base { public NetWasm.UI.Prop<int> Value { get; set; } public NetWasm.UI.Prop<string?> Label { get; set; } public int Max { get; set; }" + Build
        + " public sealed class Rows<T> : Base { public T? First { get; set; }" + Build + " }";

    private const string Code = "\n@code { NetWasm.UI.Reactive.Signal<int> Count = new(1); int N() { return 1; } }";

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private static GeneratorDriver Driver(params (string Name, string Text)[] templates) =>
        CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            templates.Select(t => (AdditionalText)new Text("C:\\p\\" + t.Name + ".nwui", t.Text)),
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    // The code generated for the template, on one line; it must compile.
    private static string Compile(string host, string[] libraries, string code = "", params (string Name, string Text)[] templates)
    {
        var references = libraries.Select((l, i) => LazyComponentGeneratorTests.Library("Kit" + i, l)).ToArray();
        var run = Driver(templates.Prepend(("Host", host + Code)).ToArray())
            .RunGeneratorsAndUpdateCompilation(LazyComponentGeneratorTests.Compilation("App", code, references), out var output, out var generator);

        Assert.Empty(generator);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var source = run.GetRunResult().Results.Single().GeneratedSources.Single(s => s.HintName.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).SourceText.ToString();
        return string.Join(" ", source.Split('\n').Where(l => !l.StartsWith('#')).Select(l => l.Trim()));
    }

    [Theory]
    [InlineData("<Bar Value=\"@(N() + 1)\" />", "() => N() + 1")]
    [InlineData("<Bar Value=\"@Count\" />", "() => Count")]
    [InlineData("<Bar Label=\"n: @N()\" />", "() => ")]
    [InlineData("<Bar Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<Rows T=\"int\" Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<Rows First=\"@N()\" Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    public void A_tag_passes_a_getter(string tag, string getter) =>
        Assert.Contains(getter, Compile("@using Kit\n<div>" + tag + "</div>", new[] { Kit }));

    [Theory]
    [InlineData("<Bar Max=\"@N()\" />")]
    [InlineData("<Bar Busy=\"@true\" Value=\"@(5)\" />")]
    [InlineData("<Bar Busy Label=\"@null\" />")]
    public void A_plain_property_or_a_fixed_value_gets_none(string tag) =>
        Assert.DoesNotContain("() =>", Compile("@using Kit\n<div>" + tag + "</div>", new[] { Kit }));

    [Theory]
    [InlineData("new(() => N())")]
    [InlineData("new NetWasm.UI.Prop<int>(() => N())")]
    public void A_prop_made_in_the_attribute_still_compiles(string value) =>
        Assert.Contains("() => N()", Compile("@using Kit\n<div><Bar Value=\"@(" + value + ")\" /></div>", new[] { Kit }));

    [Fact]
    public void The_projects_own_component_wins_over_a_librarys()
    {
        const string host = "<div><Bar Value=\"@N()\" /></div>";

        Assert.DoesNotContain("() =>", Compile(host, new[] { Kit }, "public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; }" + Build));
        Assert.DoesNotContain("() =>", Compile(host, new[] { Kit }, templates: ("Bar", "<b></b>\n@code { public int Value { get; set; } }")));
    }

    [Fact]
    public void Libraries_that_disagree_on_a_property_get_its_value()
    {
        const string other = "namespace Other { public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; } public NetWasm.UI.Prop<bool> Busy { get; set; }" + Build + " }";
        const string host = "<div><Bar Value=\"@N()\" Busy=\"@(N() > 1)\" /></div>";

        foreach (var ns in new[] { "Kit", "Other" })
        {
            var source = Compile("@using " + ns + "\n" + host, new[] { Kit, other });
            Assert.Contains("() => N() > 1", source);
            Assert.DoesNotContain("() => N() }", source);
            Assert.DoesNotContain("() => N())", source);
        }
    }

    [Fact]
    public void An_alias_means_the_component_it_names()
    {
        const string other = "namespace Other { public sealed class Meter : NetWasm.UI.Component { public int Value { get; set; }" + Build + " }";

        Assert.Contains("() => N()", Compile("@using Gauge = Kit.Bar\n<div><Gauge Value=\"@N()\" /></div>", new[] { Kit }));
        Assert.DoesNotContain("() =>", Compile("@using Bar = Other.Meter\n<div><Bar Value=\"@N()\" /></div>", new[] { Kit, other }));
        Assert.DoesNotContain("() =>", Compile("<div><Bar Value=\"@N()\" /></div>", new[] { Kit, other }, "global using Bar = Other.Meter;"));
    }

    private const string Own =
        "public abstract class OwnBase<T> : NetWasm.UI.Component { public NetWasm.UI.Prop<T> Value { get; set; } internal NetWasm.UI.Prop<bool> Busy { get; set; } public int Max { get; set; } }"
        + " public abstract class Middle : OwnBase<int> { }"
        + " public sealed class MyBar : Middle { " + Build
        + " public sealed class MyRows<T> : Middle { public T? First { get; set; }" + Build
        + " public sealed class Hides : Middle { public new int Value { get; set; }" + Build;

    [Theory]
    [InlineData("<MyBar Value=\"@(N() + 1)\" />", "() => N() + 1")]
    [InlineData("<MyBar Value=\"@Count\" />", "() => Count")]
    [InlineData("<MyBar Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<MyRows T=\"int\" Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<Hides Busy=\"@(N() > 1)\" />", "() => N() > 1")]
    [InlineData("<MyBar Value=\"@(new(() => N()))\" />", "() => N()")]
    public void An_inherited_property_gets_a_getter(string tag, string expected) =>
        Assert.Contains(expected, Compile("<div>" + tag + "</div>", Array.Empty<string>(), Own));

    [Theory]
    [InlineData("<MyBar Max=\"@N()\" />")]
    [InlineData("<MyBar Value=\"@(5)\" Busy=\"@true\" />")]
    [InlineData("<Hides Value=\"@N()\" />")]
    public void An_inherited_plain_property_or_a_fixed_value_gets_none(string tag) =>
        Assert.DoesNotContain("() =>", Compile("<div>" + tag + "</div>", Array.Empty<string>(), Own));

    [Fact]
    public void A_base_class_can_be_a_librarys_or_a_template()
    {
        Assert.Contains("() => N() > 1", Compile("<div><Mine Busy=\"@(N() > 1)\" /></div>", new[] { Kit }, "public sealed class Mine : Kit.Base {" + Build));

        var stepper = ("Stepper", "@prop int Max = 1\n@prop int Min = 1\n<b>@Max</b>");
        const string special = "public class Special : Stepper { public new int Min { get; set; } }";
        Assert.Contains("() => N()", Compile("<div><Special Max=\"@N()\" /></div>", Array.Empty<string>(), special, stepper));
        Assert.Contains("() => N()", Compile("<div><Special Max=\"@N()\" /></div>", Array.Empty<string>(), special + " public partial class Stepper { }", stepper));
        Assert.DoesNotContain("() =>", Compile("<div><Special Min=\"@N()\" /></div>", Array.Empty<string>(), special, stepper));
    }

    [Fact]
    public void Another_meaning_of_an_inheriting_components_name_wins_or_leaves_the_property_out()
    {
        const string host = "<div><MyBar Value=\"@N()\" /></div>";
        const string plain = "public sealed class {0} : NetWasm.UI.Component { public int Value { get; set; }" + Build;
        var nested = "namespace Away { " + Own + " } ";

        Assert.DoesNotContain("() =>", Compile(host, Array.Empty<string>(), nested + plain.Replace("{0}", "MyBar")));
        Assert.DoesNotContain("() =>", Compile(host, Array.Empty<string>(), "global using MyBar = Other; " + nested + plain.Replace("{0}", "Other")));
        Assert.DoesNotContain("() =>", Compile(host, Array.Empty<string>(), nested, ("MyBar", "<b></b>\n@code { public int Value { get; set; } }")));
    }

    [Fact]
    public void An_edit_recompiles_templates_only_when_an_inherited_property_changes()
    {
        const string code = Own + " class Other { int X() => 1; }";
        var compilation = LazyComponentGeneratorTests.Compilation("App", code);
        var driver = Driver(("Host", "<div><MyBar Value=\"@N()\" /></div>" + Code)).RunGenerators(compilation);

        IncrementalStepRunReason After(string edited) => driver
            .RunGenerators(compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(edited)))
            .GetRunResult().Results.Single().TrackedSteps[TemplateCompiler.ReactivePropsStep].Single().Outputs.Single().Reason;

        Assert.Contains(After(code.Replace("=> 1", "=> 2")), new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged });
        Assert.Equal(IncrementalStepRunReason.Modified, After(code.Replace("NetWasm.UI.Prop<T> Value", "T Value")));
    }

    [Fact]
    public void A_full_name_says_which_component_it_is()
    {
        const string other = "namespace Other { public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; }" + Build + " }";
        const string own = "public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; }" + Build;
        const string kit = "<div><Kit.Bar Value=\"@N()\" /></div>";

        Assert.Contains("() => N()", Compile(kit, new[] { Kit, other }));
        Assert.Contains("() => N()", Compile(kit, new[] { Kit }, own));
        Assert.Contains("() => N()", Compile("@using Bar = global::Kit.Bar\n<div><Bar Value=\"@N()\" /></div>", new[] { Kit, other }));
        Assert.DoesNotContain("() =>", Compile("<div><Other.Bar Value=\"@N()\" /></div>", new[] { Kit, other }));

        // A component of the project named as the library's namespace doesn't stand for it.
        Assert.Contains("() => N()", Compile("@using Kit\n<div><Bar Value=\"@N()\" /></div>", new[] { Kit }, "namespace Mine { public sealed class Kit : NetWasm.UI.Component {" + Build + " }"));
    }

    [Theory]
    [InlineData("public sealed class Bar : NetWasm.UI.Component { public NetWasm.UI.Prop<int> Max { get; set; }" + Build, null)]
    [InlineData("public abstract class Limited<T> : NetWasm.UI.Component { public NetWasm.UI.Prop<T> Max { get; set; } } public sealed class Bar : Limited<int> {" + Build, null)]
    [InlineData("", "@prop int Max = 1\n<b>@Max</b>")]
    public void A_librarys_plain_property_gets_the_value_beside_an_own_component_with_a_prop(string own, string? template)
    {
        var templates = template is null ? [] : new[] { ("Bar", template) };
        string Host(string text) => Compile(text, new[] { Kit }, own, templates);

        // A getter for the int wouldn't compile, which Compile checks.
        Assert.DoesNotContain("() =>", Host("<div><Kit.Bar Max=\"@N()\" /></div>"));
        Assert.DoesNotContain("() =>", Host("@using Meter = Kit.Bar\n<div><Meter Max=\"@N()\" /></div>"));

        // The own component keeps its getter, next to it and by itself, and so does the library's Prop.
        var both = Host("<div><Kit.Bar Max=\"@N()\" /><Bar Max=\"@(N() + 1)\" /></div>");
        Assert.Contains("() => N() + 1", both);
        Assert.Equal(2, both.Split("() =>").Length);
        Assert.Contains("() => N()", Host("<div><Kit.Bar Value=\"@N()\" /></div>"));
    }

    [Fact]
    public void An_alias_named_as_an_own_component_means_the_one_it_names()
    {
        const string own = "namespace Own { public sealed class Bar : NetWasm.UI.Component { public NetWasm.UI.Prop<int> Value { get; set; } public NetWasm.UI.Prop<int> Max { get; set; }" + Build
            + " public sealed class Dial : NetWasm.UI.Component { public NetWasm.UI.Prop<int> Value { get; set; } public int Max { get; set; }" + Build + " }";
        const string other = "namespace Other { public sealed class Meter : NetWasm.UI.Component { public int Value { get; set; }" + Build + " }";
        const string bar = "<div><Bar Value=\"@N()\" /></div>";

        Assert.DoesNotContain("() =>", Compile("@using Bar = Other.Meter\n" + bar, new[] { other }, own));
        Assert.DoesNotContain("() =>", Compile("@using Bar = Kit.Bar\n<div><Bar Max=\"@N()\" /></div>", new[] { Kit }, own));
        Assert.Contains("() => N()", Compile("@using Bar = Own.Dial\n" + bar, new[] { other }, own));
        Assert.Contains("() => N() + 1", Compile("@using Gauge = Own.Dial\n<div><Gauge Value=\"@(N() + 1)\" /></div>", new[] { other }, own));
        Assert.Contains("() => N()", Compile("@using Gauge = Own.Dial\n<div><Gauge Value=\"@(new(() => N()))\" /></div>", new[] { other }, own));
        Assert.DoesNotContain("() =>", Compile("@using Gauge = Own.Dial\n<div><Gauge Max=\"@N()\" /></div>", new[] { other }, own));
    }

    [Fact]
    public void A_global_alias_means_the_component_it_names()
    {
        const string gauge = "<div><Gauge Value=\"@N()\" /></div>";
        const string other = "namespace Other { public sealed class Meter : NetWasm.UI.Component { public int Value { get; set; }" + Build + " }";

        Assert.Contains("() => N()", Compile(gauge, new[] { Kit }, "global using Gauge = Kit.Bar;"));
        Assert.Contains("() => N() > 1", Compile("<div><Lines Busy=\"@(N() > 1)\" /></div>", new[] { Kit }, "global using Lines = Kit.Rows<int>;"));
        Assert.Contains("() => N()", Compile(gauge, new[] { Kit }, "global using Gauge = Mine.Dial; namespace Mine { public sealed class Dial : NetWasm.UI.Component { public NetWasm.UI.Prop<int> Value { get; set; }" + Build + " }"));
        Assert.DoesNotContain("() =>", Compile(gauge, new[] { Kit, other }, "global using Gauge = Other.Meter;"));

        // An alias that settles a shared name says nothing about the other component's full name.
        const string bar = "namespace Other { public sealed class Bar : NetWasm.UI.Component { public int Value { get; set; }" + Build + " }";
        Assert.Contains("() => N()", Compile("<div><Bar Value=\"@N()\" /></div>", new[] { Kit, bar }, "global using Bar = Kit.Bar;"));
        Assert.DoesNotContain("() =>", Compile("<div><Other.Bar Value=\"@N()\" /></div>", new[] { Kit, bar }, "global using Bar = Kit.Bar;"));
    }

    [Fact]
    public void An_unrelated_edit_reads_no_library_again()
    {
        const string code = "class Other { int X() => 1; }";
        var compilation = LazyComponentGeneratorTests.Compilation("App", code, LazyComponentGeneratorTests.Library("Kit", Kit));
        var driver = Driver(("Host", "@using Kit\n<div><Bar Value=\"@N()\" /></div>" + Code)).RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(code.Replace("=> 1", "=> 2"))));

        var steps = driver.GetRunResult().Results.Single().TrackedSteps;
        Assert.Equal(IncrementalStepRunReason.Cached, steps[TemplateCompiler.LibraryReactivePropsStep].Single().Outputs.Single().Reason);
        Assert.Contains(steps[TemplateCompiler.ReactivePropsStep].Single().Outputs.Single().Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged });
    }
}