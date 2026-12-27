using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@code</c> blocks: <c>[Reactive]</c> classes, <c>[NotReactive]</c>, <c>SignalList</c> properties and
/// <c>[Computed]</c>, written by the template compiler by the C# generators' rules. Only what is marked.
/// </summary>
public sealed class TemplateReactiveTests : RendererTest
{
    private static string Text(FakeDomHost.FakeNode? node) => System.Text.RegularExpressions.Regex.Replace(node!.ToHtml(), "<[^>]*>", string.Empty);

    private FakeDomHost.FakeNode? ById(string id) => Dom.Query("p", n => n.Attributes.TryGetValue("id", out var v) && v == id);

    [Fact]
    public void A_reactive_class_in_code_is_reactive_and_its_list_and_computed_follow_it()
    {
        var view = new ReactiveCode();
        App.Mount(view, "#app");
        Assert.Equal("0 of 0", Text(ById("count")));
        Assert.Equal("todo: 0 open", Text(ById("lane")));

        var a = new ReactiveCode.Card(1, "a");
        view.Items.Add(a);
        view.Items.Add(new ReactiveCode.Card(2, "b"));
        view.Board.Cards = new SignalList<ReactiveCode.Card>([a]);
        Assert.Equal("0 of 2", Text(ById("count")));
        Assert.Equal("todo: 1 open", Text(ById("lane")));
        Assert.Equal(2, Dom.QueryAll("li").Count);

        var runs = view.DoneRuns;
        a.Done = true;           // read by both computed properties
        a.Title = "A";           // only the row's text
        a.Draft = "draft";       // [NotReactive]: nothing re-runs
        Assert.Equal("1 of 2", Text(ById("count")));
        Assert.Equal("todo: 0 open", Text(ById("lane")));
        Assert.Equal("A", Text(Dom.QueryAll("li")[0]));
        Assert.Equal(runs + 1, view.DoneRuns);
        Assert.Equal(3, a.Points);
        Assert.Equal(3, a.PointsSignal.Value);

        view.Board.Name = "doing";
        Assert.Equal("doing: 0 open", Text(ById("lane")));
        view.Board.Limits["wip"] = 2;
        Assert.Equal(2, view.Board.Limits["wip"]);
        view.Board.Tags = ["x"];
        Assert.Equal(["x"], view.Board.TagsSignal.Value);

        var note = new ReactiveCode.Lane.Note { Text = "four" };
        Assert.Equal(4, note.Length);
        note.Text = "sixsix";
        Assert.Equal(6, note.Length);
    }

    [Fact]
    public void An_if_on_a_reactive_property_in_code_runs_before_the_bindings_inside_it()
    {
        var view = new ReactiveCode();
        App.Mount(view, "#app");
        Assert.Null(ById("current"));

        var a = new ReactiveCode.Card(1, "a");
        view.Board.Current = a;
        Assert.Equal("a (3)", Text(ById("current")));

        // One batch clears Current and writes the card it held: the @if removes the paragraph first.
        Scheduler.Batch(() =>
        {
            a.Title = "A";
            a.Points = 5;
            view.Board.Current = null;
        });
        Assert.Null(ById("current"));

        Scheduler.Batch(() =>
        {
            view.Board.Current = new ReactiveCode.Card(2, "b");
            a.Title = "unseen";
        });
        Assert.Equal("b (3)", Text(ById("current")));

        view.Board.Current = a;
        Assert.Equal("unseen (5)", Text(ById("current")));
    }

    [Fact]
    public void A_card_removed_in_the_batch_that_edits_it_leaves_the_list_and_the_count_right()
    {
        var view = new ReactiveCode();
        App.Mount(view, "#app");
        var a = new ReactiveCode.Card(1, "a");
        view.Items.Add(a);
        view.Items.Add(new ReactiveCode.Card(2, "b"));

        Scheduler.Batch(() =>
        {
            a.Title = "edited";
            a.Done = true;
            view.Items.Remove(a);
        });

        Assert.Equal(["b"], Dom.QueryAll("li").Select(li => Text(li)).ToArray());
        Assert.Equal("0 of 1", Text(ById("count")));
    }

    [Fact]
    public void A_computed_property_of_a_generic_component_caches_per_instance()
    {
        var box = new ReactiveBox<string>();
        App.Mount(box, "#app");
        Assert.Equal("0", Text(Dom.Query("p")));

        box.Items.Add("x");
        Assert.Equal("1", Text(Dom.Query("p")));
    }

    [Fact]
    public void Only_marked_members_are_implemented_and_a_block_without_them_is_not_parsed()
    {
        var plain = Compile("    public partial int X { get; set; }\n    public int Y { get; set; }");
        Assert.Null(plain.Diagnostic);
        Assert.DoesNotContain("__nwReactive_X", plain.Source);   // no implicit reactivity: the partial stays the app's to implement

        var marked = Compile("    [Reactive] public partial int X { get; set; }");
        Assert.Contains("__nwReactive_X", marked.Source);
    }

    [Fact]
    public void The_cache_holder_is_the_type_that_declares_the_property_with_its_type_parameters()
    {
        var t = TemplateCompiler.Compile(
            "C:\\p\\Box.nwui",
            "@typeparam TItem\n<p></p>\n@code {\n    [Computed] public partial int A { get; }\n    private int ComputeA() => 1;\n" +
            "    public partial class Pair<TLeft, TRight> { [Computed] public partial int B { get; } private int ComputeB() => 2; }\n}\n",
            "App",
            "C:\\p");

        Assert.Null(t.Diagnostic);
        Assert.Contains("((Box<TItem>)__nwHolder).ComputeA()", t.Source);
        Assert.Contains("partial class Pair<TLeft, TRight>", t.Source);
        Assert.Contains("((Pair<TLeft, TRight>)__nwHolder).ComputeB()", t.Source);
    }

    [Theory]
    [InlineData("public partial class C { public partial record class R { [Reactive] public partial int X { get; set; } } }", "partial class C\n{\npartial record R")]
    [InlineData("public partial record R { [Reactive] public partial int X { get; set; } }", "partial record R")]
    [InlineData("public partial class G<T> { [Reactive] public partial T X { get; set; } }", "partial class G<T>")]
    [InlineData("public partial struct S { public partial class C { [Reactive] public partial int X { get; set; } } }", "partial struct S\n{\npartial class C")]
    [InlineData("public partial record struct R { public partial class C { [Reactive] public partial int X { get; set; } } }", "partial record struct R\n{\npartial class C")]
    [InlineData("public partial interface I { public partial class C { [Reactive] public partial int X { get; set; } } }", "partial interface I\n{\npartial class C")]
    public void A_reactive_property_of_a_class_or_record_class_in_the_block_is_written_in_a_part_of_that_type(string code, string part)
    {
        var t = Compile("    " + code);

        Assert.Null(t.Diagnostic);
        Assert.Contains(part, t.Source);
        Assert.Contains("__nwReactive_X", t.Source);
    }

    [Theory]
    [InlineData("[Reactive] public partial record R { public partial int X { get; set; } }", "[Reactive] cannot be put on record 'R'")]
    [InlineData("[Reactive] public partial record struct R { public partial int X { get; set; } }", "[Reactive] cannot be put on record 'R'")]
    [InlineData("[Reactive] public partial struct S { public partial int X { get; set; } }", "[Reactive] cannot be put on struct 'S'")]
    [InlineData("[Reactive] public partial interface I { int X { get; set; } }", "[Reactive] cannot be put on interface 'I'")]
    [InlineData("[Reactive(1)] public partial class C { public partial int X { get; set; } }", "[Reactive] on class 'C' takes no initial value")]
    [InlineData("public partial struct S { [Reactive] public partial int X { get; set; } }", "[Reactive] property 'X' must be in a class or record class, not a struct")]
    [InlineData("public partial record struct S { [Reactive] public partial int X { get; set; } }", "[Reactive] property 'X' must be in a class or record class, not a struct")]
    [InlineData("public partial interface I { [Reactive] public partial int X { get; set; } }", "[Reactive] property 'X' must be in a class or record class, not a interface")]
    [InlineData("[Reactive] public class C { public partial int X { get; set; } }", "[Reactive] class 'C' is in or is 'C', which must be declared partial")]
    [InlineData("public class O { [Reactive] public partial class C { public partial int X { get; set; } } }", "[Reactive] class 'C' is in or is 'O', which must be declared partial")]
    [InlineData("public class O { [Reactive] public partial int X { get; set; } }", "[Reactive] property 'X' is in or is 'O', which must be declared partial")]
    [InlineData("public class O { public int P { get; set; } [Reactive] public partial int X { get; set; } }", "[Reactive] property 'X' is in or is 'O', which must be declared partial")]
    [InlineData("[Reactive] public partial class C { public partial int X { get; } }", "Property 'X' of [Reactive] class 'C' must have a get and a set accessor (init is not supported). Or mark it [NotReactive].")]
    [InlineData("[Reactive] public partial class C { public partial System.Collections.Generic.IList<int> X { get; } }", "Or mark it [NotReactive]")]
    [InlineData("[Reactive] public partial class C { [NotReactive] public partial int X { get; } }", "[NotReactive] property 'X' must have a get accessor and a set or init accessor")]
    [InlineData("[Reactive] public partial class C { public partial SignalList<int> X { get; init; } }", "Property 'X' of [Reactive] class 'C' cannot have an init accessor")]
    [InlineData("[Reactive] public partial class C { public partial SignalList<int>? X { get; set; } }", "Property 'X' of [Reactive] class 'C' cannot be nullable")]
    [InlineData("[Reactive] public partial class C { [Reactive] public partial SignalList<int>? X { get; set; } }", "[Reactive] property 'X' cannot be nullable")]
    [InlineData("[Reactive] public partial class C { [Reactive(1)] public partial SignalList<int> X { get; } }", "[Reactive] collection property 'X' cannot have an initial value")]
    [InlineData("[Reactive] public partial class C { [Reactive] public partial SignalList<int> X { get => null!; } }", "[Reactive] property 'X' must be declared as { get; } or { get; set; } without a body")]
    public void Invalid_reactive_shapes_are_errors_at_the_declaration(string code, string message)
    {
        var t = Compile("    " + code);

        Assert.Equal("NWUI002", t.Diagnostic?.Id);
        Assert.Contains(message, t.Diagnostic!.Message);
        Assert.Equal(2, t.Diagnostic.Lines.Start.Line);   // the line in the template (0-based)
    }

    [Fact]
    public void A_property_the_block_implements_itself_is_left_alone()
    {
        var t = Compile("    [Reactive] public partial class C { public partial int X { get; set; } public partial int X { get => 1; set { } } public partial int Y { get; set; }"
            + " public partial int Z { get; set; } public partial int Z { get { return 1; } set { } } }");

        Assert.Null(t.Diagnostic);
        Assert.DoesNotContain("__nwReactive_X", t.Source);
        Assert.Contains("__nwReactive_Y", t.Source);
        Assert.DoesNotContain("__nwReactive_Z", t.Source);
    }

    [Theory]
    [InlineData("List<int>", "SignalList<int>")]
    [InlineData("System.Collections.Generic.IList<string>", "SignalList<string>")]
    [InlineData("int[]", "SignalList<int>")]
    [InlineData("Dictionary<string, int>", "SignalDictionary<string, int>")]
    [InlineData("global::System.Collections.Generic.IDictionary<string, int>?", "SignalDictionary<string, int>")]
    [InlineData("HashSet<int>", "SignalList<int>, or replace it whole")]
    [InlineData("ObservableCollection<int>", "SignalList<int>")]
    public void A_collection_that_changes_in_place_is_a_warning_naming_the_signal_collection(string type, string suggestion)
    {
        var t = Compile("    [Reactive] public partial class C { public partial " + type + " X { get; set; } }");

        Assert.Null(t.Diagnostic);
        var w = Assert.Single(t.Warnings);
        Assert.Equal("NWUI021", w.Id);
        Assert.Contains("Declare it as " + suggestion + ".", w.Message);
        Assert.Equal("NWUI021", TemplateCompiler.ToDiagnostic(t, w).Id);
        Assert.Contains("__nwReactive_X", t.Source);   // still a signal, replaced whole
    }

    [Theory]
    [InlineData("IReadOnlyList<int>")]
    [InlineData("IEnumerable<int>")]
    [InlineData("KeyValuePair<string, int>")]
    [InlineData("string")]
    [InlineData("Lane.Note")]
    public void Other_types_are_plain_signals_without_a_warning(string type)
    {
        var t = Compile("    [Reactive] public partial class C { public partial " + type + " X { get; set; } }");

        Assert.Null(t.Diagnostic);
        Assert.Empty(t.Warnings);
        Assert.Contains("global::NetWasm.UI.Reactive.Signal<" + type + "> __nwReactive_X", t.Source);
    }

    [Theory]
    [InlineData("SignalList<int>", "global::NetWasm.UI.Reactive.SignalList<int> __nwReactive_X = new()")]
    [InlineData("NetWasm.UI.Reactive.SignalDictionary<string, int>", "global::NetWasm.UI.Reactive.SignalDictionary<string, int> __nwReactive_X = new()")]
    public void Signal_collections_are_created_behind_the_property(string type, string field)
    {
        var settable = Compile("    [Reactive] public partial class C { public partial " + type + " X { get; set; } }");
        var component = Compile("    [Reactive] public partial " + type + " X { get; }");

        Assert.Contains(field, settable.Source);
        Assert.Contains(".ReplaceAll(value", settable.Source);
        Assert.Contains(field, component.Source);

        // Settable with its own [Reactive]: created in a [Reactive] class, a signal that holds one anywhere else.
        var marked = Compile("    [Reactive] public partial class C { [Reactive] public partial " + type + " X { get; set; } }");
        var plainClass = Compile("    public partial class C { [Reactive] public partial " + type + " X { get; set; } }");
        Assert.Contains(field, marked.Source);
        Assert.Contains("global::NetWasm.UI.Reactive.Signal<" + type + "> __nwReactive_X", plainClass.Source);
    }

    [Fact]
    public void A_property_named_with_a_keyword_keeps_its_at_sign()
    {
        var t = Compile("    [Reactive] public partial class C { public partial int @class { get; set; } public partial SignalList<int> @params { get; } [NotReactive] public partial int @event { get; set; } }");

        Assert.Null(t.Diagnostic);
        Assert.Contains("public partial int @class", t.Source);
        Assert.Contains("> classSignal =>", t.Source);
        Assert.Contains("public partial SignalList<int> @params", t.Source);
        Assert.Contains("public partial int @event", t.Source);
    }

    [Theory]
    [InlineData("[Computed] public int X => 1;", "must be partial with its formula in a method")]
    [InlineData("[NetWasm.UI.Reactive.ComputedAttribute] public int X => 1;", "must be partial with its formula in a method")]
    [InlineData("[Computed] public partial int X { get; set; }", "has only a getter, with no body")]
    [InlineData("[Computed] public partial int X { get => 1; }", "has only a getter, with no body")]
    [InlineData("[Computed] public static partial int X { get; } private static int ComputeX() => 1;", "can't be static")]
    [InlineData("[Computed] public partial int X { get; } public partial int X => 1; private int ComputeX() => 1;", "already has an implementation")]
    [InlineData("[Computed] public partial int X { get; }", "needs its formula in a parameterless instance method named 'ComputeX' in the same @code declaration")]
    [InlineData("[Computed] public partial int X { get; } private int ComputeX(int a) => a;", "named 'ComputeX'")]
    [InlineData("[Computed] public partial int X { get; } private static int ComputeX() => 1;", "named 'ComputeX'")]
    [InlineData("[Computed] public partial int X { get; } private int ComputeX<T>() => 1;", "named 'ComputeX'")]
    [InlineData("public partial record R { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in record 'R'")]
    [InlineData("public partial record struct R { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in a struct")]
    [InlineData("public partial struct S { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in a struct")]
    [InlineData("public partial interface I { [Computed] public partial int X { get; } }", "can't be in interface 'I'")]
    [InlineData("public class O { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } }", "[Computed] property 'X' is in or is 'O', which must be declared partial")]
    [InlineData("public class O { [Reactive] public partial int Y { get; set; } [Computed] public partial int X { get; } private int ComputeX() => 1; }", "[Computed] property 'X' is in or is 'O'")]
    [InlineData("public class O { public int P { get; set; } [Computed] public partial int X { get; } private int ComputeX() => 1; }", "[Computed] property 'X' is in or is 'O'")]
    public void Invalid_computed_properties_are_errors_at_the_declaration(string code, string message)
    {
        var t = Compile("    " + code);

        Assert.Equal("NWUI024", t.Diagnostic?.Id);
        Assert.Contains(message, t.Diagnostic!.Message);
        Assert.Equal(2, t.Diagnostic.Lines.Start.Line);
        Assert.Equal("NWUI024", TemplateCompiler.ToDiagnostic(t).Id);
    }

    [Fact]
    public void A_type_with_nothing_marked_needs_no_partial()
    {
        var t = Compile("    public class Plain { public int X { get; set; } public class Inner { public int Y => 1; } }\n    [Reactive] public partial int Z { get; set; }");

        Assert.Null(t.Diagnostic);
    }

    [Theory]
    [InlineData("[NetWasm.UI.Reactive.Reactive]")]
    [InlineData("[R::Reactive]")]
    [InlineData("[ReactiveAttribute]")]
    [InlineData("[System.Serializable, Reactive]")]
    public void A_reactive_class_is_found_however_the_attribute_is_written(string attribute)
    {
        // By name, without a semantic model: qualified, alias-qualified (a namespace alias), with its suffix, or after
        // another attribute in the same list.
        var t = Compile("    " + attribute + " public partial class C { public partial int X { get; set; } }");

        Assert.Null(t.Diagnostic);
        Assert.Contains("__nwReactive_X", t.Source);
    }

    [Fact]
    public void A_class_with_other_attributes_only_is_not_reactive()
    {
        var t = Compile("    [System.Serializable] public partial class C { public partial int X { get; set; } [Reactive] public partial int Y { get; set; } }");

        Assert.Null(t.Diagnostic);
        Assert.DoesNotContain("__nwReactive_X", t.Source);
        Assert.Contains("__nwReactive_Y", t.Source);
    }

    [Theory]
    [InlineData("SignalList<int>", "List", "global::NetWasm.UI.Reactive.SignalList<int>")]
    [InlineData("SignalDictionary<string, int>", "Dictionary", "global::NetWasm.UI.Reactive.SignalDictionary<string, int>")]
    [InlineData("Col::List<int>", "Mutable", "SignalList<int>")]
    [InlineData("ICollection<int>", "Mutable", "SignalList<int>")]
    [InlineData("Collection<int>", "Mutable", "SignalList<int>")]
    [InlineData("IDictionary<string, int>", "Mutable", "SignalDictionary<string, int>")]
    [InlineData("SortedDictionary<string, int>", "Mutable", "SignalDictionary<string, int>")]
    [InlineData("ISet<int>", "Mutable", "SignalList<int>, or replace it whole")]
    [InlineData("SortedSet<int>", "Mutable", "SignalList<int>, or replace it whole")]
    [InlineData("Queue<int>", "Mutable", "SignalList<int>, or replace it whole")]
    [InlineData("Stack<int>", "Mutable", "SignalList<int>, or replace it whole")]
    [InlineData("LinkedList<int>", "Mutable", "SignalList<int>, or replace it whole")]
    [InlineData("SignalList<int, int>", "None", "")]
    [InlineData("List", "None", "")]
    [InlineData("int", "None", "")]
    public void The_template_compiler_classifies_a_collection_by_its_name_and_number_of_type_arguments(string type, string kind, string named)
    {
        var info = TemplateReactive.Classify(SyntaxFactory.ParseTypeName(type));

        Assert.Equal(kind, info.Kind.ToString());
        Assert.Equal(named, (info.Kind == CollectionKind.Mutable ? info.Suggestion : info.Backing) ?? string.Empty);
    }

    private static CompiledTemplate Compile(string code) =>
        TemplateCompiler.Compile("C:\\p\\T.nwui", "<p></p>\n@code {\n" + code + "\n}\n", "App", "C:\\p");
}
