using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

[Reactive]
public partial class ModelAddress
{
    public partial string Street { get; set; }

    public partial string City { get; set; }

    public void MoveTo(string street, string city)
    {
        Street = street;
        City = city;
    }
}

[Reactive]
public partial class ModelTodo
{
    public ModelTodo(int id, string title)
    {
        Id = id;
        Title = title;
        Home = new ModelAddress();
        Scores = [];
    }

    public int Id { get; }

    public partial string Title { get; set; }

    public partial bool Done { get; set; }

    [Reactive(5)] public partial int Priority { get; set; }

    [NotReactive] public partial string? Draft { get; set; }

    [NotReactive] public partial string? Origin { get; init; }

    public partial ModelAddress Home { get; set; }

    public partial SignalList<string> Tags { get; set; }

    public partial SignalDictionary<string, string> Meta { get; set; }

    public partial IReadOnlyList<int> Scores { get; set; }

    public partial SignalList<ModelTodo> Children { get; }

    public partial SignalDictionary<string, int> Counts { get; }

    public static partial int Created { get; set; }

    [Computed] public partial int DoneChildren { get; }

    private int ComputeDoneChildren() => Children.Count(c => c.Done);

    public void Toggle() => Done = !Done;

    public bool Ready => Done && Title.Length > 0;
}

[Reactive]
public partial class ModelBox<T>
{
    public partial T? Value { get; set; }

    public partial SignalList<T> Items { get; }
}

public partial class ModelOuter
{
    [Reactive]
    public partial class Inner
    {
        public partial string Name { get; set; }

        internal partial string Secret { get; private set; }

        public void Reveal(string secret) => Secret = secret;
    }
}

public partial class ModelPropertyLevel
{
    // Property-level [Reactive] on a getter-only SignalList: the list is created behind it (an error before).
    [Reactive] public partial SignalList<string> Lines { get; }

    [Reactive] public partial SignalDictionary<string, int> Totals { get; }

    // Settable: as before, a Signal<T> with its NameSignal.
    [Reactive] public partial IReadOnlyList<string> Snapshot { get; set; }
}

[Reactive]
public partial class ModelShelf
{
    public partial string Name { get; set; }

    public partial SignalList<ModelTodo> Books { get; set; }
}

[Reactive]
public partial class ModelContact
{
    public partial ModelAddress? Address { get; set; }
}

// Property-level [Reactive] on settable signal collections of a [Reactive] class: created, as without the attribute.
[Reactive]
public partial class ModelMarked
{
    [Reactive] public partial SignalList<string> Tags { get; set; }

    [Reactive] public partial SignalDictionary<string, int> Counts { get; set; }
}

// Names that are C# keywords.
[Reactive]
public partial class ModelKeywords
{
    public partial string @class { get; set; }

    [Reactive(3)] public partial int @int { get; set; }

    public partial SignalList<int> @params { get; set; }

    [NotReactive] public partial string? @event { get; set; }
}

[JsonSerializable(typeof(ModelAddress))]
internal sealed partial class ModelJson : JsonSerializerContext;

/// <summary>[Reactive] on classes, [NotReactive], SignalList and SignalDictionary properties, and the diagnostics.</summary>
public sealed class ReactiveClassTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private string Items() =>
        string.Join(",", Dom.QueryAll("li").Select(li => System.Text.RegularExpressions.Regex.Replace(li.ToHtml(), "<[^>]*>", string.Empty)));

    [Fact]
    public void Every_partial_property_is_reactive_and_has_its_signal()
    {
        var todo = new ModelTodo(1, "Milk");
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(todo.Title + todo.Done + todo.Priority));

        todo.Title = "Eggs";
        todo.Toggle();
        todo.Priority = 1;
        todo.Title = "Eggs";   // equal: nothing

        Assert.Equal(["MilkFalse5", "EggsFalse5", "EggsTrue5", "EggsTrue1"], seen);
        Signal<string> title = todo.TitleSignal;
        title.Value = "Bread";
        Assert.Equal("Bread", todo.Title);
    }

    [Fact]
    public void Not_reactive_properties_are_plain()
    {
        var todo = new ModelTodo(1, "a") { Origin = "import" };
        var runs = 0;
        _ = new Effect(() => { runs++; _ = todo.Draft; _ = todo.Origin; });

        todo.Draft = "x";

        Assert.Equal(1, runs);
        Assert.Equal("x", todo.Draft);
        Assert.Equal("import", todo.Origin);
    }

    [Fact]
    public void Nested_reactive_objects_track_each_level_separately()
    {
        var todo = new ModelTodo(1, "a");
        var cityReads = 0;
        _ = new Effect(() => { cityReads++; _ = todo.Home.City; });

        todo.Title = "b";                         // another property: no re-run
        todo.Home.Street = "1 Main St";           // another property of the address: no re-run
        Assert.Equal(1, cityReads);

        todo.Home.MoveTo("2 High St", "Oslo");    // a method writing through the setters
        Assert.Equal(2, cityReads);

        todo.Home = new ModelAddress { City = "Bergen" };   // the address replaced whole
        Assert.Equal(3, cityReads);
        Assert.Equal("Bergen", todo.Home.City);
    }

    [Fact]
    public void Plain_and_computed_members_track_through_the_properties_they_read()
    {
        var todo = new ModelTodo(1, "a");
        var ready = new List<bool>();
        var done = new List<int>();
        _ = new Effect(() => ready.Add(todo.Ready));
        _ = new Effect(() => done.Add(todo.DoneChildren));

        todo.Done = true;
        todo.Title = "";
        todo.Children.Add(new ModelTodo(2, "c"));
        todo.Children[0].Done = true;

        Assert.Equal([false, true, false], ready);
        Assert.Equal([0, 1], done);   // adding an undone child changes nothing it computes
    }

    [Fact]
    public void Signal_collections_are_created_once_behind_their_properties_and_track_in_place_changes()
    {
        var todo = new ModelTodo(1, "a");
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(string.Join("|", todo.Tags) + "/" + (todo.Meta.TryGetValue("k", out var v) ? v : "-")));

        todo.Tags.Add("x");
        todo.Meta["k"] = "1";
        todo.Meta["other"] = "2";   // another key: the reader of "k" does not re-run

        Assert.Equal(["/-", "x/-", "x/1"], seen);
        Assert.Same(todo.Children, todo.Children);
        Assert.Same(todo.Counts, todo.Counts);
        todo.Counts["x"] = 1;
        Assert.Equal(1, todo.Counts["x"]);
    }

    [Fact]
    public void A_read_only_collection_is_a_plain_signal_replaced_whole()
    {
        var todo = new ModelTodo(1, "a");
        var sums = new List<int>();
        _ = new Effect(() => sums.Add(todo.Scores.Sum()));

        todo.Scores = [1, 2];

        Assert.Equal([0, 3], sums);
        Assert.IsAssignableFrom<IReadOnlySignal<IReadOnlyList<int>>>(todo.ScoresSignal);
    }

    [Fact]
    public void Assigning_a_collection_copies_it_into_the_same_reactive_collection()
    {
        var todo = new ModelTodo(1, "a");
        var tags = todo.Tags;
        var runs = 0;
        _ = new Effect(() => { runs++; _ = todo.Tags.Count; });

        var assigned = new SignalList<string>(["p", "q"]);
        todo.Tags = assigned;
        Assert.Same(tags, todo.Tags);
        Assert.Equal(["p", "q"], todo.Tags);
        Assert.Equal(2, runs);

        assigned.Add("r");   // the assigned list itself is not watched
        Assert.Equal(2, todo.Tags.Count);
        Assert.Equal(2, runs);

        var meta = todo.Meta;
        todo.Meta = new SignalDictionary<string, string> { ["a"] = "b" };
        Assert.Same(meta, todo.Meta);
        Assert.Equal("b", todo.Meta["a"]);
        Assert.Throws<ArgumentNullException>(() => todo.Tags = null!);
        Assert.Throws<ArgumentNullException>(() => todo.Meta = null!);
    }

    [Fact]
    public void Statics_generics_nested_classes_and_accessor_modifiers_work()
    {
        ModelTodo.Created = 3;
        Assert.Equal(3, ModelTodo.Created);

        var box = new ModelBox<int>();
        var seen = new List<int>();
        _ = new Effect(() => seen.Add(box.Value + box.Items.Count));
        box.Value = 2;
        box.Items.Add(5);
        Assert.Equal([0, 2, 3], seen);

        var inner = new ModelOuter.Inner { Name = "n" };
        Assert.Equal("n", inner.NameSignal.Value);
        inner.Reveal("s");
        IReadOnlySignal<string> secret = inner.SecretSignal;   // a private setter: the signal is read-only outside
        Assert.Equal("s", secret.Value);
    }

    [Fact]
    public void Property_level_reactive_on_a_getter_only_signal_collection_creates_it()
    {
        var m = new ModelPropertyLevel();
        Assert.Same(m.Lines, m.Lines);
        m.Lines.Add("a");
        m.Totals["x"] = 1;
        Assert.Equal(["a"], m.Lines);
        Assert.Equal(1, m.Totals["x"]);

        IReadOnlySignal<IReadOnlyList<string>> snapshot = m.SnapshotSignal;   // unchanged shape
        m.Snapshot = ["a"];
        Assert.Equal(["a"], snapshot.Value);
    }

    [Fact]
    public void A_page_over_a_reactive_model_updates_only_what_changed()
    {
        var root = new ModelTodo(0, "root");
        root.Children.Add(new ModelTodo(1, "a"));
        root.Children.Add(new ModelTodo(2, "b"));
        var titleBinds = 0;
        App.Mount(new Host(() => Ul(Each(() => root.Children, t => t.Id, t => Li(Text(() =>
        {
            titleBinds++;
            return t.Title + (t.Done ? "!" : "");
        }))))), "#app");
        Assert.Equal(2, titleBinds);

        root.Children[1].Done = true;
        Assert.Equal(3, titleBinds);
        Assert.Equal("a,b!", Items());

        root.Children.Insert(0, new ModelTodo(3, "c"));
        Assert.Equal(4, titleBinds);
        Assert.Equal("c,a,b!", Items());
    }

    [Fact]
    public void A_reactive_class_list_takes_batched_adds_an_assignment_and_item_edits()
    {
        var shelf = new ModelShelf { Name = "fiction" };
        App.Mount(new Host(() => Div(
            H2(Text(() => shelf.Name + " (" + shelf.Books.Count.ToString() + ")")),
            Ul(Each(() => shelf.Books, b => b.Id, b => Li(Text(() => b.Title)))))), "#app");
        var batches = Dom.BatchCount;

        Scheduler.Batch(() =>
        {
            shelf.Books.Add(new ModelTodo(1, "a"));
            shelf.Books.Add(new ModelTodo(2, "b"));
            shelf.Name = "novels";
        });
        Assert.Equal("a,b", Items());
        Assert.Contains("novels (2)", Dom.Html);
        Assert.Equal(1, Dom.BatchCount - batches);

        // A fetched list assigned whole: copied in, diffed once by key.
        var keep = shelf.Books[1];
        shelf.Books = new SignalList<ModelTodo>([keep, new(3, "c"), new(4, "d")]);
        Assert.Equal("b,c,d", Items());
        Assert.Contains("novels (3)", Dom.Html);

        Scheduler.Batch(() =>
        {
            keep.Title = "B";
            shelf.Books[1].Title = "C";
            shelf.Books.RemoveAt(2);
        });
        Assert.Equal("B,C", Items());
    }

    [Fact]
    public void A_guard_on_a_reactive_property_runs_before_the_bindings_it_guards()
    {
        // The @if (Show) that tests the reactive property decides first, so the bindings inside never read a null
        // address, also when one batch both clears it and writes the old object's members.
        var contact = new ModelContact { Address = new ModelAddress { Street = "Main", City = "Oslo" } };
        App.Mount(new Host(() => Div(new Show(() => contact.Address != null,
            () => P(Text(() => contact.Address!.City + ", " + contact.Address!.Street))))), "#app");
        Assert.Contains("Oslo, Main", Dom.Html);

        var old = contact.Address!;
        contact.Address = null;
        Assert.DoesNotContain("Oslo", Dom.Html);

        Scheduler.Batch(() =>
        {
            contact.Address = new ModelAddress { Street = "High", City = "Bergen" };
            old.City = "gone";
        });
        Assert.Contains("Bergen, High", Dom.Html);

        Scheduler.Batch(() =>
        {
            var current = contact.Address!;
            current.City = "Tromso";
            contact.Address = null;
        });
        Assert.DoesNotContain("<p>", Dom.Html);

        contact.Address = old;
        Assert.Contains("gone, Main", Dom.Html);
    }

    [Fact]
    public void A_row_removed_in_the_batch_that_edits_its_item_does_not_bind_again()
    {
        // The list's replay goes before the rows' bindings: the removed row is gone before its edit would re-run it.
        var shelf = new ModelShelf();
        shelf.Books.Add(new ModelTodo(1, "a"));
        shelf.Books.Add(new ModelTodo(2, "b"));
        var runs = new Dictionary<int, int>();
        App.Mount(new Host(() => Ul(Each(() => shelf.Books, b => b.Id, b => Li(Text(() =>
        {
            runs[b.Id] = runs.GetValueOrDefault(b.Id) + 1;
            return b.Title;
        }))))), "#app");
        Assert.Equal(1, runs[1]);

        var gone = shelf.Books[0];
        Scheduler.Batch(() =>
        {
            gone.Title = "edited";
            shelf.Books.RemoveAt(0);
            shelf.Books[0].Title = "B";
        });

        Assert.Equal("B", Items());
        Assert.Equal(1, runs[1]);
        Assert.Equal(2, runs[2]);

        gone.Title = "again";
        Assert.Equal(1, runs[1]);
    }

    [Fact]
    public void Removing_from_a_reactive_class_list_in_a_handler_and_clearing_it_update_the_rows()
    {
        var shelf = new ModelShelf();
        for (var i = 1; i <= 5; i++)
        {
            shelf.Books.Add(new ModelTodo(i, "b" + i.ToString()));
        }

        App.Mount(new Host(() => Div(
            Button("drop", OnClick(() =>
            {
                shelf.Books.RemoveAt(4);
                shelf.Books.Remove(shelf.Books[0]);
            })),
            P(Text(() => shelf.Books.Count.ToString() + " books")),
            Ul(Each(() => shelf.Books, b => b.Id, b => Li(Text(() => b.Title)))))), "#app");

        Fire(Dom.Query("button")!, "click");
        Assert.Equal("b2,b3,b4", Items());
        Assert.Contains("3 books", Dom.Html);

        shelf.Books.Clear();
        Assert.Equal("", Items());
        Assert.Contains("0 books", Dom.Html);

        shelf.Books.Add(new ModelTodo(9, "again"));
        Assert.Equal("again", Items());
    }

    [Fact]
    public void A_settable_signal_collection_with_its_own_reactive_in_a_reactive_class_is_created()
    {
        var model = new ModelMarked();
        var tags = model.Tags;
        Assert.Empty(tags);
        Assert.Empty(model.Counts);

        var runs = 0;
        using var effect = new Effect(() =>
        {
            _ = model.Tags.Count;
            runs++;
        });
        model.Tags.Add("a");
        Assert.Equal(2, runs);

        // Assigning copies into the same list, so the effect stays subscribed.
        model.Tags = new SignalList<string> { "b", "c" };
        Assert.Same(tags, model.Tags);
        Assert.Equal(["b", "c"], model.Tags);
        Assert.Equal(3, runs);
    }

    [Fact]
    public void Properties_named_with_a_keyword_work()
    {
        var model = new ModelKeywords { @class = "wide", @event = "click" };
        model.@params.Add(1);
        model.classSignal.Value = "narrow";

        Assert.Equal("narrow", model.@class);
        Assert.Equal(3, model.@int);
        Assert.Equal(3, model.intSignal.Value);
        Assert.Equal([1], model.@params);
        Assert.Equal("click", model.@event);
    }

    // What docs/reactivity.md says about JSON.
    [Fact]
    public void A_json_context_writes_the_declared_properties_only_and_reflection_the_signals_too()
    {
        var model = new ModelAddress { Street = "Main", City = "Lund" };

        var json = JsonSerializer.Serialize(model, ModelJson.Default.ModelAddress);
        Assert.Equal("""{"Street":"Main","City":"Lund"}""", json);
        Assert.Equal("Lund", JsonSerializer.Deserialize(json, ModelJson.Default.ModelAddress)!.City);

        Assert.Contains("\"StreetSignal\":", JsonSerializer.Serialize(model));
    }

    // --- Diagnostics ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("[Reactive] public partial record R { public partial int X { get; set; } }", "record 'R'")]
    [InlineData("[Reactive] public partial record class R { public partial int X { get; set; } }", "record 'R'")]
    [InlineData("public partial record Base; [Reactive] public partial record R : Base { public partial int X { get; set; } }", "record 'R'")]
    [InlineData("[Reactive] public partial record struct R { public partial int X { get; set; } }", "record 'R'")]
    [InlineData("[Reactive] public partial struct S { public partial int X { get; set; } }", "struct 'S'")]
    public void Records_and_structs_cannot_be_reactive(string code, string what)
    {
        var d = Run("using NetWasm.UI.Reactive; " + code);
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[Reactive] cannot be put on " + what) && x.GetMessage().Contains("Make it a partial class"));
    }

    [Fact]
    public void The_class_and_the_classes_around_it_must_be_partial()
    {
        var d = Run("using NetWasm.UI.Reactive; public class Outer { [Reactive] public partial class C { public partial int X { get; set; } } } [Reactive] public class D { }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[Reactive] class 'C' is in or is 'Outer', which must be declared partial"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[Reactive] class 'D' is in or is 'D', which must be declared partial"));
    }

    [Fact]
    public void A_reactive_class_takes_no_initial_value()
    {
        var d = Run("using NetWasm.UI.Reactive; [Reactive(1)] public partial class C { public partial int X { get; set; } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[Reactive] on class 'C' takes no initial value"));
    }

    [Fact]
    public void A_getter_only_or_init_property_that_is_not_a_signal_collection_is_an_error()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            [Reactive] public partial class C { public partial int X { get; } public partial int Y { get; init; } public partial IList<int> Z { get; } }
            """);
        Assert.Equal(3, d.Count(x => x.Id == "NWUI020" && x.GetMessage().Contains("Or mark it [NotReactive]")));
    }

    [Fact]
    public void A_not_reactive_property_needs_both_accessors_and_no_body()
    {
        var d = Run("""
            using NetWasm.UI.Reactive;
            [Reactive] public abstract partial class C
            {
                [NotReactive] public partial int X { get; }
                [NotReactive] public abstract partial int Y { get; set; }
            }
            """);
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[NotReactive] property 'X' must have a get accessor and a set or init accessor"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[NotReactive] property 'Y' cannot be abstract or extern"));
    }

    [Fact]
    public void A_collection_property_with_an_init_accessor_or_no_getter_is_an_error()
    {
        var d = Run("""
            using NetWasm.UI.Reactive;
            [Reactive] public partial class C { public partial SignalList<int> X { get; init; } public partial SignalList<int> Y { set; } }
            """);
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'X' of [Reactive] class 'C' cannot have an init accessor"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'Y' of [Reactive] class 'C' must have a get accessor"));
    }

    [Fact]
    public void A_collection_that_changes_in_place_is_a_warning_naming_the_signal_collection()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic; using System.Collections.ObjectModel;
            [Reactive] public partial class C
            {
                public partial List<int> A { get; set; }
                public partial Dictionary<string, int> B { get; set; }
                public partial int[] C2 { get; set; }
                public partial HashSet<int> D { get; set; }
                public partial IList<int> E { get; set; }
                public partial IDictionary<string, int> F { get; set; }
                public partial ObservableCollection<int> G { get; set; }
                public partial IReadOnlyList<int> H { get; set; }
                public partial IEnumerable<int> I { get; set; }
                public partial IReadOnlyDictionary<string, int> J { get; set; }
                public partial KeyValuePair<string, int> K { get; set; }
            }
            """);
        var warnings = d.Where(x => x.Id == "NWUI021").Select(x => x.GetMessage()).ToList();
        Assert.Equal(7, warnings.Count);
        Assert.Contains(warnings, m => m.Contains("'A' of [Reactive] class 'C' is a System.Collections.Generic.List<int>") && m.Contains("Declare it as SignalList<int>."));
        Assert.Contains(warnings, m => m.Contains("'B'") && m.Contains("Declare it as SignalDictionary<string, int>."));
        Assert.Contains(warnings, m => m.Contains("'C2'") && m.Contains("Declare it as SignalList<int>."));
        Assert.Contains(warnings, m => m.Contains("'D'") && m.Contains("Declare it as SignalList<int>, or replace it whole."));
        Assert.Contains(warnings, m => m.Contains("'E'") && m.Contains("Declare it as SignalList<int>."));
        Assert.Contains(warnings, m => m.Contains("'F'") && m.Contains("Declare it as SignalDictionary<string, int>."));
        Assert.Contains(warnings, m => m.Contains("'G'") && m.Contains("Declare it as SignalList<int>."));
        Assert.All(d, x => Assert.Equal(DiagnosticSeverity.Warning, x.Severity));
    }

    [Theory]
    [InlineData("[Reactive] public partial class C { public partial SignalList<int>? X { get; set; } }", "Declare it as SignalList<int>;")]
    [InlineData("[Reactive] public partial class C { public partial SignalDictionary<string, int>? X { get; } }", "Declare it as SignalDictionary<string, int>;")]
    [InlineData("[Reactive] public partial class C { [Reactive] public partial SignalList<int>? X { get; set; } }", "Declare it as SignalList<int>;")]
    [InlineData("public partial class C { [Reactive] public partial SignalList<int>? X { get; } }", "Declare it as SignalList<int>;")]
    public void A_nullable_signal_collection_is_an_error(string code, string declare)
    {
        var d = Run("using NetWasm.UI.Reactive; " + code);
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'X'") && x.GetMessage().Contains("cannot be nullable") && x.GetMessage().Contains(declare));
    }

    [Fact]
    public void A_nullable_signal_collection_with_a_signal_of_its_own_still_compiles()
    {
        // Settable, in a class that isn't [Reactive]: a Signal<SignalList<int>?>, which can hold null, as before.
        Assert.Empty(Run("using NetWasm.UI.Reactive; public partial class C { [Reactive] public partial SignalList<int>? X { get; set; } public int Items => XSignal.Value?.Count ?? 0; }"));
    }

    [Fact]
    public void Property_level_reactive_in_types_and_namespaces_named_with_keywords_compiles()
    {
        Assert.Empty(Run("""
            using NetWasm.UI.Reactive;
            namespace App.@public;
            public partial class @class<@in>
            {
                [Reactive] public partial @in? @base { get; set; }
                [Reactive] public partial SignalList<@in> @this { get; }
            }
            """));
    }

    [Fact]
    public void A_settable_collection_with_its_own_reactive_in_a_reactive_class_takes_no_initial_value()
    {
        var d = Run("using NetWasm.UI.Reactive; [Reactive] public partial class C { [Reactive(null)] public partial SignalList<int> X { get; set; } [Reactive] public partial SignalList<int> Y { get; init; } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'X' cannot have an initial value"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'Y' cannot have an init accessor"));
    }

    [Fact]
    public void Property_level_collection_shapes_are_checked()
    {
        var d = Run("""
            using NetWasm.UI.Reactive;
            public abstract partial class P
            {
                [Reactive(1)] public partial SignalList<int> Initial { get; }
                [Reactive] public abstract partial SignalList<int> Abstract { get; }
                [Reactive] public SignalList<int> NotPartial { get; }
                [Reactive] public partial SignalList<int> Both { get; set; }
            }
            """);
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[Reactive] collection property 'Initial' cannot have an initial value"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'Abstract' cannot be abstract or extern"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'NotPartial' must be declared partial"));
        Assert.DoesNotContain(d, x => x.GetMessage().Contains("'Both'"));   // settable: a Signal<SignalList<int>>, as before
    }

    [Fact]
    public void Valid_classes_compile_without_diagnostics()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            namespace N;
            [Reactive] public partial class C<T>
            {
                public partial T Value { get; set; }
                public partial SignalList<T> Items { get; set; }
                public partial SignalDictionary<string, T> Map { get; private set; }
                public static partial SignalList<int> Shared { get; }
                public partial IReadOnlyDictionary<string, T> View { get; set; }
                [NotReactive] public partial string? Draft { get; set; }
                [Reactive(2)] public partial int Count { get; set; }
                [Computed] public partial int Twice { get; }
                internal partial string Internal { get; private set; }
                public int Plain { get; set; }
                public partial int Implemented { get; set; }
                public partial int Implemented { get => 1; set { } }
                private int ComputeTwice() => Count * 2;
            }
            [Reactive] public partial class Empty { public int Plain { get; set; } }
            public partial class Outer<TOuter> { [Reactive] internal partial class @event { public partial TOuter Value { get; set; } } }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void A_class_with_nothing_to_implement_adds_no_file_and_running_twice_reuses_the_first_result()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using NetWasm.UI.Reactive;
            [Reactive] public partial class Model { public partial int X { get; set; } public partial SignalList<int> Y { get; } }
            [Reactive] public partial class Nothing { public int Plain { get; set; } }
            """, path: "C:\\p\\S.cs");
        var compilation = CSharpCompilation.Create("T", [tree], References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ReactiveClassGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        var first = driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).ToList();

        // An unrelated edit: the result compares equal to the last one, so nothing is generated again.
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Other { }", path: "C:\\p\\O.cs")));
        var result = driver.GetRunResult();

        Assert.Single(first);   // Model only
        Assert.Equal(first, result.GeneratedTrees.Select(t => t.ToString()).ToList());
        Assert.All(result.Results[0].TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs), o =>
            Assert.Contains(o.Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged }));
    }

    [Fact]
    public void Property_level_getter_only_collections_are_created_behind_the_property()
    {
        // In a class that isn't [Reactive]: ReactiveGenerator, not ReactiveClassGenerator, implements them. Without
        // it each would be the compiler's error for a partial property with no implementation.
        var d = Run("""
            using NetWasm.UI.Reactive;
            public partial class P
            {
                [Reactive] public partial SignalList<int> Lines { get; }
                [Reactive] internal partial SignalDictionary<string, int> Map { get; }
            }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Partial_properties_with_bodies_and_indexers_of_a_reactive_class_are_left_alone()
    {
        // An implementing declaration with no definition is the compiler's error, not one the generator adds to with a
        // second implementation; an indexer isn't a property the generator implements.
        var tree = CSharpSyntaxTree.ParseText("""
            using NetWasm.UI.Reactive;
            [Reactive] public partial class C
            {
                public partial int A { get => 1; set { } }
                public partial int B => 2;
                public partial int D { get { return 3; } }
                public int this[int i] => i;
                public partial int X { get; set; }
            }
            """, path: "C:\\p\\S.cs");
        var compilation = CSharpCompilation.Create("T", [tree], References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var run = CSharpGeneratorDriver.Create([new ReactiveClassGenerator().AsSourceGenerator()]).RunGenerators(compilation).GetRunResult();

        Assert.Empty(run.Diagnostics);
        var generated = Assert.Single(run.GeneratedTrees).ToString();
        Assert.Contains(" int X", generated);
        Assert.DoesNotContain(" int A", generated);
        Assert.DoesNotContain(" int B", generated);
        Assert.DoesNotContain(" int D", generated);
        Assert.DoesNotContain("this[", generated);
    }

    [Theory]
    [InlineData("List<int>", "SignalList<int>.")]
    [InlineData("IList<int>", "SignalList<int>.")]
    [InlineData("ICollection<int>", "SignalList<int>.")]
    [InlineData("Collection<int>", "SignalList<int>.")]
    [InlineData("ObservableCollection<int>", "SignalList<int>.")]
    [InlineData("Dictionary<string, int>", "SignalDictionary<string, int>.")]
    [InlineData("IDictionary<string, int>", "SignalDictionary<string, int>.")]
    [InlineData("SortedDictionary<string, int>", "SignalDictionary<string, int>.")]
    [InlineData("ISet<int>", "SignalList<int>, or replace it whole.")]
    [InlineData("HashSet<int>", "SignalList<int>, or replace it whole.")]
    [InlineData("SortedSet<int>", "SignalList<int>, or replace it whole.")]
    [InlineData("Queue<int>", "SignalList<int>, or replace it whole.")]
    [InlineData("Stack<int>", "SignalList<int>, or replace it whole.")]
    [InlineData("LinkedList<int>", "SignalList<int>, or replace it whole.")]
    public void Each_collection_that_changes_in_place_names_the_signal_collection_to_use(string type, string suggestion)
    {
        var d = Run("using NetWasm.UI.Reactive; using System.Collections.Generic; using System.Collections.ObjectModel; [Reactive] public partial class C { public partial " + type + " A { get; set; } }");
        var warning = Assert.Single(d);
        Assert.Equal("NWUI021", warning.Id);
        Assert.Contains("Declare it as " + suggestion, warning.GetMessage());
    }

    [Theory]
    [InlineData("public partial SignalList<int> X { get; } = new();", "without a body or initializer")]
    [InlineData("public partial SignalList<int> X => new();", "without a body or initializer")]
    [InlineData("public abstract partial SignalList<int> X { get; }", "cannot be abstract or extern")]
    [InlineData("public extern partial SignalList<int> X { get; }", "cannot be abstract or extern")]
    [InlineData("public partial SignalList<int> X { get { return null!; } }", "without a body; the generator implements it")]
    [InlineData("public partial SignalList<int> X { get => null!; }", "without a body; the generator implements it")]
    [InlineData("public partial SignalList<int> X { get; init; }", "cannot have an init accessor")]
    [InlineData("public partial SignalList<int> X { set; }", "must have a get accessor")]
    public void A_collection_property_the_generator_cannot_implement_is_refused(string code, string error)
    {
        // Called directly: the template compiler passes @code declarations here that the C# generators never do.
        var (source, message) = ReactiveCollections.EmitCollection(Property(code), "global::NetWasm.UI.Reactive.SignalList<int>", ListInfo);
        Assert.Null(source);
        Assert.Contains(error, message);
    }

    [Fact]
    public void A_collection_property_keeps_its_modifiers_and_those_of_its_accessors()
    {
        var (settable, error) = ReactiveCollections.EmitCollection(Property("internal static partial SignalList<int> X { get; private set; }"), "global::NetWasm.UI.Reactive.SignalList<int>", ListInfo);
        Assert.Null(error);
        Assert.Contains("private static readonly global::NetWasm.UI.Reactive.SignalList<int> __nwReactive_X = new();", settable);
        Assert.Contains("internal static partial global::NetWasm.UI.Reactive.SignalList<int> X", settable);
        Assert.Contains("        get => __nwReactive_X;", settable);
        Assert.Contains("private set => __nwReactive_X.ReplaceAll(", settable);

        var (getOnly, _) = ReactiveCollections.EmitCollection(Property("public partial SignalList<int> Y { get; }"), "global::NetWasm.UI.Reactive.SignalList<int>", ListInfo);
        Assert.Contains("private readonly global::NetWasm.UI.Reactive.SignalList<int> __nwReactive_Y = new();", getOnly);
        Assert.DoesNotContain("set =>", getOnly);
    }

    [Theory]
    [InlineData("public partial int X { get; set; } = 1;", "without a body or initializer")]
    [InlineData("public partial int X => 1;", "without a body or initializer")]
    [InlineData("public abstract partial int X { get; set; }", "cannot be abstract or extern")]
    [InlineData("public extern partial int X { get; set; }", "cannot be abstract or extern")]
    [InlineData("public partial int X { get; }", "must have a get accessor and a set or init accessor")]
    [InlineData("public partial int X { set; }", "must have a get accessor and a set or init accessor")]
    public void A_not_reactive_property_the_generator_cannot_implement_is_refused(string code, string error)
    {
        var (source, message) = ReactiveCollections.EmitPlain(Property(code), "int");
        Assert.Null(source);
        Assert.Contains(error, message);
    }

    [Fact]
    public void A_not_reactive_property_keeps_its_modifiers_and_its_set_or_init_accessor()
    {
        var (init, error) = ReactiveCollections.EmitPlain(Property("internal static partial string X { get; private init; }"), "string");
        Assert.Null(error);
        Assert.Contains("private static string __nwPlain_X = default!;", init);
        Assert.Contains("internal static partial string X", init);
        Assert.Contains("        get => __nwPlain_X;", init);
        Assert.Contains("private init => __nwPlain_X = value;", init);

        var (set, _) = ReactiveCollections.EmitPlain(Property("public partial int Y { get; set; }"), "int");
        Assert.Contains("private int __nwPlain_Y = default!;", set);
        Assert.Contains("        set => __nwPlain_Y = value;", set);
    }

    [Fact]
    public void Generator_results_are_equal_only_when_every_part_is()
    {
        // The incremental pipeline compares results to skip unchanged ones: a result must equal only its like.
        var where = Location.Create("a.cs", default, default);
        var elsewhere = Location.Create("b.cs", default, default);
        var problem = new ReactiveClassGenerator.Problem(where, "m", false);

        Assert.True(problem.Equals(new ReactiveClassGenerator.Problem(where, "m", false)));
        Assert.True(problem.Equals((object)new ReactiveClassGenerator.Problem(where, "m", false)));
        Assert.Equal(new ReactiveClassGenerator.Problem(elsewhere, "m", true).GetHashCode(), problem.GetHashCode());
        Assert.False(problem.Equals((object)"m"));
        Assert.False(problem.Equals(new ReactiveClassGenerator.Problem(where, "m", true)));
        Assert.False(problem.Equals(new ReactiveClassGenerator.Problem(where, "x", false)));
        Assert.False(problem.Equals(new ReactiveClassGenerator.Problem(elsewhere, "m", false)));

        var result = new ReactiveClassGenerator.ClassResult("h", "s", [problem]);
        Assert.True(result.Equals(new ReactiveClassGenerator.ClassResult("h", "s", [problem])));
        Assert.True(result.Equals((object)new ReactiveClassGenerator.ClassResult("h", "s", [problem])));
        Assert.Equal(new ReactiveClassGenerator.ClassResult("h", "s", []).GetHashCode(), result.GetHashCode());
        Assert.False(result.Equals(null));
        Assert.False(result.Equals((object)"h"));
        Assert.False(result.Equals(new ReactiveClassGenerator.ClassResult("x", "s", [problem])));
        Assert.False(result.Equals(new ReactiveClassGenerator.ClassResult("h", "x", [problem])));
        Assert.False(result.Equals(new ReactiveClassGenerator.ClassResult("h", "s", [])));
        Assert.False(result.Equals(new ReactiveClassGenerator.ClassResult("h", "s", [new ReactiveClassGenerator.Problem(where, "x", false)])));
    }

    private static readonly CollectionInfo ListInfo = new(CollectionKind.List, "global::NetWasm.UI.Reactive.SignalList<int>", string.Empty);

    // One property declaration, parsed on its own: the helpers only read its syntax.
    private static PropertyDeclarationSyntax Property(string code) =>
        (PropertyDeclarationSyntax)((ClassDeclarationSyntax)CSharpSyntaxTree.ParseText("class C { " + code + " }").GetCompilationUnitRoot().Members[0]).Members[0];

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

    // Generator diagnostics and the errors of the compilation with the generated code (NWUI020 is the generators').
    internal static IReadOnlyList<Diagnostic> Run(string source)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(source, path: "C:\\p\\S.cs")],
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([new ReactiveGenerator().AsSourceGenerator(), new ReactiveClassGenerator().AsSourceGenerator(), new ComputedGenerator().AsSourceGenerator()])
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var errors = output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error && x.Id is not "NWUI020");
        return diagnostics.Concat(errors).ToList();
    }
}
