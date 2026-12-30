using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>NWUI005</c>: a capitalized tag that names no component gets a suggestion at the tag (<c>write &lt;div&gt;</c>,
/// <c>Did you mean &lt;Stepper&gt;?</c>), next to the C# error that already fails the build. It stays silent whenever
/// any type or alias of that name exists, and never fires on a template that compiles. <c>NWUI007</c> warns about a
/// lower-case tag that is no element when the template sees a component of that name.
/// </summary>
public class UnknownComponentTests
{
    private const string Page = "C:\\p\\Page.nwui";

    [Theory]
    [InlineData("Div", "For the HTML element, write <div>.")]
    [InlineData("Button", "For the HTML element, write <button>.")]
    [InlineData("Input", "For the HTML element, write <input>.")]
    [InlineData("Fieldset", "For the HTML element, write <fieldset>.")]
    [InlineData("Dialog", "For the HTML element, write <dialog>.")]
    [InlineData("LinearGradient", "For the SVG element, write <linearGradient>.")]
    [InlineData("ForeignObject", "For the SVG element, write <foreignObject>.")]
    [InlineData("Mrow", "For the MathML element, write <mrow>.")]
    [InlineData("A", "For the HTML element, write <a>.")]
    [InlineData("DIV", "For the HTML element, write <div>.")]
    [InlineData("Navlink", "Did you mean <NavLink>?")]
    [InlineData("Errorboundary", "Did you mean <ErrorBoundary>?")]
    [InlineData("SUSPENSE", "Did you mean <Suspense>?")]
    [InlineData("Dynamiccomponent", "Did you mean <DynamicComponent>?")]
    public void A_capitalized_tag_in_the_wrong_case_says_what_to_write(string tag, string hint)
    {
        var errors = Errors($"<div>\n  <p><{tag} /></p>\n</div>\n");

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        Assert.Equal(
            $"<{tag}> is a component, because it starts with an upper-case letter, but no component named '{tag}' exists. {hint}",
            nwui.GetMessage());
        AssertAtTag(nwui, line: 1, column: 6, tag.Length);

        // The C# error stays, at the same place: NWUI005 only explains it.
        var cs = Assert.Single(errors, e => e.Id != "NWUI005");
        Assert.Equal("CS0246", cs.Id);
        Assert.Equal(Page, cs.Location.GetMappedLineSpan().Path);
        Assert.Equal(nwui.Location.GetMappedLineSpan().Span, cs.Location.GetMappedLineSpan().Span);
    }

    [Fact]
    public void The_location_is_the_tag_name_in_the_template_file()
    {
        var template = "<div>\n    <Article class=\"a\">x</Article>\n</div>\n";
        var nwui = Assert.Single(Errors(template), e => e.Id == "NWUI005");

        Assert.Equal(Page, nwui.Location.GetLineSpan().Path);
        Assert.Equal("Article", template.Substring(nwui.Location.SourceSpan.Start, nwui.Location.SourceSpan.Length));
        AssertAtTag(nwui, line: 1, column: 5, length: 7);
    }

    [Fact]
    public void A_misspelt_DynamicComponent_suggests_it_and_a_correct_one_gets_nothing()
    {
        var code = "\n@code {\n  NetWasm.UI.Component? Make() => null;\n}\n";

        var misspelt = Errors("<div><DynamicComponnet Component=\"@Make\" /></div>" + code);
        Assert.Equal(
            "No component named 'DynamicComponnet' exists. Did you mean <DynamicComponent>?",
            Assert.Single(misspelt, e => e.Id == "NWUI005").GetMessage());

        Assert.Empty(Errors("<div><DynamicComponent Component=\"@Make\" /></div>" + code));
    }

    [Theory]
    [InlineData("Stpper", "<Stepper>")]
    [InlineData("Steper", "<Stepper>")]
    [InlineData("Setpper", "<Stepper>")]
    [InlineData("Stepperr", "<Stepper>")]
    [InlineData("STEPER", "<Stepper>")]
    public void A_misspelt_component_suggests_the_nearest_one(string tag, string suggestion)
    {
        var errors = Errors($"<div><{tag} /></div>", others: ("C:\\p\\Stepper.nwui", "<b>s</b>"));

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        Assert.Equal($"No component named '{tag}' exists. Did you mean {suggestion}?", nwui.GetMessage());
    }

    [Fact]
    public void Components_written_in_CSharp_and_generic_components_are_suggested()
    {
        var csharp = "namespace Lib { internal sealed class Carousel : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\"); } }\n"
            + "namespace Lib { public sealed class DataGrid<TItem> : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"g\"); } }\n";

        var errors = Errors("<div><Carusel /><DataGird /></div>", csharp);

        Assert.Equal(
            new[] { "No component named 'Carusel' exists. Did you mean <Carousel>?", "No component named 'DataGird' exists. Did you mean <DataGrid>?" },
            errors.Where(e => e.Id == "NWUI005").Select(e => e.GetMessage()).OrderBy(m => m));
    }

    [Fact]
    public void Several_equally_near_components_are_all_suggested()
    {
        var errors = Errors(
            "<div><Tabe /></div>",
            others: new[] { ("C:\\p\\Tab.nwui", "<b>t</b>"), ("C:\\p\\Tube.nwui", "<b>t</b>"), ("C:\\p\\Tablet.nwui", "<b>t</b>") });

        Assert.Equal("No component named 'Tabe' exists. Did you mean <Tab> or <Tube>?", Assert.Single(errors, e => e.Id == "NWUI005").GetMessage());
    }

    [Fact]
    public void A_tag_in_another_case_than_an_existing_component_suggests_it_and_the_element()
    {
        var errors = Errors("<div><MENU /></div>", others: ("C:\\p\\Menu.nwui", "<b>m</b>"));

        Assert.Equal(
            "<MENU> is a component, because it starts with an upper-case letter, but no component named 'MENU' exists. Did you mean <Menu>? For the HTML element, write <menu>.",
            Assert.Single(errors, e => e.Id == "NWUI005").GetMessage());
    }

    [Theory]
    [InlineData("Zork")]
    [InlineData("Ab")]
    [InlineData("Stp")]
    [InlineData("Ui.Stpper")]
    [InlineData("Ui.Div")]
    public void Without_anything_to_suggest_only_the_CSharp_error_is_reported(string tag)
    {
        var errors = Errors($"<div><{tag} /></div>", others: ("C:\\p\\Stepper.nwui", "<b>s</b>"));

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.NotEmpty(errors);
    }

    [Theory]
    // Another namespace, not imported.
    [InlineData("namespace Other { public class Div { } }")]
    [InlineData("namespace Other { public sealed class Div : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"d\"); } }")]
    // Generic, used without type arguments.
    [InlineData("namespace App { public class Div<T> { } }")]
    [InlineData("namespace Other { public class Div<TA, TB> { } }")]
    // Nested, without `using static`.
    [InlineData("namespace Other { public static class Outer { public class Div { } } }")]
    [InlineData("namespace Other { public class Outer { private class Div { } } }")]
    // Not accessible.
    [InlineData("namespace Other { internal class Holder { private protected class Div { } } }")]
    // Another kind of type.
    [InlineData("namespace Other { public struct Div { } }")]
    [InlineData("namespace Other { public interface Div { } }")]
    [InlineData("namespace Other { public enum Div { A } }")]
    [InlineData("namespace Other { public delegate void Div(); }")]
    [InlineData("namespace Other { public record Div(int A); }")]
    // A using alias in another file.
    [InlineData("using Div = System.Text.StringBuilder;\nnamespace Other { }")]
    [InlineData("namespace Other { using Div = System.Text.StringBuilder; }")]
    public void Any_type_or_alias_of_that_name_in_the_project_keeps_it_silent(string csharp)
    {
        var errors = Errors("<div><Div /></div>", csharp);

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData("namespace Other { public class Div { } }")]
    [InlineData("namespace Other { internal class Div { } }")]
    [InlineData("namespace Other { public class Div<T> { } }")]
    [InlineData("namespace Other { public class Outer { public class Div { } } }")]
    [InlineData("namespace Other { public class Outer { private class Div { } } }")]
    public void Any_type_of_that_name_in_a_referenced_assembly_keeps_it_silent(string csharp)
    {
        var library = Library(csharp);

        var errors = Errors("<div><Div /></div>", references: new[] { library });

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void A_type_private_to_a_referenced_assembly_keeps_it_silent()
    {
        // System.Data.Common has an internal System.Data.Select; templates can't use it, but it is a type of that name.
        var errors = Errors("<div><Select /></div>", references: new[] { MetadataReference.CreateFromFile(typeof(System.Data.DataTable).Assembly.Location) });

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.Contains(errors, e => e.Id == "CS0246");
    }

    [Fact]
    public void A_type_made_by_another_generator_keeps_it_silent()
    {
        var errors = Errors("<div><Div /></div>", generators: new[] { new AddsType("namespace Elsewhere { public class Div { } }") });

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Primitives_components_keep_it_silent_without_a_using_and_compile_with_one()
    {
        var primitives = MetadataReference.CreateFromFile(typeof(NetWasm.UI.Primitives.Dialog).Assembly.Location);

        var missingUsing = Errors("<div><Dialog /><Select /><Menu /></div>", references: new[] { primitives });
        Assert.DoesNotContain(missingUsing, e => e.Id == "NWUI005");
        Assert.Contains(missingUsing, e => e.Id == "CS0246");

        Assert.Empty(Errors("@using NetWasm.UI.Primitives\n<div><Dialog /><Select /><Menu /></div>", references: new[] { primitives }));
    }

    [Theory]
    // A component in another namespace, imported with @using.
    [InlineData("@using Lib\n<div><Div /></div>", "namespace Lib { public sealed class Div : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"d\"); } }")]
    // A component nested in a class, imported with @using static.
    [InlineData("@using static Lib.Ui\n<div><Div /></div>", "namespace Lib { public static class Ui { public sealed class Div : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"d\"); } } }")]
    // A dotted tag naming a nested component.
    [InlineData("@using Lib\n<div><Ui.Div /></div>", "namespace Lib { public static class Ui { public sealed class Div : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"d\"); } } }")]
    // An alias in the template.
    [InlineData("@using Div = Lib.Card\n<div><Div /></div>", "namespace Lib { public sealed class Card : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\"); } }")]
    // A global alias in C#.
    [InlineData("<div><Div /></div>", "global using Div = Lib.Card;\nnamespace Lib { public sealed class Card : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\"); } }")]
    // A generic component with its type argument.
    [InlineData("@using Lib\n<div><Div TItem=\"int\" /></div>", "namespace Lib { public sealed class Div<TItem> : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"d\"); } }")]
    public void Components_found_through_usings_aliases_and_nesting_compile(string template, string csharp) =>
        Assert.Empty(Errors(template, csharp));

    [Fact]
    public void A_component_in_a_referenced_assembly_compiles()
    {
        var library = Library("namespace Lib { public sealed class Div : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"d\"); } }");

        Assert.Empty(Errors("@using Lib\n<div><Div /></div>", references: new[] { library }));
    }

    [Theory]
    [InlineData("<div><dialog>x</dialog><lineargradient /><my-widget /></div>")]
    [InlineData("<div><Link href=\"/a\">A</Link><NavLink href=\"/b\">B</NavLink><input /><br /></div>")]
    [InlineData("<div><Stepper /></div>")]
    public void Templates_that_compile_get_nothing(string template)
    {
        Assert.Empty(Errors(template, others: ("C:\\p\\Stepper.nwui", "<b>s</b>")));
        Assert.Empty(LowerCaseWarnings(template, others: ("C:\\p\\Stepper.nwui", "<b>s</b>")));
    }

    private static string Card(string name, string ns = "Lib", string modifiers = "public sealed") =>
        $"namespace {ns} {{ {modifiers} class {name} : NetWasm.UI.Component {{ protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\"); }} }}\n";

    [Theory]
    [InlineData("stepper", "<Stepper>")]
    [InlineData("sTEPPER", "<Stepper>")]
    [InlineData("navlink", "<NavLink>")]
    [InlineData("navLink", "<NavLink>")]
    [InlineData("suspense", "<Suspense>")]
    [InlineData("errorboundary", "<ErrorBoundary>")]
    [InlineData("dynamiccomponent", "<DynamicComponent>")]
    [InlineData("keepalive", "<KeepAlive>")]
    [InlineData("lazy", "<Lazy>")]
    [InlineData("übersicht", "<Übersicht>")]
    public void A_lower_case_tag_with_the_name_of_a_component_is_a_warning_at_the_tag(string tag, string suggestion)
    {
        var warning = Assert.Single(LowerCaseWarnings(
            $"<div>\n  <p>é <{tag} class=\"a\">x</{tag}></p>\n</div>\n",
            others: [("C:\\p\\Stepper.nwui", "<b>s</b>"), ("C:\\p\\Übersicht.nwui", "<b>u</b>")]));

        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(
            $"<{tag}> is not an HTML, SVG or MathML element, so the browser shows an unknown element. Did you mean {suggestion}? A component's tag starts with an upper-case letter.",
            warning.GetMessage());
        AssertAtTag(warning, line: 1, column: 8, tag.Length);
    }

    [Theory]
    [InlineData("<div><zork /></div>")] // no component of that name
    [InlineData("<div><steppr /></div>")] // near isn't enough
    [InlineData("<div><my-stepper /><stepper- /></div>")] // custom elements
    [InlineData("<div><menu /><Menu /><center>x</center><svg><marker /><clippath /></svg></div>")] // elements, old ones too
    [InlineData("<div>&lt;stepper&gt; <!-- <stepper> --> @(\"<stepper>\")</div>")] // no tags
    [InlineData("<div title=\"<stepper>\">x</div>")]
    public void Other_tags_get_no_warning(string template) =>
        Assert.Empty(LowerCaseWarnings(
            template, Card("CenterX") + "public sealed class Center : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\"); }",
            others: [("C:\\p\\Stepper.nwui", "<b>s</b>"), ("C:\\p\\Menu.nwui", "<b>m</b>"), ("C:\\p\\Marker.nwui", "<b>m</b>"), ("C:\\p\\Clippath.nwui", "<b>c</b>")]));

    [Fact]
    public void Only_a_component_the_template_sees_counts()
    {
        Assert.Empty(LowerCaseWarnings("<div><stepper /></div>", Card("Stepper")));
        Assert.Single(LowerCaseWarnings("@using Lib\n<div><stepper /></div>", Card("Stepper")));
        Assert.Single(LowerCaseWarnings("<div><stepper /></div>", "global using Lib;\n" + Card("Stepper")));
        Assert.Single(LowerCaseWarnings("@namespace Lib.App\n<div><stepper /></div>", Card("Stepper")));
        Assert.Single(LowerCaseWarnings("@using Stepper = Lib.Card\n<div><stepper /></div>", Card("Card")));
        Assert.Single(LowerCaseWarnings("@using static Lib.Ui\n<div><stepper /></div>",
            "namespace Lib { public static class Ui { public sealed class Stepper : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"s\"); } } }"));
    }

    [Fact]
    public void A_type_of_that_name_that_can_not_be_a_tag_gets_no_warning()
    {
        Assert.Empty(LowerCaseWarnings("@using Lib\n<div><stepper /></div>", "namespace Lib { public class Stepper { } }"));
        Assert.Empty(LowerCaseWarnings("@using Lib\n<div><stepper /></div>", Card("Stepper", modifiers: "public abstract")));
    }

    [Fact]
    public void Components_of_a_referenced_assembly_count_only_if_public()
    {
        var library = Library(Card("Stepper") + Card("Slider", modifiers: "internal sealed"));

        var warning = Assert.Single(LowerCaseWarnings("@using Lib\n<div><stepper /><slider /></div>", references: [library]));
        Assert.Contains("Did you mean <Stepper>?", warning.GetMessage());
    }

    [Fact]
    public void A_generic_component_and_names_that_differ_in_case_only_are_suggested()
    {
        var csharp = "namespace Lib { public sealed class DataGrid<TItem> : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"g\"); } }\n"
            + Card("StepBar") + Card("Stepbar");

        Assert.Equal(
            ["<DataGrid>?", "<StepBar> or <Stepbar>?"],
            LowerCaseWarnings("@using Lib\n<div><datagrid /><stepbar /></div>", csharp)
                .Select(d => d.GetMessage()).Select(m => m[(m.IndexOf("mean ", StringComparison.Ordinal) + 5)..(m.IndexOf('?') + 1)]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Each_lower_case_tag_is_reported_once_in_blocks_slots_and_rows()
    {
        var template = "<div>\n  <stepper />\n  @if (Show) {\n    <stepper>a</stepper>\n  } else {\n    <p><stepper /></p>\n  }\n"
            + "  <ul>@foreach (var i in Items) {\n    <li @key=\"i\"><stepper>@i</stepper></li>\n  }</ul>\n  <Suspense><p><stepper /></p>\n"
            + "    <template slot=\"Fallback\"><stepper /></template></Suspense>\n  @switch (Items.Length) {\n    case 1: <stepper title=\"@Items.Length\" />\n    default: <p>x</p>\n  }\n</div>\n"
            + "@code {\n  bool Show => true;\n  int[] Items => [1];\n}\n";

        Assert.Equal(
            [1, 3, 5, 8, 10, 11, 13],
            LowerCaseWarnings(template, others: ("C:\\p\\Stepper.nwui", "<b>s</b>")).Select(d => d.Location.GetMappedLineSpan().StartLinePosition.Line).Order());
    }

    [Fact]
    public void The_root_of_the_component_itself_gets_no_warning_but_the_same_tag_inside_does()
    {
        // As a component, <Page> at the root of Page.nwui would show itself without end.
        Assert.Empty(LowerCaseWarnings("<page><p>x</p></page>"));
        AssertAtTag(Assert.Single(LowerCaseWarnings("<page><page>x</page></page>")), line: 0, column: 7, length: 4);
        Assert.Single(LowerCaseWarnings("<stepper>x</stepper>", others: ("C:\\p\\Stepper.nwui", "<b>s</b>")));
    }

    [Fact]
    public void Only_a_template_with_an_unknown_lower_case_tag_carries_the_list()
    {
        string Source(string template) => TemplateCompiler.Compile("Page.nwui", template, null, null).Source!;

        Assert.DoesNotContain("NWUI007", Source("<div><p>x</p><my-widget /></div>"));
        Assert.EndsWith("}\n#line (1,7)-(1,13) \"Page.nwui\"\n//NWUI007:stepper\n#line default\n", Source("<div><stepper /></div>"));
    }

    [Fact]
    public void Unknown_types_in_template_CSharp_are_not_tags()
    {
        var errors = Errors("<div>@(new Stpper().ToString())</div>\n@code {\n  object Make() => new Steper();\n}\n", others: ("C:\\p\\Stepper.nwui", "<b>s</b>"));

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.Equal(2, errors.Count(e => e.Id == "CS0246"));
    }

    [Fact]
    public void Components_from_other_assemblies_are_suggested_only_if_public()
    {
        var library = Library(
            "namespace Lib { public sealed class Stepper : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"s\"); } }\n"
            + "namespace Lib { internal sealed class Slider : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"s\"); } }");

        var errors = Errors("@using Lib\n<div><Stpper /><Slidr /></div>", references: new[] { library });

        Assert.Equal("No component named 'Stpper' exists. Did you mean <Stepper>?", Assert.Single(errors, e => e.Id == "NWUI005").GetMessage());
    }

    [Fact]
    public void Each_wrong_tag_is_reported_once()
    {
        var errors = Errors("<div>\n  <Div>a</Div>\n  <Div>b</Div>\n  @if (Show) {\n    <p><Article /></p>\n  }\n</div>\n@code {\n  bool Show => true;\n}\n");

        Assert.Equal(new[] { 1, 2, 4 }, errors.Where(e => e.Id == "NWUI005").Select(e => e.Location.GetMappedLineSpan().StartLinePosition.Line).OrderBy(l => l));
    }

    [Theory]
    // In an @foreach body, an @if/else branch, an @switch case, a one-line @if, a component's content, a named slot
    // and a slot with a parameter.
    [InlineData("<ul>\n  @foreach (var i in Items) {\n    <li><Div>@i</Div></li>\n  }\n</ul>", 2, 9)]
    [InlineData("<div>\n  @switch (Items.Length) {\n    case 1: <Em>one</Em>\n    default: <p>x</p>\n  }\n</div>", 2, 13)]
    [InlineData("<p>@if (Items.Length > 0) { <Em>yes</Em> } else { no }</p>", 0, 29)]
    [InlineData("<div>\n  @if (Items.Length > 0) {\n    <p>x</p>\n  } else {\n    <Strong>none</Strong>\n  }\n</div>", 4, 5)]
    [InlineData("<div>\n  <Card>\n    <Aside>x</Aside>\n  </Card>\n</div>", 2, 5)]
    [InlineData("<div>\n  <Card>\n    <template slot=\"Header\"><H1>t</H1></template>\n    <p>body</p>\n  </Card>\n</div>", 2, 29)]
    [InlineData("<div>\n  <Card>\n    <template slot=\"Row\" context=\"item\"><Td>@item</Td></template>\n  </Card>\n</div>", 2, 41)]
    public void Tags_inside_blocks_and_slots_are_reported_at_the_tag(string body, int line, int column)
    {
        // In the global namespace, so the template finds it without a @using.
        var card = "public sealed class Card : NetWasm.UI.Component {"
            + " public NetWasm.UI.Slot? ChildContent { get; set; } public NetWasm.UI.Slot? Header { get; set; } public NetWasm.UI.Slot<int>? Row { get; set; }"
            + " protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"c\"); }";
        var template = body + "\n@code {\n  int[] Items => new[] { 1 };\n}\n";

        var errors = Errors(template, card);

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        var tag = template.Substring(nwui.Location.SourceSpan.Start, nwui.Location.SourceSpan.Length);
        Assert.Equal($"<{tag}> is a component, because it starts with an upper-case letter, but no component named '{tag}' exists. For the HTML element, write <{tag.ToLowerInvariant()}>.", nwui.GetMessage());
        AssertAtTag(nwui, line, column, tag.Length);
        Assert.All(errors.Where(e => e.Id != "NWUI005"), e => Assert.Equal("CS0246", e.Id));
    }

    [Theory]
    // System.Span<T>, System.Index and System.Range are framework types, so the C# error alone is reported.
    [InlineData("Span")]
    [InlineData("Index")]
    [InlineData("Range")]
    public void An_element_name_that_is_also_a_framework_type_is_left_to_CSharp(string tag)
    {
        var errors = Errors($"<div><{tag} /></div>");

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData("Datagrid")]
    [InlineData("DATAGRID")]
    [InlineData("DataGird")]
    public void A_generic_component_written_wrong_is_suggested_by_its_name_without_type_arguments(string tag)
    {
        var csharp = "namespace App { public sealed class DataGrid<TItem> : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"g\"); } }";

        var errors = Errors($"<div><{tag} TItem=\"int\" /></div>", csharp);

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        Assert.Contains("Did you mean <DataGrid>?", nwui.GetMessage());
        Assert.DoesNotContain("<int>", nwui.GetMessage());
        AssertAtTag(nwui, line: 0, column: 6, tag.Length);
    }

    [Theory]
    // No type argument: a correct tag would infer TItem from Items (#107), a wrong one names no type.
    [InlineData("Datagrid")]
    [InlineData("DataGird")]
    public void A_wrong_generic_tag_that_would_infer_its_type_arguments_is_still_reported(string tag)
    {
        // In the global namespace, so the template finds it without a @using.
        var csharp = "public sealed class DataGrid<TItem> : NetWasm.UI.Component {"
            + " public System.Collections.Generic.IReadOnlyList<TItem> Items { get; set; } = System.Array.Empty<TItem>();"
            + " protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"g\"); }";
        var code = "\n@code {\n  int[] Numbers => new[] { 1 };\n}\n";

        var errors = Errors($"<div><{tag} Items=\"@Numbers\" /></div>" + code, csharp);

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        Assert.Contains("Did you mean <DataGrid>?", nwui.GetMessage());
        AssertAtTag(nwui, line: 0, column: 6, tag.Length);
        Assert.All(errors.Where(e => e.Id != "NWUI005"), e => Assert.Equal("CS0246", e.Id));

        // The correct tag infers DataGrid<int> and compiles, with nothing reported.
        Assert.Empty(Errors("<div><DataGrid Items=\"@Numbers\" /></div>" + code, csharp));
    }

    [Fact]
    public void A_wrong_case_component_from_another_namespace_is_suggested_with_or_without_its_using()
    {
        var csharp = "namespace Lib.Widgets { public sealed class Stepper : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text(\"s\"); } }";

        foreach (var template in new[] { "<div><STEPPER /></div>", "@using Lib.Widgets\n<div><STEPPER /></div>" })
        {
            var nwui = Assert.Single(Errors(template, csharp), e => e.Id == "NWUI005");
            Assert.Equal("<STEPPER> is a component, because it starts with an upper-case letter, but no component named 'STEPPER' exists. Did you mean <Stepper>?", nwui.GetMessage());
        }
    }

    [Theory]
    // Non-ASCII upper-case letters start a component tag too (char.IsUpper), and compare ignoring case.
    [InlineData("ÜBERSICHT", "<ÜBERSICHT> is a component, because it starts with an upper-case letter, but no component named 'ÜBERSICHT' exists. Did you mean <Übersicht>?")]
    [InlineData("Übersict", "No component named 'Übersict' exists. Did you mean <Übersicht>?")]
    [InlineData("ΚΆΡΤΑ", "<ΚΆΡΤΑ> is a component, because it starts with an upper-case letter, but no component named 'ΚΆΡΤΑ' exists. Did you mean <Κάρτα>?")]
    public void Unicode_tag_names_are_compared_ignoring_case(string tag, string message)
    {
        var errors = Errors($"<div><{tag} /></div>", others: new[] { ("C:\\p\\Übersicht.nwui", "<b>u</b>"), ("C:\\p\\Κάρτα.nwui", "<b>k</b>") });

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        Assert.Equal(message, nwui.GetMessage());
        AssertAtTag(nwui, line: 0, column: 6, tag.Length);
    }

    [Theory]
    [InlineData("Ärger")]
    [InlineData("Ωmega")]
    public void A_Unicode_tag_with_nothing_near_gets_only_the_CSharp_error(string tag)
    {
        var errors = Errors($"<div><{tag} /></div>", others: ("C:\\p\\Stepper.nwui", "<b>s</b>"));

        Assert.DoesNotContain(errors, e => e.Id == "NWUI005");
        Assert.Contains(errors, e => e.Id == "CS0246");
    }

    [Fact]
    public void An_upper_case_I_is_not_lowered_by_the_current_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var nwui = Assert.Single(Errors("<div><INPUT /><IMG /></div>"), e => e.Id == "NWUI005" && e.GetMessage().Contains("<INPUT>"));
            Assert.EndsWith("For the HTML element, write <input>.", nwui.GetMessage());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    // Columns count UTF-16 code units, like the C# error's: an emoji (a surrogate pair) is two.
    [InlineData("<div>\r\n  <p>é <Div /></p>\r\n</div>\r\n", 1, 8)]
    [InlineData("<div>\n\t<p>😀 <Div /></p>\n</div>\n", 1, 8)]
    [InlineData("<div>\r\n  <p>\r\n    <Div\r\n      class=\"a\" />\r\n  </p>\r\n</div>\r\n", 2, 5)]
    public void Positions_hold_with_CRLF_tabs_and_non_ASCII_text_before_the_tag(string template, int line, int column)
    {
        var errors = Errors(template);

        var nwui = Assert.Single(errors, e => e.Id == "NWUI005");
        AssertAtTag(nwui, line, column, length: 3);
        Assert.Equal("Div", template.Substring(nwui.Location.SourceSpan.Start, nwui.Location.SourceSpan.Length));
        Assert.Equal(nwui.Location.GetMappedLineSpan().Span, Assert.Single(errors, e => e.Id == "CS0246").Location.GetMappedLineSpan().Span);
    }

    private static void AssertAtTag(Diagnostic d, int line, int column, int length)
    {
        var mapped = d.Location.GetMappedLineSpan();
        Assert.Equal(Page, mapped.Path);
        Assert.Equal((line, column), (mapped.StartLinePosition.Line, mapped.StartLinePosition.Character));
        Assert.Equal((line, column + length), (mapped.EndLinePosition.Line, mapped.EndLinePosition.Character));
    }

    private static List<Diagnostic> Errors(
        string page,
        string? csharp = null,
        MetadataReference[]? references = null,
        ISourceGenerator[]? generators = null,
        params (string Path, string Text)[] others) =>
        All(page, csharp, references, generators, others).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    /// <summary>The <c>NWUI007</c> warnings of a template that otherwise compiles.</summary>
    private static List<Diagnostic> LowerCaseWarnings(
        string page,
        string? csharp = null,
        MetadataReference[]? references = null,
        params (string Path, string Text)[] others)
    {
        var all = All(page, csharp, references, null, others);
        Assert.Empty(all.Where(d => d.Severity == DiagnosticSeverity.Error));
        return all.Where(d => d.Id == "NWUI007").ToList();
    }

    private static List<Diagnostic> All(
        string page,
        string? csharp,
        MetadataReference[]? references,
        ISourceGenerator[]? generators,
        (string Path, string Text)[] others)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            csharp is null ? Array.Empty<SyntaxTree>() : new[] { CSharpSyntaxTree.ParseText(csharp, new CSharpParseOptions(LanguageVersion.Latest)) },
            References().Concat(references ?? Array.Empty<MetadataReference>()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var texts = new List<AdditionalText> { new InMemoryText(Page, page) };
        texts.AddRange(others.Select(o => (AdditionalText)new InMemoryText(o.Path, o.Text)));
        var all = new List<ISourceGenerator> { new TemplateGenerator().AsSourceGenerator() };
        all.AddRange(generators ?? Array.Empty<ISourceGenerator>());
        var driver = CSharpGeneratorDriver.Create(all, texts, new CSharpParseOptions(LanguageVersion.Latest));

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        Assert.Empty(genDiagnostics);
        var analyzed = output.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new UnknownComponentAnalyzer()),
            new AnalyzerOptions(texts.ToImmutableArray()));
        return analyzed.GetAllDiagnosticsAsync().Result.ToList();
    }

    /// <summary>A compiled library referencing NetWasm.UI.</summary>
    private static MetadataReference Library(string csharp)
    {
        var compilation = CSharpCompilation.Create(
            "Lib" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(csharp) },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    /// <summary>The framework and NetWasm.UI: not the test host's other assemblies (Primitives has <c>Dialog</c>).</summary>
    private static List<MetadataReference> References()
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("System.", StringComparison.Ordinal) || name is "System.dll" or "mscorlib.dll" or "netstandard.dll")
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        return refs;
    }

    private sealed class AddsType(string source) : ISourceGenerator
    {
        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context) => context.AddSource("Other.g.cs", source);
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }
}
