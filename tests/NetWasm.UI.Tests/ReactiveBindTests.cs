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
            public partial string Shared { get; internal set; }
        }

        public class Holder { public Item? Inner { get; set; } }

        public partial class Marked { [Reactive("")] public partial string Name { get; set; } }

        // The same names on a class that isn't reactive: they are signals themselves.
        public class Raw { public Signal<string> Name { get; } = new(""); public Signal<bool> Done { get; } = new(false); }

        public class Box : Component
        {
            public Signal<string> Value { get; set; } = new("");
            public Model<string> Model { get; set; }
            public Model<string>? Optional { get; set; }
            public string Text { get; set; } = "";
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
    // Parentheses, '!' and comments change nothing.
    [InlineData("<input @bind=\"(Draft)\" />", "((DraftSignal))")]
    [InlineData("<input @bind=\"Draft!\" />", "(DraftSignal!)")]
    [InlineData("<input @bind=\"((this.Draft)!)\" />", "(((this.DraftSignal)!))")]
    [InlineData("<input @bind=\"Draft /* the text */\" />", "(DraftSignal")]
    // In a C# file: the component's other part, a [Reactive] class, and a property with its own [Reactive].
    [InlineData("<input @bind=\"Behind\" />", "(BehindSignal)")]
    [InlineData("<input @bind=\"One.Name\" />", "(One.NameSignal)")]
    [InlineData("<input @bind=\"Two.Name\" />", "(Two.NameSignal)")]
    [InlineData("@foreach (var item in Items) { <input type=\"checkbox\" @bind=\"item.Done\" /> }", "(item.DoneSignal)")]
    // A [Reactive] class declared in @code, in a list the template compiler creates.
    [InlineData("@foreach (var card in Cards) { <input @bind=\"card.Title\" /> }", "(card.TitleSignal)")]
    [InlineData("<input @bind=\"(One.Name)\" />", "((One.NameSignal))")]
    [InlineData("<input @bind=\"One!.Name!\" />", "(One!.NameSignal!)")]
    // A component's property that takes a signal or a model.
    [InlineData("<Box @bind-Value=\"Draft\" />", "Value=DraftSignal")]
    [InlineData("<Box @bind-Value=\"One.Name\" />", "Value=One.NameSignal")]
    [InlineData("<Box @bind-Model=\"Draft\" />", "Model=DraftSignal")]
    [InlineData("<Box @bind-Optional=\"Draft\" />", "Optional=DraftSignal")]
    [InlineData("<Box @bind-Value=\"(Draft)\" />", "Value=(DraftSignal)")]
    [InlineData("<Box @bind-Value=\"One.Name!\" />", "Value=One.NameSignal!")]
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
    [InlineData("<input @bind=\"(Own)\" />", "((Own))")]
    [InlineData("<input @bind=\"Three!.Name!\" />", "(Three!.Name!)")]
    // The value and not the signal: the component takes a string.
    [InlineData("<Box @bind-Text=\"(Draft)\" />", "Text=(Draft)")]
    [InlineData("<Box @bind-Text=\"One.Locked\" />", "Text=One.Locked")]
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
    [InlineData("@switch (Obj) { case (Signal<string> and var Draft): <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Obj) { case Signal<string> Draft /* the text */: <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Obj) { case Signal<string> Draft: <div>@if (On) { <input @bind=\"Draft\" /> }</div> }")]
    [InlineData("@foreach (var n in Names) { <div>@switch ((object)n) { case Signal<string> Draft: <input @bind=\"Draft\" /> }</div> }")]
    [InlineData("@if (Obj is Signal<string> Draft) { <input @bind=\"Draft\" /> }")]
    [InlineData("@if (Obj is Signal<string> @Draft) { <input @bind=\"Draft\" /> }")]
    [InlineData("@if (Find(out var Draft)) { <input @bind=\"Draft\" /> }")]
    [InlineData("@if (Obj is not Signal<string> Draft) { <p>x</p> } else { <input @bind=\"Draft\" /> }")]
    [InlineData("@if (Obj is Signal<string> Draft) { <div>@if (On) { <input @bind=\"Draft\" /> }</div> }")]
    [InlineData("@if (On) { <p>x</p> } else if (Obj is Signal<string> Draft) { <input @bind=\"Draft\" /> }")]
    [InlineData("@foreach (var (Draft, count) in Pairs) { <input @bind=\"Draft\" /> }")]
    [InlineData("@foreach ((Signal<string> Draft, int count) in Pairs) { <input @bind=\"Draft\" /> }")]
    [InlineData("@foreach (var (count, (Draft, _)) in Nested) { <input @bind=\"Draft\" /> }")]
    [InlineData("@foreach (Signal<string>? Draft in Names) { <input @bind=\"Draft!\" /> }")]
    public void A_variable_of_the_template_hides_the_property_of_its_name(string markup)
    {
        var r = Compile("<div>" + markup + "<input @bind=\"Draft\" /></div>"
            + Code.Replace("public Item One", "public SignalList<Signal<string>> Names { get; } = new(); public KeyValuePair<object, int> Pair { get; } = new(new Signal<string>(\"\"), 0); private static object Make(out Signal<string> s) => s = new(\"\"); private static bool Find(out Signal<string> s) { s = new(\"\"); return true; } public SignalList<(Signal<string> Text, int Count)> Pairs { get; } = new(); public SignalList<(int Count, (Signal<string> Text, int Other) Both)> Nested { get; } = new(); public Item One"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Matches(@"\(Draft!?\)", r.Source);
        Assert.Contains("(DraftSignal)", r.Source);   // outside: the property's
    }

    // Not in scope where the bind is: the property's signal, as without the variable.
    [Theory]
    [InlineData("@if (Obj is Signal<string> Draft) { <p>x</p> }<input @bind=\"Draft\" />")]
    [InlineData("@if (On) { <input @bind=\"Draft\" /> } else if (Obj is Signal<string> Draft) { <p>x</p> }")]
    [InlineData("@foreach (var (Draft, count) in Pairs) { <p>x</p> }<input @bind=\"Draft\" />")]
    [InlineData("@switch (Obj) { case Signal<string> Draft: <p>x</p> case null: <input @bind=\"Draft\" /> }")]
    [InlineData("@switch (Obj) { case Signal<string> Draft: <p>x</p> default: <input @bind=\"Draft\" /> }")]
    [InlineData("@foreach (var Draft in Names) { <p>x</p> }<input @bind=\"Draft\" />")]
    public void A_variable_that_is_not_in_scope_hides_nothing(string markup)
    {
        var r = Compile("<div>" + markup + "</div>"
            + Code.Replace("public Item One", "public SignalList<Signal<string>> Names { get; } = new(); public SignalList<(Signal<string> Text, int Count)> Pairs { get; } = new(); public Item One"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("(DraftSignal)", r.Source);
        Assert.DoesNotContain("(Draft)", r.Source);
    }

    // A reactive property of the variable: the signal behind it, as with a loop's variable.
    [Theory]
    [InlineData("@if (Maybe is { } item) { <input @bind=\"item.Name\" /> }", "(item.NameSignal)")]
    [InlineData("@if (Obj is Item item) { <input type=\"checkbox\" @bind=\"item.Done\" /> }", "(item.DoneSignal)")]
    [InlineData("@if (Obj is not Item item) { <p>x</p> } else { <Box @bind-Value=\"item.Name\" /> }", "Value=item.NameSignal")]
    [InlineData("@if (Obj is Raw raw) { <input @bind=\"raw.Name\" /> }", "(raw.Name)")]
    [InlineData("@foreach (var (item, count) in ItemPairs) { <input @bind=\"item.Name\" /> }", "(item.NameSignal)")]
    public void A_property_of_a_variable_binds_its_signal(string markup, string expected)
    {
        var r = Compile("<div>" + markup + "</div>"
            + Code.Replace("public Item One", "[Reactive] public partial Item? Maybe { get; set; } public SignalList<(Item Item, int Count)> ItemPairs { get; } = new(); public Item One"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains(expected, r.Source);
    }

    // Another alias, of a type that has a signal behind it like any other.
    [Theory]
    [InlineData("@using Txt = System.String\n", "")]
    [InlineData("", "global using Txt = System.String;\n")]
    [InlineData("@using SS = System.String\n", "global using Other = NetWasm.UI.Reactive.Signal<string>;\n")]
    public void A_property_whose_type_is_another_alias_binds_its_signal(string templateUsing, string globalUsing)
    {
        var type = templateUsing.Contains("SS") ? "SS" : "Txt";
        var r = Compile(
            templateUsing + "<div><input @bind=\"Al\" /></div>\n@code { [Reactive(\"\")] public partial " + type + " Al { get; set; } }",
            globalUsing: globalUsing);

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("(AlSignal)", r.Source);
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

    // 'item?.Name' reads and assigns through a model, which looks at 'item' each time: it may be null, or change.
    [Theory]
    [InlineData("<input @bind=\"Maybe?.Name\" />", "TemplateRuntime.Bind(global::NetWasm.UI.TemplateRuntime.Assign(()=>(Maybe?.Name)!,__nwuiValue=>{if(Maybeis{}__nwuiItem)__nwuiItem.Name=__nwuiValue;}))")]
    [InlineData("<input type=\"checkbox\" @bind=\"Maybe?.Done\" />", "Assign(()=>(Maybe?.Done).GetValueOrDefault(),")]
    [InlineData("<input @bind=\"(Maybe?.Name)!\" />", "Assign(()=>(Maybe?.Name)!,__nwuiValue=>{if(Maybeis{}")]
    [InlineData("<input @bind=\"Around?.Inner?.Name\" />", "{if(Around?.Inneris{}__nwuiItem)__nwuiItem.Name=")]
    [InlineData("<input @bind=\"Around?.Inner!.Name\" />", "{if(Around?.Inner!is{}__nwuiItem)__nwuiItem.Name=")]
    [InlineData("<input @bind=\"Many?[0].Name\" />", "{if(Many?[0]is{}__nwuiItem)__nwuiItem.Name=")]
    [InlineData("<select @bind=\"Maybe?.Name\"><option value=\"a\">a</option></select>", "BindSelect(global::NetWasm.UI.TemplateRuntime.Assign(")]
    [InlineData("<input type=\"radio\" value=\"a\" @bind=\"Maybe?.Name\" />", "TemplateRuntime.BindRadio(global::NetWasm.UI.TemplateRuntime.Assign(")]
    [InlineData("<Box @bind-Model=\"Maybe?.Name\" />", "Model=global::NetWasm.UI.TemplateRuntime.Assign(")]
    [InlineData("<Box @bind-Value=\"Maybe?.Name!\" />", "Value=Maybe?.NameSignal!")]   // takes the signal itself
    public void A_property_of_an_object_that_may_be_null_is_bound(string markup, string expected)
    {
        foreach (var modelBinding in new[] { false, true })
        {
            var r = Compile(
                "<div>" + markup + "</div>" + Code.Replace("public Item One", "public Item? Maybe { get; set; } public Holder? Around { get; set; } public Item[]? Many { get; set; } public Item One"),
                modelBinding);

            Assert.Empty(r.Template);
            Assert.Empty(r.CSharp);
            Assert.Empty(r.Warnings);
            Assert.Contains(expected, r.Source);
        }
    }

    // C# lets the component set it, and so does its template.
    [Theory]
    [InlineData("Kept", "private set")]
    [InlineData("this.Kept", "private set")]
    [InlineData("(Kept)", "private set")]
    [InlineData("Kept", "protected set")]
    [InlineData("One.Shared", "private set")]    // Item's 'internal set', from the same project
    public void A_setter_the_template_can_use_is_bound(string bound, string accessor)
    {
        var r = Compile("<div><input @bind=\"" + bound + "\" /></div>"
            + Code.Replace("public Item One", "[Reactive(\"\")] public partial string Kept { get; " + accessor + "; } public Item One"));

        Assert.Empty(r.Template);
        Assert.Empty(r.CSharp);
        Assert.Contains("TemplateRuntime.Bind(global::NetWasm.UI.TemplateRuntime.Assign(()=>" + bound + ",", r.Source);
    }

    [Theory]
    [InlineData("<input @bind=\"One.Locked\" />", "'@bind' can't set 'Locked' here: it has a 'private set'. Remove 'private' to bind it, or bind it in its own class.", "One.Locked")]
    [InlineData("<input @bind=\"(One.Locked)\" />", "'@bind' can't set 'Locked' here:", "(One.Locked)")]
    [InlineData("<Box @bind-Model=\"One.Locked\" />", "'@bind' can't set 'Locked' here:", "One.Locked")]
    [InlineData("<Box @bind-Value=\"One.Shared\" />", "Its signal is read-only, and the component's property takes a signal. Remove 'internal' to bind it.", "One.Shared")]
    public void A_setter_the_template_cannot_use_is_explained(string markup, string message, string at)
    {
        var template = "<div>" + markup + "</div>" + Code;
        var r = Compile(template);

        var d = Assert.Single(r.Template);
        Assert.Equal("NWUI006", d.Id);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains(message, d.GetMessage());
        Assert.Equal(at, template.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length));
        Assert.NotEmpty(r.CSharp);   // the template's class is there: no other error comes from it missing
    }

    [Theory]
    [InlineData("One.Plain")]            // [NotReactive]: no signal
    [InlineData("(One.Plain)")]
    [InlineData("Maybe?.Plain")]
    [InlineData("(string)Draft")]        // a value, not a place
    [InlineData("Draft + One.Name")]
    [InlineData("Draft Draft")]          // no C# expression
    public void What_has_no_signal_is_still_an_error(string bound)
    {
        var r = Compile("<div><input @bind=\"" + bound + "\" /></div>" + Code.Replace("public Item One", "public Item? Maybe { get; set; } public Item One"));

        Assert.Empty(r.Template);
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
    [InlineData("<input @bind=\"(Own)\" />", "Own", false)]
    [InlineData("<input @bind=\"(Draft)\" />", "Draft", false)]
    [InlineData("<input @bind=\"Draft!\" />", "Draft", false)]
    [InlineData("<input @bind=\"One?.Name\" />", "Name", true)]
    [InlineData("<input @bind=\"Behind\" />", "Behind", true)]               // in the component's C# file
    [InlineData("<input @bind=\"Split\" />", "Split", true)]                 // may be marked in the C# file
    [InlineData("@foreach (var Own in Raws) { <input @bind=\"Own\" /> }", "Own", true)]
    [InlineData("@switch (One) { case { } Own: <input @bind=\"Own\" /> }", "Own", true)]
    [InlineData("@if (One is { } Own) { <input @bind=\"Own\" /> }", "Own", true)]
    [InlineData("@foreach (var (Own, n) in Pairs) { <input @bind=\"Own\" /> }", "Own", true)]
    public void Only_a_template_that_binds_a_reactive_name_needs_types(string markup, string names, bool expected) =>
        Assert.Equal(expected, ReactiveBinds.NeedsTypes(
            "@prop string Given;\n@inject Raw Service\n<div>" + markup + "</div>"
            + Code.Replace("public Item One", "private Signal<string> raw = new(\"\"); public partial string Split { get; set; } public Item One"), null, names));

    // A template that binds its own signal compiles from its text, also while another class has a [Reactive] property of
    // that name. One that needs types is emitted again only when they changed.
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

    // With the same C#, only the template that changed has its types read; a template that declares something new may
    // change those of others, and so does other C#.
    [Fact]
    public void Editing_a_template_reads_the_types_of_no_other()
    {
        var (_, compilation) = Incremental("One.Name");
        static TypeProbe Probe(string name, string markup) => new(new TemplateInput(
            "C:\\p\\" + name + ".nwui", markup + "\n@code { public Item One { get; } = new(); }", "App", "C:\\p\\", modelBinding: false, reactiveProps: "", constructors: "", generics: "", events: "", props: "", bindsReactive: true));
        static TemplateComponents Components(string props) => new([("C:\\p\\B.nwui", "namespace App { public partial class B { " + props + " } }")]);
        // As in the generator: C# that is equal to that of the run before is that one.
        var visible = new VisibleCSharp(compilation, default);
        List<BindSettings?> Read(string b, string props, Compilation c)
        {
            var now = new VisibleCSharp(c, default);
            visible = now.Equals(visible) ? visible : now;
            return TemplateCompiler.ReadTypes(
                [Probe("A", "<div><input @bind=\"One.Name\" /></div>"), Probe("B", b)], c, Components(props), visible, default).Select(r => r.Types).ToList();
        }

        var first = Read("<div><input @bind=\"One.Name\" /></div>", "", compilation);
        var edited = Read("<p><input @bind=\"One.Done\" /></p>", "", compilation);

        Assert.Same(first[0], edited[0]);
        Assert.NotSame(first[1], edited[1]);
        Assert.NotEqual(first[1], edited[1]);

        var other = compilation.SyntaxTrees[1];
        var inside = compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText("class Other { int a; void M() { a = 1; } }", (CSharpParseOptions)other.Options));
        Assert.Same(first[0], Read("<p><input @bind=\"One.Done\" /></p>", "", inside)[0]);

        Assert.NotSame(first[0], Read("<p><input @bind=\"One.Done\" /></p>", "public string New { get; set; }", compilation)[0]);
        Assert.NotSame(first[0], Read("<p><input @bind=\"One.Done\" /></p>", "", compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class More { }", (CSharpParseOptions)compilation.SyntaxTrees[0].Options)))[0]);
    }

    // What a template can't see of a C# file changes no types. The rest does, or may.
    [Theory]
    [InlineData("class A { public int P() { return 1; } }", "class A { public int P() { return 2; } }", true)]
    [InlineData("class A { public int P => 1; }", "class A { public int P => 2; }", true)]
    [InlineData("class A { public int P { get { return 1; } } }", "class A { public int P { get { return 2; } } }", true)]
    [InlineData("class A { public int P { get; } = 1; }", "class A { public int P { get; } = 2; }", true)]
    [InlineData("class A { public int p = 1; }", "class A { public int p = 2; }", true)]
    [InlineData("class A { public A() { } }", "class A { public A() { var x = 1; } }", true)]
    [InlineData("class A { }", "// Comment\nclass  A\n{ }", true)]
    [InlineData("class A { int a; }", "class A { string b; private void M() { } }", true)]
    [InlineData("class A { private int P { get; set; } }", "class A { }", true)]
    [InlineData("class A { public int P; }", "class A { public string P; }", false)]
    [InlineData("class A { internal int P; }", "class A { }", false)]
    [InlineData("class A { protected int P; }", "class A { }", false)]
    [InlineData("partial class A { int a; }", "partial class A { string a; }", false)]      // the template may be the other part
    [InlineData("interface A { int P { get; } }", "interface A { string P { get; } }", false)]
    [InlineData("class A { public int P { get; set; } }", "class A { public int P { get; private set; } }", false)]
    [InlineData("class A { public int P { get; } }", "class A { public int P { get => 1; } }", false)]
    [InlineData("class A { public int P; }", "class A { [Reactive] public int P; }", false)]
    [InlineData("class A { [Reactive] public int P; }", "class A { [NotReactive] public int P; }", false)]
    [InlineData("partial class A { public partial int P { get; set; } }", "[Reactive] partial class A { public partial int P { get; set; } }", false)]
    [InlineData("class A { }", "class A : B { }", false)]
    [InlineData("class A { }", "class A { class B { } }", false)]
    [InlineData("class A { }", "namespace N; class A { }", false)]
    [InlineData("class A { }", "using B = System.Int32; class A { }", false)]
    [InlineData("class A { public const int P = 1; }", "class A { public const int P = 300; }", false)]   // fits a byte, or not
    [InlineData("enum A { B = 1 }", "enum A { B = 2 }", false)]
    [InlineData("class A { public void M(int a = 1) { } }", "class A { public void M(int a = 2) { } }", false)]
    [InlineData("class A { public string P; }", "#nullable disable\nclass A { public string P; }", false)]
    [InlineData("class A { void M() { } public string P; }", "class A { void M() {\n#nullable disable\n} public string P; }", false)]
    [InlineData("class A { public void M() { } public string P; }", "class A { public void M() {\n#nullable disable\n} public string P; }", false)]
    [InlineData("#if X\nclass A { }\n#endif", "#if !X\nclass A { }\n#endif", false)]
    public void Only_CSharp_a_template_can_see_counts_as_changed(string before, string after, bool same)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);

        Assert.Equal(same, VisibleCSharp.Of(CSharpSyntaxTree.ParseText(before, parse), default) == VisibleCSharp.Of(CSharpSyntaxTree.ParseText(after, parse), default));
    }

    [Fact]
    public void Other_references_or_options_count_as_changed()
    {
        var (_, compilation) = Incremental("One.Name");
        var visible = new VisibleCSharp(compilation, default);

        Assert.Equal(visible, new VisibleCSharp(compilation.Clone(), default));
        Assert.NotEqual(visible, new VisibleCSharp(compilation.RemoveReferences(compilation.References.First()), default));
        Assert.NotEqual(visible, new VisibleCSharp(compilation.WithOptions(compilation.Options.WithNullableContextOptions(NullableContextOptions.Enable)), default));
        Assert.NotEqual(visible, new VisibleCSharp(compilation.RemoveSyntaxTrees(compilation.SyntaxTrees[1]), default));
    }

    [Theory]
    [InlineData("class Other { int a; void M() { a = 1; } }", IncrementalStepRunReason.Unchanged)]
    [InlineData("class Other { public int A; }", IncrementalStepRunReason.Modified)]
    public void Editing_code_inside_a_method_keeps_the_types_that_were_read(string edited, IncrementalStepRunReason expected)
    {
        var (driver, compilation) = Incremental("One.Name");
        var other = compilation.SyntaxTrees[1];
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText(edited, (CSharpParseOptions)other.Options)));

        var step = Assert.Single(driver.GetRunResult().Results[0].TrackedSteps[TemplateCompiler.VisibleCSharpStep]);
        Assert.Equal(expected, Assert.Single(step.Outputs).Reason);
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

    private sealed record Result(string Source, IReadOnlyList<Diagnostic> Template, IReadOnlyList<Diagnostic> CSharp, IReadOnlyList<Diagnostic> Warnings);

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
        var all = output.GetDiagnostics();
        return new Result(source, genDiagnostics, all.Where(d => d.Severity == DiagnosticSeverity.Error).ToList(),
            all.Where(d => d.Severity == DiagnosticSeverity.Warning && d.Location.GetMappedLineSpan().Path.EndsWith("Host.nwui", StringComparison.Ordinal)).ToList());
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
