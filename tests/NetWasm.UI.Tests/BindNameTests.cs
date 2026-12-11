using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@bind-Prop</c> names compared without case, as HTML attribute names are (<c>@bind-open</c> sets <c>Open</c>):
/// rendered through <c>BindNames.nwui</c>, plus generator checks of how a name is resolved and where the properties
/// come from.
/// </summary>
public class BindNameTests : RendererTest
{
    private static Func<FakeDomHost.FakeNode, bool> Has(string cls) =>
        n => n.Attributes.TryGetValue("class", out var v) && v.Split(' ').Contains(cls);

    // ---- rendered ----

    [Fact]
    public void A_lower_case_bind_name_binds_a_library_a_csharp_and_a_template_component()
    {
        var view = new BindNames();
        App.Mount(view, "#app");
        try
        {
            // <Dialog @bind-open="IsOpen">, from NetWasm.UI.Primitives: its trigger opens the parent's signal.
            Fire(Dom.Query("button", Has("open-dialog"))!, new DomEvent("click"));
            Assert.True(view.IsOpen.Value);

            // <ModelEditor @bind-value="Nick">, a C# component of this project.
            var editor = Dom.Query("input", Has("model-editor"))!;
            Assert.Equal("ace", editor.Properties["value"]);
            Fire(editor, "input", "pro");
            Assert.Equal("pro", view.Nick.Value);

            // <DataList @bind-SELECTED="Picked"> with TItem given, and <DataList @bind-selected="Inferred"> inferring it.
            var lists = Dom.QueryAll("ul");
            Assert.Equal("true", lists[0].Children[1].Attributes["aria-selected"]);
            Assert.Equal("true", lists[1].Children[0].Attributes["aria-selected"]);
            Fire(lists[0].Children[0], "click");
            Fire(lists[1].Children[1], "click");
            Assert.Equal(("Ada", "Bo"), (view.Picked.Value, view.Inferred.Value));
        }
        finally
        {
            // The open dialog is a dismiss layer, kept in a static stack until its scope goes: unmount so later tests
            // don't find it there.
            App.Unmount();
        }
    }

    // ---- how a name is resolved ----

    private static string Emit(string markup, string props, string? generics = null)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", markup, "App", "C:\\p\\", genericComponents: generics, componentProps: props);
        Assert.Null(result.Diagnostic?.Message);
        return result.Source!.Replace("\r\n", "\n");
    }

    private static string Assigned(string source, string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(source, @"\n\s+" + name + @"\n#line hidden\n = ") ? name : "";

    [Theory]
    [InlineData("@bind-open", "Open")]      // the one property that matches without case
    [InlineData("@bind-OPEN", "Open")]
    [InlineData("@bind-Open", "Open")]      // as written: unchanged
    public void A_bind_name_sets_the_property_it_matches_without_case(string attribute, string expected)
    {
        var source = Emit($"<div><Dialog {attribute}=\"isOpen\" /></div>", "Dialog.Open|Dialog.DefaultOpen|Other.open");

        Assert.Equal(expected, Assigned(source, expected));
    }

    [Fact]
    public void A_bind_name_stays_as_written_when_the_component_or_a_single_match_is_unknown()
    {
        // A component nothing is known about: as written, so C# reports a property that doesn't exist.
        Assert.Equal("open", Assigned(Emit("<div><Unknown @bind-open=\"isOpen\" /></div>", "Dialog.Open"), "open"));

        // No property matches: as written.
        Assert.Equal("shut", Assigned(Emit("<div><Dialog @bind-shut=\"isOpen\" /></div>", "Dialog.Open"), "shut"));

        // Two properties match without case (Value and VALUE): as written, rather than guess.
        Assert.Equal("value", Assigned(Emit("<div><Box @bind-value=\"name\" /></div>", "Box.Value|Box.VALUE"), "value"));

        // An exact name wins over one that differs only in case.
        Assert.Equal("VALUE", Assigned(Emit("<div><Box @bind-VALUE=\"name\" /></div>", "Box.Value|Box.VALUE"), "VALUE"));
    }

    [Fact]
    public void An_entry_without_a_class_name_is_skipped()
    {
        // "Open" and ".Open" name no component; the well-formed entry still resolves the tag's name.
        var source = Emit("<div><Dialog @bind-open=\"isOpen\" /></div>", "Open|.Open|Dialog.Open");

        Assert.Equal("Open", Assigned(source, "Open"));
    }

    [Fact]
    public void A_qualified_tag_is_looked_up_by_its_class_name()
    {
        var source = Emit("<div><Kit.Dialog @bind-open=\"isOpen\" /></div>", "Dialog.Open");

        Assert.Equal("Open", Assigned(source, "Open"));
    }

    [Fact]
    public void An_inferred_tag_finds_its_inferring_property_without_case()
    {
        var generics = new GenericComponent("Box", new[] { "T" })
        {
            CanInfer = true,
            Props = { ["Value"] = new InferableProp("global::NetWasm.UI.Reactive.Signal<T>", reactive: false) },
        }.Serialize();

        var source = Emit("<div><Box @bind-value=\"count\" /></div>", "Box.Value", generics);

        Assert.Contains("__nwInfer0<__nwT>(global::NetWasm.UI.Reactive.Signal<__nwT> __nwA0)", source);
        Assert.Contains("{ Value = __nwA0 }", source);
    }

    [Fact]
    public void A_template_finds_its_own_properties_without_being_given_them()
    {
        // The template's own @prop and @code properties are added to those it's given, for a tag of itself.
        var source = Emit("@prop string Title;\n<div><Host @bind-title=\"t\" @bind-count=\"c\" /></div>\n@code { public Signal<int> Count { get; set; } = new(0); }", "");

        Assert.Equal(("Title", "Count"), (Assigned(source, "Title"), Assigned(source, "Count")));
    }

    // ---- where the properties come from ----

    [Fact]
    public void A_template_declares_its_prop_and_its_public_settable_code_properties()
    {
        var props = TemplateCompiler.PropertiesOf("C:\\p\\Card.nwui", """
            @prop string Title;
            <div></div>
            @code {
                public Signal<bool> Open { get; set; } = new(false);
                public int Size { get; init; }
                private int count;
                private Signal<int> Helper { get; set; } = new(0);
                int Implicit { get; set; }
                public int ReadOnly { get; } = 1;
                public int Computed => 1;
                public int PrivateSet { get; private set; }
                public static int Shared { get; set; }
                class Nested { public int Inner { get; set; } }
            }
            """);

        // Only what a parent's tag can assign: helpers are left out, so editing one changes nothing other templates use.
        Assert.Equal(new[] { "Card.Open", "Card.Size", "Card.Title" }, props.OrderBy(p => p, StringComparer.Ordinal));
        Assert.Empty(TemplateCompiler.PropertiesOf("C:\\p\\Bad.nwui", "<div>"));
    }

    private static CSharpCompilation Compilation(string code, params MetadataReference[] extra) =>
        CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(code) },
            new MetadataReference[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Component).Assembly.Location),
            }.Concat(extra),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    [Fact]
    public void A_csharp_component_has_its_public_settable_properties_and_those_it_inherits()
    {
        var compilation = Compilation("""
            public abstract class Base : NetWasm.UI.Component { public int Inherited { get; set; } }
            public sealed class Card : Base
            {
                public string Title { get; set; } = "";
                public int Size { get; init; }
                public int ReadOnly => 1;
                public int PrivateSet { get; private set; }
                public static int Shared { get; set; }
                public int this[int i] { get => i; set { } }
                protected override NetWasm.UI.Node Build() => null!;
            }
            public sealed class NotAComponent { public int Value { get; set; } }
            """);

        var card = TemplateCompiler.PropertiesOf(compilation.GetTypeByMetadataName("Card"));

        Assert.Contains("Card.Title", card);
        Assert.Contains("Card.Size", card);        // init counts: a tag sets it in the object initializer
        Assert.Contains("Card.Inherited", card);
        Assert.DoesNotContain("Card.ReadOnly", card);
        Assert.DoesNotContain("Card.PrivateSet", card);
        Assert.DoesNotContain("Card.Shared", card);
        Assert.DoesNotContain("Card.this[]", card);
        Assert.Empty(TemplateCompiler.PropertiesOf(compilation.GetTypeByMetadataName("NotAComponent")));
        Assert.Empty(TemplateCompiler.PropertiesOf(null));
    }

    [Fact]
    public void A_class_of_this_project_gives_its_properties_when_a_tag_can_create_it()
    {
        var compilation = Compilation("""
            namespace Kit
            {
                internal sealed class Card : NetWasm.UI.Component { public string Title { get; set; } = ""; protected override NetWasm.UI.Node Build() => null!; }
                public abstract class Base : NetWasm.UI.Component { public int Size { get; set; } }
                public sealed class Outer : NetWasm.UI.Component
                {
                    protected override NetWasm.UI.Node Build() => null!;
                    public sealed class Inner : NetWasm.UI.Component { public int Deep { get; set; } protected override NetWasm.UI.Node Build() => null!; }
                }
                public struct Point { public int X { get; set; } }
            }
            """);

        // Internal counts; Attributes is inherited from Component.
        Assert.Equal(new[] { "Card.Attributes", "Card.Title" }, TemplateCompiler.ClassPropertiesOf(compilation.GetTypeByMetadataName("Kit.Card")).Split('|').OrderBy(p => p, StringComparer.Ordinal));
        Assert.Empty(TemplateCompiler.ClassPropertiesOf(compilation.GetTypeByMetadataName("Kit.Base")));                 // abstract
        Assert.Empty(TemplateCompiler.ClassPropertiesOf(compilation.GetTypeByMetadataName("Kit.Outer+Inner")));          // nested
        Assert.Empty(TemplateCompiler.ClassPropertiesOf(compilation.GetTypeByMetadataName("Kit.Point")));
        Assert.Empty(TemplateCompiler.ClassPropertiesOf(null));
    }

    // ---- no cost without @bind- ----

    private const string Card = """
        public sealed class Card : NetWasm.UI.Component
        {
            public string Title { get; set; } = "";
            protected override NetWasm.UI.Node Build() => null!;
        }
        """;

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    // Runs the generator over Card and a template, tracking its steps; returns the driver for another run.
    private static (GeneratorDriver Driver, CSharpCompilation Compilation, GeneratorRunResult Result) Run(string template, string card = Card, GeneratorDriver? driver = null)
    {
        var primitives = MetadataReference.CreateFromFile(typeof(NetWasm.UI.Primitives.Dialog).Assembly.Location);
        var compilation = Compilation(card, primitives);
        driver ??= CSharpGeneratorDriver.Create(
            new[] { GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) },
            new AdditionalText[] { new Text("C:\\p\\Host.nwui", template) },
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        return (driver, compilation, driver.GetRunResult().Results.Single());
    }

    private static IncrementalGeneratorRunStep Step(GeneratorRunResult result, string name) => Assert.Single(result.TrackedSteps[name]);

    [Fact]
    public void Without_bind_props_no_template_or_library_is_read_for_properties()
    {
        // Primitives is a library with components and Card a C# component: no property set is built while no template
        // uses @bind-.
        var (driver, _, result) = Run("<div><Card Title=\"Hi\" /><input @bind=\"Name\" /></div>\n@code { public NetWasm.UI.Reactive.Signal<string> Name { get; } = new(\"\"); }");

        Assert.Equal(false, Step(result, TemplateCompiler.BindsPropsStep).Outputs.Single().Value);
        Assert.Equal(string.Empty, Step(result, TemplateCompiler.ComponentPropsStep).Outputs.Single().Value);

        // A new property on Card changes nothing a template compiles from, so no template compiles again.
        var (_, _, next) = Run("<div><Card Title=\"Hi\" /></div>", Card.Replace("public string Title", "public int Size { get; set; }\n    public string Title"), driver);
        Assert.Contains(Step(next, TemplateCompiler.ComponentPropsStep).Outputs.Single().Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged });
    }

    [Fact]
    public void With_bind_props_the_projects_and_the_libraries_properties_are_read()
    {
        var (_, _, result) = Run("<div><Card @bind-title=\"T\" /></div>\n@code { public string T { get; set; } = \"\"; }");

        Assert.Equal(true, Step(result, TemplateCompiler.BindsPropsStep).Outputs.Single().Value);
        var props = ((string)Step(result, TemplateCompiler.ComponentPropsStep).Outputs.Single().Value).Split('|');
        Assert.Contains("Card.Title", props);
        Assert.Contains("Dialog.Open", props);
        Assert.Contains("Host.T", props);
    }

    [Fact]
    public void With_bind_props_an_unrelated_edit_reads_nothing_again()
    {
        var primitives = MetadataReference.CreateFromFile(typeof(NetWasm.UI.Primitives.Dialog).Assembly.Location);
        var other = CSharpSyntaxTree.ParseText("public static class Helpers { public static int Twice(int x) => x * 2; }");
        var compilation = Compilation(Card, primitives).AddSyntaxTrees(other);
        const string host = "<div><Card @bind-title=\"T\" /></div>\n@code { public string T { get; set; } = \"\"; private int count; }";
        var template = new Text("C:\\p\\Host.nwui", host);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) },
            new AdditionalText[] { template },
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        var first = Props(driver);
        Assert.Contains("Card.Title", first);
        Assert.Contains("Dialog.Open", first);

        // An edit to an unrelated C# file: the references are the same, so no library is read, and every class gives the
        // same properties, so the set isn't built again (Cached, not merely Unchanged) and no template compiles again.
        compilation = compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText("public static class Helpers { public static int Thrice(int x) => x * 3; }"));
        driver = driver.RunGenerators(compilation);
        Kept(driver, TemplateCompiler.LibraryPropsStep);
        Kept(driver, TemplateCompiler.ComponentPropsStep);

        // A private helper in a template's @code isn't something a parent sets: the set is kept.
        driver = driver.ReplaceAdditionalText(template, new Text("C:\\p\\Host.nwui", host.Replace("private int count;", "private int Total { get; set; }")));
        driver = driver.RunGenerators(compilation);
        Kept(driver, TemplateCompiler.LibraryPropsStep);
        Kept(driver, TemplateCompiler.ComponentPropsStep);

        // A new property on Card is found, still without reading the libraries again.
        var card = compilation.SyntaxTrees.First();
        compilation = compilation.ReplaceSyntaxTree(card, CSharpSyntaxTree.ParseText(Card.Replace("public string Title", "public int Size { get; set; }\n    public string Title")));
        driver = driver.RunGenerators(compilation);
        Kept(driver, TemplateCompiler.LibraryPropsStep);
        Assert.Contains("Card.Size", Props(driver));

        static string[] Props(GeneratorDriver d) =>
            ((string)Step(d.GetRunResult().Results.Single(), TemplateCompiler.ComponentPropsStep).Outputs.Single().Value).Split('|');

        static void Kept(GeneratorDriver d, string step) =>
            Assert.Equal(IncrementalStepRunReason.Cached, Step(d.GetRunResult().Results.Single(), step).Outputs.Single().Reason);
    }

    [Fact]
    public void A_referenced_library_gives_its_public_components_properties()
    {
        var primitives = MetadataReference.CreateFromFile(typeof(NetWasm.UI.Primitives.Dialog).Assembly.Location);
        var withLibrary = TemplateCompiler.LibraryPropertiesOf(Compilation("class C { }", primitives), default).Split('|');

        Assert.Contains("Dialog.Open", withLibrary);
        Assert.Contains("DialogContent.CloseOnBackdrop", withLibrary);

        // An assembly that doesn't use NetWasm.UI adds nothing; NetWasm.UI's own components are there either way.
        var without = TemplateCompiler.LibraryPropertiesOf(Compilation("class C { }"), default).Split('|');
        Assert.DoesNotContain("Dialog.Open", without);
        Assert.DoesNotContain(without, p => p.StartsWith("Object.", StringComparison.Ordinal));
    }
}
