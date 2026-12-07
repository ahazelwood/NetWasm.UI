using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Component contracts: declared events (<c>@event</c>, and <c>On…</c> delegate properties of C# components), the
/// NWUI004 warning, and required props. Rendered through the components generated from Templates/*.nwui, plus
/// generator checks.
/// </summary>
public partial class TemplateTests
{
    private static Func<FakeDomHost.FakeNode, bool> HasClass(string cls) =>
        n => n.Attributes.GetValueOrDefault("class")?.Split(' ').Contains(cls) == true;

    // Generated code without '#line' directives and whitespace, for checks that span a mapped piece of user code.
    private static string Compact(string code) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(code, "^#line.*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline),
            "\\s+",
            string.Empty);

    // ---- declared events ----

    [Fact]
    public void On_handlers_for_declared_events_set_the_event_properties()
    {
        var host = new PickerHost();
        App.Mount(host, "#app");
        var first = Dom.Query("div", HasClass("p"))!;

        Fire(first.Children[0], "click");
        Assert.Equal("a", host.Picked.Value);

        // '@onCleared' matches the declared 'Cleared' without regard to case.
        Fire(first.Children[1], "click");
        Assert.Null(host.Picked.Value);

        // An undeclared DOM event still goes to Attributes: the click listener on the root.
        Fire(first, "click");
        Assert.Equal(1, host.Clicks.Value);

        // Setting the property directly works as before.
        var second = Dom.Query("div", n => n.Attributes.GetValueOrDefault("id") == "second")!;
        Fire(second.Children[0], "click");
        Assert.Equal("aa", host.Picked.Value);
    }

    [Fact]
    public void Event_declarations_emit_nullable_on_properties()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Ev.nwui", "@event Action<int> Pick;\n@event Action? Dismissed;\n<div></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Action<int>?", result.Source);
        Assert.Contains("OnPick", result.Source);
        Assert.Contains("OnDismissed", result.Source);
        Assert.DoesNotContain("Action??", result.Source);
    }

    [Theory]
    [InlineData("@event Action OnPick;\n<div></div>", "without 'On'")]
    [InlineData("@event Action pick;\n<div></div>", "capital letter")]
    [InlineData("@event Action Pick;\n@event Action Pick;\n<div></div>", "more than once")]
    [InlineData("@event Action Pick = null;\n<div></div>", "cannot have a value")]
    [InlineData("@event Action Click;\n<div></div>", "'Click' is a DOM event")]
    [InlineData("@event Action<string> KeyDown;\n<div></div>", "'KeyDown' is a DOM event")]
    public void Event_declaration_errors(string template, string message)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Fact]
    public void Undeclared_non_dom_events_on_known_components_are_warned_about()
    {
        const string template = "<div>\n  <Picker @onpik=\"Go\" @onclick=\"Go\" @onPick=\"Go\" />\n  <Other @onpik=\"Go\" />\n</div>";
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", template, "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.Null(result.Diagnostic?.Message);
        var warning = Assert.Single(result.Warnings);   // not for 'click' (a DOM event), 'Pick' (declared) or unknown <Other>
        Assert.Equal("NWUI004", warning.Id);
        Assert.Contains("<Picker> declares no event 'pik'", warning.Message);
        Assert.Equal(1, warning.Lines.Start.Line);
        Assert.Equal(10, warning.Lines.Start.Character);
    }

    [Fact]
    public void Modifiers_on_a_declared_event_are_an_error()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><Picker @onpick:stopPropagation @onpick=\"Go\" /></div>", "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.Contains("event modifiers apply to DOM events", result.Diagnostic!.Message);
    }

    // Runs the generator over C# sources and templates; returns the generated source of Host.nwui.
    private static string GenerateHost(string components, string host, out IReadOnlyList<Diagnostic> genDiagnostics, out IReadOnlyList<Diagnostic> errors, params (string Name, string Text)[] templates)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(components) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var texts = new List<AdditionalText> { new InMemoryText("C:\\p\\Host.nwui", host) };
        foreach (var (name, text) in templates)
        {
            texts.Add(new InMemoryText("C:\\p\\" + name, text));
        }

        var run = CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, texts)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        genDiagnostics = diagnostics;
        errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        return run.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString();
    }

    [Fact]
    public void Generator_routes_events_of_csharp_components_and_reports_warnings()
    {
        const string components = """
            public sealed class Chooser : NetWasm.UI.Component
            {
                public System.Action<int>? OnChoose { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
            }
            """;
        const string host = "<div>\n  <Chooser @onchoose=\"n => Last = n\" />\n  <Picked @onpik=\"() => Last = 0\" />\n</div>\n@code { public int Last; }";

        var source = GenerateHost(components, host, out var genDiagnostics, out var errors, ("Picked.nwui", "@using System\n@event Action Pick;\n<b>x</b>"));

        var warning = Assert.Single(genDiagnostics);
        Assert.Equal("NWUI004", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(2, warning.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Empty(errors);
        Assert.Contains("OnChoose", source);
        Assert.DoesNotContain("\"choose\"", source);   // not a DOM listener
    }

    [Fact]
    public void An_on_property_named_after_a_dom_event_leaves_the_dom_listener_as_it_was()
    {
        // OnClick lower-cases to the DOM event 'click', so '@onclick' on the tag stays a DOM listener: modifiers work,
        // the handler can take the DomEvent, and it doesn't replace the component's own property.
        const string components = """
            public sealed class Clearable : NetWasm.UI.Component
            {
                public System.Action? OnClick { get; set; }
                public System.Action<string>? OnKeyDown { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
            }
            """;
        const string host = "<div>\n  <Clearable @onclick=\"Clear\" @onclick:preventDefault @onKeyDown=\"Clear\" />\n</div>\n@code { void Clear(NetWasm.UI.DomEvent e) { } }";

        var source = GenerateHost(components, host, out var genDiagnostics, out var errors);

        Assert.Empty(genDiagnostics);
        Assert.Empty(errors);
        Assert.Contains("\"click\"", source);
        Assert.Contains("\"keydown\"", source);
        Assert.DoesNotContain("OnClick", source);
        Assert.DoesNotContain("OnKeyDown", source);
    }

    [Fact]
    public void On_properties_the_parent_cannot_set_are_not_events()
    {
        // Get-only, private set, protected init and expression-bodied: setting them would be CS0200/CS0272, so
        // '@on…' stays a DOM listener (and, as the component declares no such event, warns).
        const string components = """
            public sealed class Menu : NetWasm.UI.Component
            {
                public System.Action? OnChosen { get; }
                public System.Action? OnPicked { get; private set; }
                public System.Action? OnOpened { get; protected init; }
                public System.Action? OnShut => null;
                public System.Action? OnDone { get; init; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("m");
            }
            """;
        const string host = "<div>\n  <Menu @onchosen=\"Go\" @onpicked=\"Go\" @onopened=\"Go\" @onshut=\"Go\" @ondone=\"Go\" />\n</div>\n@code { void Go() { } }";

        var source = GenerateHost(components, host, out var genDiagnostics, out var errors);

        Assert.Empty(errors);
        Assert.Equal(4, genDiagnostics.Count(d => d.Id == "NWUI004"));
        Assert.Contains("OnDone", source);   // an accessible init counts
        Assert.DoesNotContain("OnChosen", source);
        Assert.DoesNotContain("OnPicked", source);
        Assert.DoesNotContain("OnOpened", source);
        Assert.DoesNotContain("OnShut", source);
    }

    [Fact]
    public void On_properties_in_a_template_code_block_are_events()
    {
        // The generator's C# scan doesn't see '@code', so the template's own text is read for them.
        const string chooser = "@using System\n<b>c</b>\n@code {\n    public Action<int>? OnChoose { get; set; }\n    public Action? OnClick { get; set; }\n}";
        const string host = "<div>\n  <Chooser @onchoose=\"n => Last = n\" />\n</div>\n@code { public int Last; }";

        var source = GenerateHost(string.Empty, host, out var genDiagnostics, out var errors, ("Chooser.nwui", chooser));

        Assert.Empty(genDiagnostics);   // no NWUI004 for 'choose'
        Assert.Empty(errors);
        Assert.Contains("OnChoose", source);
        Assert.DoesNotContain("\"choose\"", source);
    }

    // ---- declared events: edge cases ----

    // Runs the generator over C# sources and templates with the given options; returns the output compilation's
    // diagnostics (all severities) and the generator's own.
    private static (IReadOnlyList<Diagnostic> Generator, IReadOnlyList<Diagnostic> Compiler, Compilation Output) Generate(string components, CSharpCompilationOptions? options, params (string Name, string Text)[] templates)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(components) },
            References(),
            options ?? new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var texts = templates.Select(t => (AdditionalText)new InMemoryText("C:\\p\\" + t.Name, t.Text)).ToList();
        CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, texts)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return (diagnostics, output.GetDiagnostics().ToList(), output);
    }

    [Theory]
    [InlineData("@onpick")]
    [InlineData("@onPick")]
    [InlineData("@onPICK")]
    [InlineData("@onpICk")]
    public void A_declared_event_matches_in_any_case(string attribute)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", $"<div><Picker {attribute}=\"Go\" /></div>", "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Empty(result.Warnings);
        Assert.Contains("OnPick=Go", Compact(result.Source!));
        Assert.DoesNotContain("On(\"", result.Source);
    }

    [Theory]
    [InlineData("@onclick", "click")]
    [InlineData("@onClick", "click")]
    [InlineData("@onCLICK", "click")]
    [InlineData("@onDblClick", "dblclick")]
    [InlineData("@onSelectStart", "selectstart")]
    [InlineData("@onslotChange", "slotchange")]
    [InlineData("@onSearch", "search")]
    [InlineData("@oncommand", "command")]
    [InlineData("@onCommand", "command")]
    [InlineData("@onContextLost", "contextlost")]
    [InlineData("@onscrollsnapchange", "scrollsnapchange")]
    public void Dom_event_names_in_any_case_stay_dom_listeners_on_a_component_with_a_matching_property(string attribute, string dom)
    {
        // Every property is named after a DOM event in some casing, so none is a component event.
        const string components = """
            public sealed class Clearable : NetWasm.UI.Component
            {
                public System.Action? OnClick { get; set; }
                public System.Action? OnDblClick { get; set; }
                public System.Action? OnDBLCLICK { get; set; }
                public System.Action? OnSelectStart { get; set; }
                public System.Action? OnSlotchange { get; set; }
                public System.Action? OnSearch { get; set; }
                public System.Action? OnCommand { get; set; }
                public System.Action? OnContextLost { get; set; }
                public System.Action? OnScrollSnapChange { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
            }
            """;
        var host = $"<div>\n  <Clearable {attribute}=\"Clear\" {attribute}:preventDefault />\n</div>\n@code {{ void Clear(NetWasm.UI.DomEvent e) {{ }} }}";

        var source = GenerateHost(components, host, out var genDiagnostics, out var errors);

        Assert.Empty(genDiagnostics);
        Assert.Empty(errors);
        Assert.Contains($"On(\"{dom}\"", source);
        Assert.DoesNotContain("OnClick", source);
        Assert.DoesNotContain("OnDblClick", source);
        Assert.DoesNotContain("OnSelectStart", source);
        Assert.DoesNotContain("OnSlotchange", source);
        Assert.DoesNotContain("OnSearch", source);
        Assert.DoesNotContain("OnCommand", source);
        Assert.DoesNotContain("OnContextLost", source);
        Assert.DoesNotContain("OnScrollSnapChange", source);
    }

    [Theory]
    [InlineData("CLICK")]
    [InlineData("DblClick")]
    [InlineData("Dblclick")]
    [InlineData("Search")]
    [InlineData("SelectStart")]
    [InlineData("SlotChange")]
    [InlineData("BeforeMatch")]
    [InlineData("CueChange")]
    [InlineData("SecurityPolicyViolation")]
    [InlineData("Command")]
    [InlineData("ContextRestored")]
    [InlineData("PointerRawUpdate")]
    [InlineData("ScrollSnapChanging")]
    [InlineData("Select")]
    [InlineData("Change")]
    public void An_event_named_after_a_dom_event_in_any_case_is_an_error_at_its_name(string name)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", $"@using System\n@event Action<int> {name};\n<div></div>", "App", "C:\\p\\");

        var d = result.Diagnostic!;
        Assert.Equal("NWUI001", d.Id);
        Assert.Contains($"'{name}' is a DOM event", d.Message);
        Assert.Equal(1, d.Lines.Start.Line);
        Assert.Equal(19, d.Lines.Start.Character);
        Assert.Equal(19 + name.Length, d.Lines.End.Character);
    }

    [Theory]
    [InlineData("On")]
    [InlineData("Onx")]
    [InlineData("Click2")]
    [InlineData("Clicked")]
    [InlineData("Ñame")]
    public void Names_that_only_resemble_dom_events_are_events(string name)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Ev.nwui", $"@using System\n@event Action {name};\n<div></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("On" + name, result.Source);
    }

    [Fact]
    public void Events_of_every_delegate_shape_compile_and_bind()
    {
        const string components = "public delegate void Chosen(int n, string why);";
        const string shapes = "@using System\n@using System.Threading.Tasks\n@event Action Done;\n@event Action<int, string> Pair;\n@event Func<int, Task> Save;\n@event Func<bool>? Can;\n@event Chosen Choose;\n@event System.Action<System.Collections.Generic.List<int>> Many;\n<b>s</b>";
        const string host = "@using System.Threading.Tasks\n<div>\n  <Shapes @ondone=\"() => N++\" @onpair=\"(n, s) => N = n\" @onsave=\"async n => { await Task.Yield(); N = n; }\" @oncan=\"() => true\" @onchoose=\"(n, why) => N = n\" @onmany=\"l => N = l.Count\" />\n</div>\n@code { public int N; }";

        var (gen, compiler, _) = Generate(components, null, ("Host.nwui", host), ("Shapes.nwui", shapes));

        Assert.Empty(gen);
        Assert.DoesNotContain(compiler, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void A_generic_component_declares_events_of_its_type_parameter()
    {
        const string list = "@using System\n@typeparam TItem\n@event Action<TItem> Choose;\n<ul></ul>";
        const string host = "<div>\n  <ItemList TItem=\"int\" @onchoose=\"n => Last = n + 1\" />\n</div>\n@code { public int Last; }";

        var (gen, compiler, _) = Generate(string.Empty, null, ("Host.nwui", host), ("ItemList.nwui", list));

        Assert.Empty(gen);
        Assert.DoesNotContain(compiler, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Component_events_bind_on_a_component_nested_in_another_components_slot()
    {
        const string card = "<section>@ChildContent</section>\n@prop NetWasm.UI.Slot? ChildContent;";
        const string picked = "@using System\n@event Action<int> Pick;\n<b>p</b>";
        const string host = "<div>\n  <Card>\n    <Picked @onpick=\"n => Last = n\" />\n  </Card>\n</div>\n@code { public int Last; }";

        var (gen, compiler, output) = Generate(string.Empty, null, ("Host.nwui", host), ("Card.nwui", card), ("Picked.nwui", picked));

        Assert.Empty(gen);
        Assert.DoesNotContain(compiler, d => d.Severity == DiagnosticSeverity.Error);
        var source = output.SyntaxTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("OnPick=n=>Last=n", Compact(source));
    }

    [Theory]
    [InlineData("public System.Action? OnChoose { get; set; }", true)]
    [InlineData("public System.Action<int> OnChoose { get; set; } = _ => { };", true)]
    [InlineData("public System.Func<System.Threading.Tasks.Task>? OnChoose { get; set; }", true)]
    [InlineData("public global::System.Action? OnChoose { get; set; }", true)]
    [InlineData("public System.Action? OnChoose { get; internal set; }", true)]
    [InlineData("public System.Action? OnChoose { get; protected internal set; }", true)]
    [InlineData("public required System.Action OnChoose { get; init; }", true)]
    [InlineData("public System.Action? OnChoose { get => null; set { } }", true)]
    [InlineData("public virtual System.Action? OnChoose { get; set; }", true)]
    [InlineData("public System.Action? OnChoose { get; private protected set; }", false)]
    [InlineData("public static System.Action? OnChoose { get; set; }", false)]
    [InlineData("internal System.Action? OnChoose { get; set; }", false)]
    [InlineData("public System.Action? OnChoose;", false)]
    [InlineData("public event System.Action? OnChoose;", false)]
    [InlineData("public Chosen? OnChoose { get; set; }", false)]
    [InlineData("public System.EventHandler? OnChoose { get; set; }", false)]
    [InlineData("public System.Action? this[int i] { get => null; set { } }", false)]
    [InlineData("System.Action? IChooser.OnChoose { get; set; }", false)]
    [InlineData("public System.Action? Onchoose { get; set; }", false)]
    public void Which_csharp_on_properties_are_events(string member, bool isEvent)
    {
        var components = "public delegate void Chosen();\npublic interface IChooser { System.Action? OnChoose { get; set; } }\n" +
            "public sealed class Chooser : NetWasm.UI.Component" + (member.Contains("IChooser", StringComparison.Ordinal) ? ", IChooser" : string.Empty) +
            "\n{\n    " + member + "\n    protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\");\n}";
        const string host = "<div>\n  <Chooser @onchoose=\"Go\" />\n</div>\n@code { void Go() { } }";

        var source = GenerateHost(components, host, out var genDiagnostics, out _);

        Assert.Empty(genDiagnostics);   // a class with no events isn't a known component, so no NWUI004 either
        Assert.Equal(isEvent, Compact(source).Contains("OnChoose=Go", StringComparison.Ordinal));
        Assert.Equal(!isEvent, source.Contains("\"choose\"", StringComparison.Ordinal));
    }

    [Fact]
    public void On_properties_of_a_partial_component_split_across_declarations_are_events()
    {
        const string components = """
            public sealed partial class Chooser : NetWasm.UI.Component
            {
                public System.Action<int>? OnChoose { get; set; }
            }

            public sealed partial class Chooser
            {
                public System.Action? OnCancelled { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
            }
            """;
        const string host = "<div>\n  <Chooser @onchoose=\"n => Last = n\" @oncancelled=\"() => Last = 0\" />\n</div>\n@code { public int Last; }";

        var source = GenerateHost(components, host, out var genDiagnostics, out var errors);

        Assert.Empty(genDiagnostics);
        Assert.Empty(errors);
        Assert.Contains("OnChoose", source);
        Assert.Contains("OnCancelled", source);
    }

    [Fact]
    public void On_properties_inherited_from_a_base_class_are_events()
    {
        const string components = """
            public abstract class ChooserBase : NetWasm.UI.Component
            {
                public System.Action<int>? OnChoose { get; set; }
            }

            public sealed class Chooser : ChooserBase
            {
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
            }

            public class Picker : ChooserBase
            {
                public System.Action? OnPicked { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("p");
            }

            public sealed class SubPicker : Picker
            {
            }

            public abstract class TypedBase<T> : NetWasm.UI.Component
            {
                public System.Action<T>? OnChooseItem { get; set; }
            }

            public sealed class Typed : TypedBase<int>
            {
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("t");
            }
            """;
        const string host = "<div>\n  <Chooser @onchoose=\"n => Last = n\" />\n  <Picker @onchoose=\"n => Last = n\" />\n  <SubPicker @onchoose=\"n => Last = n\" @onpicked=\"() => Last = 0\" />\n  <Typed @onchooseitem=\"n => Last = n\" />\n</div>\n@code { public int Last; }";

        var source = GenerateHost(components, host, out var genDiagnostics, out var errors);

        // Picker has an event of its own, so without its base class's it would also warn NWUI004 for 'choose'.
        Assert.Empty(genDiagnostics);
        Assert.Empty(errors);
        Assert.DoesNotContain("On(\"", source);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(Compact(source), "OnChoose=n=>Last=n").Count);
        Assert.Contains("OnPicked", source);
        Assert.Contains("OnChooseItem", source);
    }

    [Fact]
    public void Cyclic_or_unknown_base_classes_do_not_stop_the_generator()
    {
        // Broken C# the user is in the middle of writing: the inherited-event scan must end and report nothing itself.
        const string components = """
            public class A : B { public System.Action? OnA { get; set; } }
            public class B : A { public System.Action? OnB { get; set; } }
            public class C : Missing { public System.Action? OnC { get; set; } }
            """;
        const string host = "<div>\n  <C @onc=\"() => { }\" />\n</div>";

        var source = GenerateHost(components, host, out var genDiagnostics, out _);

        Assert.Empty(genDiagnostics);
        Assert.Contains("OnC", source);
    }

    [Fact]
    public void Only_settable_public_on_properties_of_a_code_block_are_events()
    {
        const string chooser = """
            @using System
            <b>c</b>
            @code {
                public Action<int>? OnChoose { get; set; }
                public Action? OnPicked { get; private set; }
                public static Action? OnShared { get; set; }
                public Action? OnField;
                private Action? OnHidden { get; set; }
                public void OnMethod() { }
                public class Inner { public Action? OnInner { get; set; } }
            }
            """;
        const string host = "<div>\n  <Chooser @onchoose=\"n => Last = n\" @onpicked=\"Go\" @onshared=\"Go\" @onfield=\"Go\" @onhidden=\"Go\" @onmethod=\"Go\" @oninner=\"Go\" />\n</div>\n@code { public int Last; void Go() { } }";

        var source = GenerateHost(string.Empty, host, out var genDiagnostics, out var errors, ("Chooser.nwui", chooser));

        Assert.Empty(errors);
        Assert.Contains("OnChoose", source);
        Assert.Equal(6, genDiagnostics.Count(d => d.Id == "NWUI004"));   // the other six stay DOM listeners
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(source, "On\\(\"on|On\\(\"").Count);
    }

    [Fact]
    public void An_event_that_clashes_with_a_prop_or_a_code_property_is_a_mapped_compiler_error()
    {
        const string clash = "@using System\n@prop int OnPick;\n@event Action Pick;\n<b>c</b>";
        const string clashCode = "@using System\n@event Action Pick;\n<b>c</b>\n@code {\n    public Action? OnPick { get; set; }\n}";

        var (_, compiler, _) = Generate(string.Empty, null, ("Clash.nwui", clash), ("ClashCode.nwui", clashCode));

        var errors = compiler.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal("CS0102", e.Id));   // the type already contains a definition for 'OnPick'
        Assert.All(errors, e => Assert.True(e.Location.GetMappedLineSpan().HasMappedPath));
        Assert.Contains(errors, e => e.Location.GetMappedLineSpan().Path == "C:\\p\\Clash.nwui");
        Assert.Contains(errors, e => e.Location.GetMappedLineSpan().Path == "C:\\p\\ClashCode.nwui");
    }

    [Theory]
    [InlineData("@onpick:preventDefault", "event modifiers apply to DOM events")]
    [InlineData("@onPick:stopPropagation=\"false\"", "event modifiers apply to DOM events")]
    [InlineData("@onpick:capture", "event modifiers apply to DOM events")]
    public void Modifiers_on_a_declared_event_are_an_error_at_the_attribute(string modifier, string message)
    {
        var template = $"<div>\n  <Picker @onpick=\"Go\" {modifier} />\n</div>";
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", template, "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        var d = result.Diagnostic!;
        Assert.Equal("NWUI003", d.Id);
        Assert.Contains(message, d.Message);
        Assert.Equal(1, d.Lines.Start.Line);
        Assert.Equal(template.Split('\n')[1].IndexOf(modifier.Split('=')[0], StringComparison.Ordinal), d.Lines.Start.Character);
    }

    [Fact]
    public void A_declared_event_without_a_handler_is_an_error()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><Picker @onpick /></div>", "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.Contains("needs a handler", result.Diagnostic!.Message);
    }

    [Fact]
    public void Two_handlers_for_one_declared_event_are_a_mapped_compiler_error()
    {
        const string picked = "@using System\n@event Action Pick;\n<b>p</b>";
        const string host = "<div>\n  <Picked @onpick=\"Go\" @onPick=\"Go\" />\n</div>\n@code { void Go() { } }";

        var (_, compiler, _) = Generate(string.Empty, null, ("Host.nwui", host), ("Picked.nwui", picked));

        var error = Assert.Single(compiler, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS1912", error.Id);   // duplicate initialization of member 'OnPick'
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\Host.nwui", mapped.Path);
        Assert.Equal((1, 23), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
    }

    [Fact]
    public void A_handler_of_the_wrong_shape_for_a_declared_event_maps_to_the_handler()
    {
        const string picked = "@using System\n@event Action<string> Pick;\n<b>p</b>";
        const string host = "<div>\n  <Picked @onpick=\"(int n) => Last = n\" />\n</div>\n@code { public int Last; }";

        var (_, compiler, _) = Generate(string.Empty, null, ("Host.nwui", host), ("Picked.nwui", picked));

        var errors = compiler.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.Equal("C:\\p\\Host.nwui", e.Location.GetMappedLineSpan().Path));
        Assert.All(errors, e => Assert.Equal(1, e.Location.GetMappedLineSpan().StartLinePosition.Line));
    }

    [Fact]
    public void An_unknown_event_type_maps_to_the_type_in_the_declaration()
    {
        var (_, compiler, _) = Generate(string.Empty, null, ("Typed.nwui", "<b>t</b>\n@event Nope<int> Pick;\n"));

        var error = Assert.Single(compiler, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS0246", error.Id);
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\Typed.nwui", mapped.Path);
        Assert.Equal((1, 7), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
    }

    [Theory]
    [InlineData("<Nope />", 0, 1)]
    [InlineData("<div>\n<Nope />\n</div>", 1, 1)]
    [InlineData("<div>\n        <Nope></Nope>\n</div>", 1, 9)]
    [InlineData("<div>\n  <Lib.Nope />\n</div>", 1, 3)]
    public void An_unknown_component_maps_to_its_tag(string template, int line, int column)
    {
        var (_, compiler, _) = Generate(string.Empty, null, ("User.nwui", template));

        var error = Assert.Single(compiler, d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(error.Id is "CS0246" or "CS0234", error.Id);
        var mapped = error.Location.GetMappedLineSpan();
        Assert.Equal("C:\\p\\User.nwui", mapped.Path);
        Assert.Equal((line, column), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
    }

    [Fact]
    public void Undeclared_events_can_be_made_errors_with_warnings_as_errors()
    {
        const string picked = "@using System\n@event Action Pick;\n<b>p</b>";
        const string host = "<div>\n  <Picked @onpik=\"Go\" />\n</div>\n@code { void Go() { } }";
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic> { ["NWUI004"] = ReportDiagnostic.Error });

        var (gen, _, _) = Generate(string.Empty, options, ("Host.nwui", host), ("Picked.nwui", picked));

        var d = Assert.Single(gen);
        Assert.Equal("NWUI004", d.Id);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal("C:\\p\\Host.nwui", d.Location.GetLineSpan().Path);
        Assert.Equal((1, 10), (d.Location.GetLineSpan().StartLinePosition.Line, d.Location.GetLineSpan().StartLinePosition.Character));
    }

    [Theory]
    [InlineData("@on-pick")]
    [InlineData("@onmy-event")]
    [InlineData("@onsl-change")]
    public void Custom_dom_events_that_cannot_be_component_events_are_not_warned_about(string attribute)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", $"<div><Picker {attribute}=\"Go\" /></div>", "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Empty(result.Warnings);
        Assert.Contains("On(\"" + attribute.Substring(3) + "\"", result.Source);
    }

    // Template text that is unfinished, hostile or odd: the generator reports a diagnostic or compiles it, and never
    // throws (an exception would become a CS8785 warning and drop every template's output).
    [Theory]
    [InlineData("@event")]
    [InlineData("@event ")]
    [InlineData("@event Action")]
    [InlineData("@event Action Pick")]
    [InlineData("@event Action Pick\n")]
    [InlineData("@event Action<int Pick;")]
    [InlineData("@event Action Pick = ;")]
    [InlineData("@event Action @Pick;")]
    [InlineData("@event Action Pick\";")]
    [InlineData("@event Action Pick*/ class X {} /*;")]
    [InlineData("@event Action Pick; } class Y { ;")]
    [InlineData("@event Action Pi\u0301ck;")]
    [InlineData("@event Action _;")]
    [InlineData("@event Action 9Pick;")]
    [InlineData("@event \"Action\" Pick;")]
    [InlineData("<div><Picker @on=\"Go\" /></div>")]
    [InlineData("<div><Picker @on:preventDefault /></div>")]
    [InlineData("<div><Picker @on\"pick=\"Go\" /></div>")]
    [InlineData("<div><Picker @onpick\\u0022=\"Go\" /></div>")]
    [InlineData("<div><Picker @onpick=\"Go\"")]
    [InlineData("<div><Picker @onpick=\"Go /></div>")]
    [InlineData("<div><Picker @onpick:=\"Go\" /></div>")]
    [InlineData("<div><Picker @onpick::preventDefault /></div>")]
    [InlineData("<div><Picker @onpick:preventDefault:stopPropagation /></div>")]
    public void Malformed_event_text_gives_a_diagnostic_and_never_throws(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", template, "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.True(result.Diagnostic is not null || result.Source is not null);
        if (result.Source is not null)
        {
            // Anything compiled stays well-formed C#: the template text can't break out of where it is placed.
            var tree = CSharpSyntaxTree.ParseText(result.Source);
            foreach (var d in tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                Assert.True(d.Location.GetMappedLineSpan().HasMappedPath, $"unmapped syntax error {d} in\n{result.Source}");
            }
        }
    }

    [Fact]
    public void Very_long_event_names_compile_quickly()
    {
        var name = "P" + new string('a', 200_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var declared = TemplateCompiler.Compile("C:\\p\\Long.nwui", $"@using System\n@event Action {name};\n<div></div>", "App", "C:\\p\\");
        var used = TemplateCompiler.Compile("C:\\p\\Host.nwui", $"<div><Long @on{name}=\"Go\" @on{name}x=\"Go\" /></div>", "App", "C:\\p\\", componentEvents: "Long.|Long." + name);

        Assert.Null(declared.Diagnostic?.Message);
        Assert.Null(used.Diagnostic?.Message);
        Assert.Single(used.Warnings);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public void Component_events_never_reach_the_dom_listener_code_as_text()
    {
        // The property set for a declared event comes from the declaration, not from the attribute: the name written
        // in the template only selects it.
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><Picker @onPICK=\"Go\" /></div>", "App", "C:\\p\\", componentEvents: "Picker.|Picker.Pick");

        Assert.Contains("OnPick", result.Source);
        Assert.DoesNotContain("OnPICK", result.Source);
    }

    // ---- required props ----

    [Fact]
    public void Required_props_are_set_by_the_parent()
    {
        var host = new TitledHost();
        App.Mount(host, "#app");
        Assert.Equal("<h2 class=\"level-2\">Ada</h2>", Dom.Query("h2")!.ToHtml());

        host.Name.Value = "Bo";
        Assert.Equal("<h2 class=\"level-2\">Bo</h2>", Dom.Query("h2")!.ToHtml());
    }

    [Fact]
    public void A_tag_that_leaves_out_a_required_prop_does_not_compile()
    {
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Titled.nwui", "<h2>@Title</h2>\n@prop required string Title;\n@prop int Level;\n"),
                new InMemoryText("C:\\p\\User.nwui", "<div>\n  <Titled Level=\"@(1)\" />\n</div>\n"),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var error = Assert.Single(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS9035", error.Id);   // Required member 'Titled.Title' must be set
        Assert.Contains("Title", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

        // The error points at the tag name in User.nwui: line 2 (0-based 1), after "  <".
        var mapped = error.Location.GetMappedLineSpan();
        Assert.True(mapped.HasMappedPath, "the error should map back to the template");
        Assert.Equal("C:\\p\\User.nwui", mapped.Path);
        Assert.Equal(1, mapped.StartLinePosition.Line);
        Assert.Equal(3, mapped.StartLinePosition.Character);
    }

    [Fact]
    public void A_required_prop_cannot_have_a_default()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@prop required string Title = \"x\";\n", "App", "C:\\p\\");

        Assert.Contains("cannot have a default", result.Diagnostic!.Message);
    }
}
