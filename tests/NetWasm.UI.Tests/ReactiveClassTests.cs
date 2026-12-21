using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

    public string OneLine => Street + ", " + City;
}

[Reactive]
public partial class ModelTodo
{
    public ModelTodo(int id, string title)
    {
        Id = id;
        Title = title;
        Home = new ModelAddress();
    }

    public int Id { get; }

    public partial string Title { get; set; }

    public partial bool Done { get; set; }

    [Reactive(5)] public partial int Priority { get; set; }

    [NotReactive] public partial string? Draft { get; set; }

    [NotReactive] public partial string? Origin { get; init; }

    public partial ModelAddress Home { get; set; }

    public partial IList<string> Tags { get; set; }

    public partial IDictionary<string, string> Meta { get; set; }

    public partial IReadOnlyList<int> Scores { get; }

    public partial SignalList<ModelTodo> Children { get; }

    public partial SignalDictionary<string, int> Counts { get; }

    public static partial int Created { get; set; }

    public void Toggle() => Done = !Done;

    public bool Ready => Done && Title.Length > 0;
}

[Reactive]
public partial record class ModelPoint
{
    public partial int X { get; set; }

    public partial int Y { get; set; }
}

[Reactive]
public partial class ModelBox<T>
{
    public partial T? Value { get; set; }

    public partial IList<T> Items { get; }
}

public partial class ModelOuter
{
    [Reactive]
    public partial class Inner
    {
        public partial string Name { get; set; }
    }
}

public partial class ModelPropertyLevel
{
    // Property-level [Reactive] on a getter-only collection: a SignalList behind it (an error before).
    [Reactive] public partial IList<string> Lines { get; }

    // Settable: as before, a Signal<T> with its NameSignal.
    [Reactive] public partial IReadOnlyList<string> Snapshot { get; set; }
}

/// <summary>[Reactive] on classes, [NotReactive], collection-typed properties, and the generator's diagnostics.</summary>
public sealed class ReactiveClassTests : RendererTest
{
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
    public void Computed_members_track_through_the_properties_they_read()
    {
        var todo = new ModelTodo(1, "a");
        var seen = new List<bool>();
        _ = new Effect(() => seen.Add(todo.Ready));

        todo.Done = true;
        todo.Title = "";

        Assert.Equal([false, true, false], seen);
    }

    [Fact]
    public void Collection_interfaces_get_a_reactive_collection_behind_them()
    {
        var todo = new ModelTodo(1, "a");
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(string.Join("|", todo.Tags) + "/" + (todo.Meta.TryGetValue("k", out var v) ? v : "-")));

        todo.Tags.Add("x");
        todo.Meta["k"] = "1";
        todo.Meta["other"] = "2";   // another key: the reader of "k" does not re-run

        Assert.Equal(["/-", "x/-", "x/1"], seen);
        Assert.IsType<SignalList<string>>(todo.Tags);
        Assert.IsType<SignalDictionary<string, string>>(todo.Meta);
        Assert.IsType<SignalList<int>>(todo.Scores);
    }

    [Fact]
    public void Assigning_a_collection_copies_it_into_the_same_reactive_collection()
    {
        var todo = new ModelTodo(1, "a");
        var tags = todo.Tags;
        var runs = 0;
        _ = new Effect(() => { runs++; _ = todo.Tags.Count; });

        var assigned = new List<string> { "p", "q" };
        todo.Tags = assigned;
        Assert.Same(tags, todo.Tags);
        Assert.Equal(["p", "q"], todo.Tags);
        Assert.Equal(2, runs);

        assigned.Add("r");   // the assigned list itself is not watched
        Assert.Equal(2, todo.Tags.Count);
        Assert.Equal(2, runs);

        todo.Meta = new Dictionary<string, string> { ["a"] = "b" };
        Assert.Equal("b", todo.Meta["a"]);
        Assert.Throws<ArgumentNullException>(() => todo.Tags = null!);
    }

    [Fact]
    public void Signal_collections_are_created_once_and_statics_and_generics_work()
    {
        var todo = new ModelTodo(1, "a");
        Assert.Same(todo.Children, todo.Children);
        todo.Children.Add(new ModelTodo(2, "child"));
        todo.Counts["x"] = 1;
        Assert.Single(todo.Children);
        Assert.Equal(1, todo.Counts["x"]);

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
    }

    [Fact]
    public void Record_classes_work()
    {
        var p = new ModelPoint { X = 1, Y = 2 };
        var sums = new List<int>();
        _ = new Effect(() => sums.Add(p.X + p.Y));

        p.X = 10;

        Assert.Equal([3, 12], sums);
    }

    [Fact]
    public void Property_level_reactive_on_a_getter_only_collection_gets_a_signal_list()
    {
        var m = new ModelPropertyLevel();
        Assert.IsType<SignalList<string>>(m.Lines);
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
        App.Mount(new Lambda(() => Ul(Each(() => root.Children, t => t.Id, t => Li(Text(() =>
        {
            titleBinds++;
            return t.Title + (t.Done ? "!" : "");
        }))))), "#app");
        Assert.Equal(2, titleBinds);

        root.Children[1].Done = true;
        Assert.Equal(3, titleBinds);
        Assert.Equal("<ul><li>a</li><li>b!</li><!----></ul>", Dom.Html);

        root.Children.Insert(0, new ModelTodo(3, "c"));
        Assert.Equal(4, titleBinds);
        Assert.Equal("<ul><li>c</li><li>a</li><li>b!</li><!----></ul>", Dom.Html);
    }

    // --- Diagnostics ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_struct_cannot_be_reactive()
    {
        var d = Run("using NetWasm.UI.Reactive; [Reactive] public partial struct S { public partial int X { get; set; } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("copies of it would share its signals"));
    }

    [Fact]
    public void The_class_and_the_classes_around_it_must_be_partial()
    {
        var d = Run("using NetWasm.UI.Reactive; public class Outer { [Reactive] public partial class C { public partial int X { get; set; } } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'Outer', which must be declared partial"));
    }

    [Fact]
    public void A_getter_only_or_init_property_that_is_not_a_collection_is_an_error()
    {
        var d = Run("using NetWasm.UI.Reactive; [Reactive] public partial class C { public partial int X { get; } public partial int Y { get; init; } }");
        Assert.Equal(2, d.Count(x => x.Id == "NWUI020" && x.GetMessage().Contains("Or mark it [NotReactive]")));
    }

    [Fact]
    public void A_not_reactive_property_needs_both_accessors()
    {
        var d = Run("using NetWasm.UI.Reactive; [Reactive] public partial class C { [NotReactive] public partial int X { get; } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("[NotReactive] property 'X' must have a get accessor and a set or init accessor"));
    }

    [Fact]
    public void A_collection_property_with_an_init_accessor_is_an_error()
    {
        var d = Run("using NetWasm.UI.Reactive; using System.Collections.Generic; [Reactive] public partial class C { public partial IList<int> X { get; init; } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("cannot have an init accessor"));
    }

    [Fact]
    public void A_concrete_mutable_collection_is_a_warning_with_the_interface_to_use()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            [Reactive] public partial class C
            {
                public partial List<int> A { get; set; }
                public partial Dictionary<string, int> B { get; set; }
                public partial int[] C2 { get; set; }
                public partial HashSet<int> D { get; set; }
            }
            """);
        var warnings = d.Where(x => x.Id == "NWUI021").Select(x => x.GetMessage()).ToList();
        Assert.Equal(4, warnings.Count);
        Assert.Contains(warnings, m => m.Contains("Declare it as IList<int>"));
        Assert.Contains(warnings, m => m.Contains("Declare it as IDictionary<string, int>"));
        Assert.All(d, x => Assert.Equal(DiagnosticSeverity.Warning, x.Severity));
    }

    [Fact]
    public void A_reactive_collection_property_cannot_have_an_initial_value()
    {
        var d = Run("using NetWasm.UI.Reactive; using System.Collections.Generic; public partial class C { [Reactive(1)] public partial IList<int> X { get; } }");
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("cannot have an initial value"));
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
                public partial IList<T> Items { get; set; }
                public partial IReadOnlyDictionary<string, T> Map { get; }
                [NotReactive] public partial string? Draft { get; set; }
                [Reactive(2)] public partial int Count { get; set; }
                internal partial string Internal { get; private set; }
                public int Plain { get; set; }
                public partial int Implemented { get; set; }
                public partial int Implemented { get => 1; set { } }
            }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Collection_and_not_reactive_shapes_are_checked()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            public abstract partial class Base { [Reactive] public abstract partial IList<int> Abstract { get; } }
            [Reactive] public partial class C
            {
                public partial IList<int> SetOnly { set; }
                [NotReactive] public partial int Plain { get; set; }
                public static partial IList<int> Shared { get; }
                public partial IDictionary<string, int> Private { get; private set; }
            }
            public partial class P { [Reactive] public partial IList<int> Lines { get; } [Reactive] public partial IList<int> Both { get; set; } }
            """);
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'Abstract' cannot be abstract or extern"));
        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains("'SetOnly' of [Reactive] class 'C' must have a get accessor"));
        Assert.DoesNotContain(d, x => x.GetMessage().Contains("'Plain'") || x.GetMessage().Contains("'Shared'") || x.GetMessage().Contains("'Private'") ||
            x.GetMessage().Contains("'Lines'") || x.GetMessage().Contains("'Both'"));
    }

    // Generator diagnostics and the errors of the compilation with the generated code.
    internal static IReadOnlyList<Diagnostic> Run(string source)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        // Preview, for the 'field' keyword; the driver parses the generated trees with the same options.
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(source, parse, path: "C:\\p\\S.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([new ReactiveGenerator().AsSourceGenerator(), new ReactiveClassGenerator().AsSourceGenerator(), new ComputedGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var errors = output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error && x.Id is not "NWUI020");
        return diagnostics.Concat(errors).ToList();
    }
}
