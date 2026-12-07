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
        var result = TemplateCompiler.Compile("C:\\p\\Ev.nwui", "@event Action<int> Pick;\n@event Action? Close;\n<div></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Action<int>?", result.Source);
        Assert.Contains("OnPick", result.Source);
        Assert.Contains("OnClose", result.Source);
        Assert.DoesNotContain("Action??", result.Source);
    }

    [Theory]
    [InlineData("@event Action OnPick;\n<div></div>", "without 'On'")]
    [InlineData("@event Action pick;\n<div></div>", "capital letter")]
    [InlineData("@event Action Pick;\n@event Action Pick;\n<div></div>", "more than once")]
    [InlineData("@event Action Pick = null;\n<div></div>", "cannot have a value")]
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

    [Fact]
    public void Generator_routes_events_of_csharp_components_and_reports_warnings()
    {
        const string components = """
            public sealed class Chooser : NetWasm.UI.Component
            {
                public System.Action<int>? OnChoose { get; set; }
                public System.Action? OnClick { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
            }
            """;
        const string host = "<div>\n  <Chooser @onchoose=\"n => Last = n\" @onclick=\"() => Last = -1\" />\n  <Picked @onpik=\"() => Last = 0\" />\n</div>\n@code { public int Last; }";
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(components) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Host.nwui", host),
                new InMemoryText("C:\\p\\Picked.nwui", "@using System\n@event Action Pick;\n<b>x</b>"),
            });

        var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        var warning = Assert.Single(genDiagnostics);
        Assert.Equal("NWUI004", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(2, warning.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var source = run.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("OnChoose", source);
        Assert.DoesNotContain("\"choose\"", source);   // not a DOM listener

        // A C# component's OnClick delegate counts as a declared event too, so '@onclick' sets it.
        Assert.Contains("OnClick", source);
        Assert.DoesNotContain("\"click\"", source);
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
    }

    [Fact]
    public void A_required_prop_cannot_have_a_default()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@prop required string Title = \"x\";\n", "App", "C:\\p\\");

        Assert.Contains("cannot have a default", result.Diagnostic!.Message);
    }
}
