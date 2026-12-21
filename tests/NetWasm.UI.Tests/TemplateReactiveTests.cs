using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>[Reactive] in a .nwui @code block, as in a C# file (Templates/ReactiveCode.nwui).</summary>
public sealed class TemplateReactiveTests : RendererTest
{
    private ReactiveCode Mount()
    {
        var view = new ReactiveCode();
        App.Mount(view, "#app");
        return view;
    }

    // The page's text, tags and comment markers removed, spaces collapsed.
    private string Text() =>
        System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(Dom.Html, "<[^>]*>", " "), @"\s+", " ").Trim();

    [Fact]
    public void A_component_property_with_an_initial_value_is_reactive()
    {
        var view = Mount();
        Assert.StartsWith("Tasks ", Text());

        view.Title = "Today";

        Assert.StartsWith("Today ", Text());
        Assert.Same(view.TitleSignal, view.TitleSignal);
    }

    [Fact]
    public void A_getter_only_list_property_is_a_signal_list_and_adds_one_row()
    {
        var view = Mount();
        Assert.IsType<SignalList<ReactiveCode.Item>>(view.Todos);
        view.Todos.Add(new ReactiveCode.Item(1, "milk"));
        Dom.Log.Clear();

        view.Todos.Add(new ReactiveCode.Item(2, "eggs"));

        Assert.Equal(1, Dom.Log.Count(e => e.Op == "InsertBefore"));
        Assert.Contains("milk eggs theme", Text());
    }

    [Fact]
    public void A_class_declared_in_the_block_is_reactive_and_its_methods_write_through_the_setters()
    {
        var view = Mount();
        var milk = new ReactiveCode.Item(1, "milk");
        view.Todos.Add(milk);

        milk.Toggle();
        milk.Text = "oat milk";

        Assert.Contains("oat milk (done) theme", Text());
    }

    [Fact]
    public void A_not_reactive_property_is_plain()
    {
        var item = new ReactiveCode.Item(1, "milk");
        var runs = 0;
        _ = new Effect(() =>
        {
            _ = item.Note;
            runs++;
        });

        item.Note = "2 litres";

        Assert.Equal("2 litres", item.Note);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void A_getter_only_dictionary_property_tracks_its_keys()
    {
        var view = Mount();
        Assert.IsType<SignalDictionary<string, string>>(view.Settings);
        Assert.Contains("theme - board", Text());

        view.Settings["theme"] = "dark";

        Assert.Contains("theme dark board", Text());
    }

    [Fact]
    public void A_record_with_a_nested_reactive_class_and_a_settable_list_is_reactive_at_each_level()
    {
        var view = Mount();
        Assert.Contains("board Sprint: 0 lanes, first - box", Text());

        var lane = new ReactiveCode.BoardModel.Lane { Title = "todo" };
        view.Board.Lanes = new List<ReactiveCode.BoardModel.Lane> { lane };   // copied into the reactive list
        Assert.Contains("board Sprint: 1 lanes, first todo box", Text());

        lane.Title = "doing";
        view.Board.Name = "Sprint 2";

        Assert.Contains("board Sprint 2: 1 lanes, first doing box", Text());
        Assert.IsType<SignalList<ReactiveCode.BoardModel.Lane>>(view.Board.Lanes);
    }

    [Fact]
    public void A_generic_reactive_class_and_a_reactive_property_of_a_plain_class_work()
    {
        var view = Mount();

        view.Boxed.Value = 7;
        view.Counter.Count = 3;

        Assert.EndsWith("box 7 3", Text());
    }

    [Fact]
    public void A_with_copy_of_a_record_declared_in_the_block_is_independent()
    {
        var view = Mount();
        var copy = view.Board with { };

        copy.Name = "Copy";
        copy.Lanes.Add(new ReactiveCode.BoardModel.Lane { Title = "x" });

        Assert.Contains("board Sprint: 0 lanes", Text());
        Assert.Equal(("Copy", 1), (copy.Name, copy.Lanes.Count));
    }

    [Theory]
    [InlineData("[Reactive] public partial record R : System.IDisposable { public partial int X { get; set; } public void Dispose() { } }", "can't have a base list")]
    [InlineData("[Reactive] public partial record R { public partial int X { get; set; } public R(R original) { } }", "declares its own copy constructor")]
    [InlineData("[Reactive] public partial record R { public partial int X { get; set; } public int Y { get => field; set => field = value; } }", "whose body uses its backing field")]
    public void Record_shapes_the_copy_constructor_cannot_handle_are_errors(string code, string message)
    {
        var t = Compile(code);

        Assert.Equal("NWUI002", t.Diagnostic?.Id);
        Assert.Contains(message, t.Diagnostic!.Message);
    }

    [Fact]
    public void A_record_with_fields_positional_and_auto_properties_gets_a_copy_constructor()
    {
        var t = Compile("""
            [Reactive] public sealed partial record R(int Id)
            {
                private int count;
                public event System.Action? Changed;
                public partial string Name { get; set; }
                [NotReactive] public partial int Plain { get; set; }
                [Reactive] public partial IList<int> Own { get; }
                public int Init { get; init; }
                public int Computed => Id + count;
                public static int Shared { get; set; }
            }
            """);

        Assert.Null(t.Diagnostic);
        foreach (var line in new[]
        {
            "private R(R original)", "this.Id = original.Id;", "this.count = original.count;", "this.Changed = original.Changed;",
            "this.__nwReactive_Name = new(original.__nwReactive_Name.Peek());", "this.__nwPlain_Plain = original.__nwPlain_Plain;",
            "this.__nwReactive_Own = new(original.__nwReactive_Own.Peek());", "this.Init = original.Init;",
        })
        {
            Assert.Contains(line, t.Source);
        }

        Assert.DoesNotContain("original.Computed", t.Source);
        Assert.DoesNotContain("original.Shared", t.Source);
    }

    private static CompiledTemplate Compile(string code) =>
        TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@code {\n" + code + "\n}\n", "App", "C:\\p");

    [Theory]
    [InlineData("[Reactive] public partial struct S { public partial int X { get; set; } }", "cannot be put on struct 'S'")]
    [InlineData("[Reactive] public partial record struct S { public partial int X { get; set; } }", "cannot be put on struct 'S'")]
    [InlineData("[Reactive] public class C { public partial int X { get; set; } }", "is in or is 'C', which must be declared partial")]
    [InlineData("public class O { [Reactive] public partial class C { public partial int X { get; set; } } }", "is in or is 'O', which must be declared partial")]
    [InlineData("public class O { [Reactive] public partial int X { get; set; } }", "'O' holds a [Reactive] or [Computed] property, so it must be declared partial")]
    [InlineData("[Reactive] public partial class C { public partial int X { get; } }", "Or mark it [NotReactive]")]
    [InlineData("[Reactive] public partial class C { public partial IList<int> X { get; init; } }", "cannot have an init accessor")]
    [InlineData("[Reactive] public partial class C { [NotReactive] public partial int X { get; set; } = 1; }", "[NotReactive] property 'X' must be declared without")]
    [InlineData("[Reactive(1)] public partial IList<int> X { get; }", "cannot take an initial value")]
    [InlineData("[Reactive] public IList<int> X { get; }", "must be declared partial")]
    [InlineData("[Reactive] public partial class C { [Reactive] public int X { get; set; } }", "must be declared partial")]
    public void Invalid_shapes_are_errors_at_the_declaration(string code, string message)
    {
        var t = Compile(code);

        Assert.Equal("NWUI002", t.Diagnostic?.Id);
        Assert.Contains(message, t.Diagnostic!.Message);
        Assert.Equal(2, t.Diagnostic.Lines.Start.Line);
    }

    [Fact]
    public void A_partial_property_of_the_component_is_reactive_without_an_attribute()
    {
        var t = Compile("""
            public partial int Count { get; set; }
            public partial IList<int> Items { get; }
            [NotReactive] public partial string Draft { get; set; }
            """);

        Assert.Null(t.Diagnostic);
        Assert.Contains("CountSignal", t.Source);
        Assert.Contains("__nwReactive_Items", t.Source);
        Assert.Contains("SignalList<int>", t.Source);
        Assert.Contains("__nwPlain_Draft", t.Source);
        Assert.DoesNotContain("DraftSignal", t.Source);
    }

    [Fact]
    public void A_computed_property_in_code_is_cached_where_it_is_written()
    {
        var t = Compile("""
            public partial int Count { get; set; }
            [Computed] public int Twice => Count * 2;
            [Computed] public int Thrice { get => Count * 3; }
            [Reactive] public partial class C
            {
                public partial int X { get; set; }
                [Computed] public int Y => X + 1;
            }
            """);

        Assert.Null(t.Diagnostic);
        Assert.Contains("public int Twice => global::NetWasm.UI.Reactive.ComputedProperty.Get(ref __nwComputed_Twice, () => Count * 2);", t.Source);
        Assert.Contains("get => global::NetWasm.UI.Reactive.ComputedProperty.Get(ref __nwComputed_Thrice, () => Count * 3);", t.Source);
        Assert.Contains("private global::NetWasm.UI.Reactive.Computed<int>? __nwComputed_Twice;", t.Source);
        Assert.Contains("private global::NetWasm.UI.Reactive.Computed<int>? __nwComputed_Y;", t.Source);
        Assert.DoesNotContain("YSignal", t.Source);
    }

    [Fact]
    public void A_computed_property_of_a_reactive_record_in_code_compiles()
    {
        var t = Compile("[Reactive] public partial record R { public partial int X { get; set; } [Computed] public int Y => X + 1; }");

        Assert.Null(t.Diagnostic);
        Assert.Contains("__nwComputed_Y", t.Source);
        Assert.DoesNotContain("original.__nwComputed_Y", t.Source);
    }

    [Theory]
    [InlineData("[Computed] public partial int X { get; }", "is written with its formula, not partial")]
    [InlineData("[Computed] public int X { get; set; }", "needs a getter written as one expression")]
    [InlineData("[Computed] public int X { get { return 1; } }", "needs a getter written as one expression")]
    [InlineData("[Computed] public static int X => 1;", "can't be static")]
    [InlineData("public partial struct S { [Computed] public int X => 1; }", "can't be in a struct")]
    [InlineData("public partial record struct S { [Computed] public int X => 1; }", "can't be in a struct")]
    [InlineData("public partial record R { [Computed] public int X => 1; }", "record 'R', which needs [Reactive]")]
    [InlineData("[NetWasm.UI.Reactive.Computed] public int X { get; }", "needs a getter written as one expression")]
    [InlineData("public class O { [Computed] public int X => 1; }", "'O' holds a [Reactive] or [Computed] property, so it must be declared partial")]
    public void Invalid_computed_properties_are_errors(string code, string message)
    {
        var t = Compile(code);

        Assert.Equal("NWUI002", t.Diagnostic?.Id);
        Assert.Contains(message, t.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("List<int>", "IList<int>")]
    [InlineData("System.Collections.Generic.Dictionary<string, int>", "IDictionary<string, int>")]
    [InlineData("int[]", "IList<int>")]
    [InlineData("HashSet<int>", "IList<int> (or replace it whole)")]
    [InlineData("global::System.Collections.ObjectModel.ObservableCollection<int>", "IList<int>")]
    public void A_mutable_collection_is_a_warning_naming_the_interface(string type, string suggestion)
    {
        var t = Compile("[Reactive] public partial class C { public partial " + type + " X { get; set; } }");

        Assert.Null(t.Diagnostic);
        var w = Assert.Single(t.Warnings);
        Assert.Equal("NWUI021", w.Id);
        Assert.Contains("Declare it as " + suggestion, w.Message);
        Assert.Equal("NWUI021", TemplateCompiler.ToDiagnostic(t, w).Id);
    }

    [Theory]
    [InlineData("IList<int>", "SignalList<int>")]
    [InlineData("IList<int>?", "SignalList<int>")]
    [InlineData("ICollection<int>", "SignalList<int>")]
    [InlineData("IReadOnlyList<int>", "SignalList<int>")]
    [InlineData("IReadOnlyCollection<int>", "SignalList<int>")]
    [InlineData("SignalList<int>", "SignalList<int>")]
    [InlineData("NetWasm.UI.Reactive.SignalList<int>", "SignalList<int>")]
    [InlineData("IDictionary<string, int>", "SignalDictionary<string, int>")]
    [InlineData("IReadOnlyDictionary<string, int>", "SignalDictionary<string, int>")]
    [InlineData("SignalDictionary<string, int>", "SignalDictionary<string, int>")]
    public void Collection_types_get_a_reactive_collection(string type, string backing)
    {
        var t = Compile("[Reactive] public partial class C { public partial " + type + " X { get; set; } }");

        Assert.Null(t.Diagnostic);
        Assert.Empty(t.Warnings);
        Assert.Contains("readonly global::NetWasm.UI.Reactive." + backing + " __nwReactive_X = new();", t.Source);
    }

    [Theory]
    [InlineData("My.List<int>")]           // another namespace's List: not the standard one
    [InlineData("Lookup<int>")]
    [InlineData("IList")]
    [InlineData("Func<int, int>")]
    public void Other_types_are_plain_signals(string type)
    {
        var t = Compile("[Reactive] public partial class C { public partial " + type + " X { get; set; } }");

        Assert.Null(t.Diagnostic);
        Assert.Empty(t.Warnings);
        Assert.Contains("Signal<" + type + "> XSignal", t.Source);
    }

    [Fact]
    public void A_class_without_partial_properties_adds_nothing_and_implementations_are_skipped()
    {
        var t = Compile("""
            [Reactive] public partial class Empty { public int X { get; set; } }
            [Reactive] public partial class Half { public partial int X { get; set; } public partial int X { get => 1; set { } } }
            """);

        Assert.Null(t.Diagnostic);
        // Each class name appears once as the user wrote it; a second time only where members were generated.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(t.Source!, "partial class Empty"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(t.Source!, "partial class Half").Count);
    }

    // What a template's @foreach compiles to, over each kind of list. The IList<T> overloads rank below the
    // IReadOnlyList<T> ones, so a List<T> or array (both) still resolves as before.
    private const string Loops = """
        using System.Collections.Generic;
        using System.Collections.ObjectModel;
        using NetWasm.UI;
        using NetWasm.UI.Reactive;
        static class Loops
        {
            static Node R(int x) => Html.Text(x.ToString());
            static void All(List<int> list, int[] array, IList<int> ilist, IReadOnlyList<int> ro, SignalList<int> signal, Collection<int> collection, ReadOnlyCollection<int> readOnly)
            {
                _ = TemplateRuntime.Each(() => list, R);
                _ = TemplateRuntime.Each(() => array, R);
                _ = TemplateRuntime.Each(() => ilist, R);
                _ = TemplateRuntime.Each(() => ro, R);
                _ = TemplateRuntime.Each(() => signal, R);
                _ = TemplateRuntime.Each(() => collection, R);
                _ = TemplateRuntime.Each(() => readOnly, x => x, R);
            }
        }
        """;

    private static IEnumerable<Diagnostic> Errors(string source, LanguageVersion version)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(version)) },
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Every_kind_of_list_resolves_to_one_overload_with_csharp_13()
    {
        Assert.Empty(Errors(Loops, LanguageVersion.CSharp13));
    }

    [Fact]
    public void Before_csharp_13_a_list_that_is_both_kinds_is_ambiguous()
    {
        // The priority attribute is read from C# 13 on. Partial properties ([Reactive]) need C# 13 too, and the .NET 10
        // SDK defaults to 14; a project pinned lower gets CS0121 on these loops and needs C# 13.
        var ids = Errors(Loops, LanguageVersion.CSharp12).Select(d => d.Id).Distinct();

        Assert.Equal(["CS0121"], ids);
    }

    [Fact]
    public void A_plain_ilist_that_is_not_read_only_is_read_through_a_wrapper()
    {
        var items = new NonReadOnlyList { 1, 2 };
        Assert.False((object)items is IReadOnlyList<int>);
        App.Mount(new Lambda(() => Html.Ul(TemplateRuntime.Each<int>(() => items, x => Html.Li(Html.Text(x.ToString()))))), "#app");

        Assert.Contains("<li>1</li><li>2</li>", Dom.Html);
    }

    // An IList<T> that isn't an IReadOnlyList<T> (Collection<T> and List<T> are both).
    private sealed class NonReadOnlyList : IList<int>
    {
        private readonly List<int> items = new();

        public int this[int index] { get => items[index]; set => items[index] = value; }
        public int Count => items.Count;
        public bool IsReadOnly => false;
        public void Add(int item) => items.Add(item);
        public void Clear() => items.Clear();
        public bool Contains(int item) => items.Contains(item);
        public void CopyTo(int[] array, int arrayIndex) => items.CopyTo(array, arrayIndex);
        public IEnumerator<int> GetEnumerator() => items.GetEnumerator();
        public int IndexOf(int item) => items.IndexOf(item);
        public void Insert(int index, int item) => items.Insert(index, item);
        public bool Remove(int item) => items.Remove(item);
        public void RemoveAt(int index) => items.RemoveAt(index);
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>@bind on [Reactive] class properties, their signals, rows and [ReactiveView] members (Templates/ReactiveBinds.nwui).</summary>
public sealed class ReactiveBindTests : RendererTest
{
    private FakeDomHost.FakeNode Input(string id) => Dom.Query("input", n => n.Attributes.GetValueOrDefault("id") == id)!;

    private string Shown() => System.Text.RegularExpressions.Regex.Replace(Dom.Query("p")!.ToHtml(), "<[^>]*>", string.Empty);

    [Fact]
    public void Typing_writes_the_bound_property_or_signal()
    {
        var view = new ReactiveBinds();
        App.Mount(view, "#app");

        Fire(Input("card-title"), "input", "b");
        Assert.Equal("b", view.Card.Title);
        Fire(Input("card-title-signal"), "input", "c");
        Assert.Equal("c", view.Card.Title);
        Fire(Input("lane-name"), "input", "doing");
        Fire(Input("line-sku"), "input", "s2");
        Fire(Input("line-qty"), "input", "5");

        Assert.Equal("c|doing|s2|5", Shown());
        Assert.True(view.Line.IsDirty);
    }

    [Fact]
    public void Writing_the_property_in_code_updates_the_inputs()
    {
        var view = new ReactiveBinds();
        App.Mount(view, "#app");

        view.Card.Title = "x";
        view.Line.RevertChanges();
        view.Line.Sku = "s9";

        Assert.Equal("x", Input("card-title").Properties["value"]);
        Assert.Equal("x", Input("card-title-signal").Properties["value"]);
        Assert.Equal("s9", Input("line-sku").Properties["value"]);
    }

    [Fact]
    public void A_row_binds_its_own_items_property()
    {
        var view = new ReactiveBinds();
        var first = new ScenarioCard(1, "one");
        view.Lane.Cards.Add(first);
        view.Lane.Cards.Add(new ScenarioCard(2, "two"));
        App.Mount(view, "#app");

        var row = Dom.QueryAll("input", n => n.Attributes.GetValueOrDefault("class") == "row-title")[0];
        Fire(row, "input", "uno");

        Assert.Equal("uno", first.Title);
        Assert.Contains("uno", Dom.QueryAll("li")[0].ToHtml());
    }
}

/// <summary>[Computed] and implicitly reactive properties in @code, at run time (Templates/ComputedCode.nwui).</summary>
public sealed class ComputedCodeTests : RendererTest
{
    private string Shown() => System.Text.RegularExpressions.Regex.Replace(Dom.Query("p")!.ToHtml(), "<[^>]*>", string.Empty);

    [Fact]
    public void A_computed_property_runs_once_per_change_however_many_read_it()
    {
        var view = new ComputedCode();
        App.Mount(view, "#app");

        Assert.Equal("0 0|0", Shown());
        Assert.Equal(1, view.Runs);          // two bindings read Total: one computation

        view.Count = 3;
        Assert.Equal("6 6|0", Shown());
        Assert.Equal(2, view.Runs);
        Assert.Equal(6, view.Total);         // a read outside any binding is cached too
        Assert.Equal(2, view.Runs);

        view.Plain = 5;                      // [NotReactive]: nothing re-runs
        Assert.Equal(2, view.Runs);
    }

    [Fact]
    public void A_computed_property_of_a_reactive_class_follows_its_list()
    {
        var view = new ComputedCode();
        App.Mount(view, "#app");

        view.Store.Items.Add(4);
        view.Store.Items.Add(5);
        Assert.Equal("0 0|9", Shown());

        view.Store.Items.RemoveAt(0);
        Assert.Equal("0 0|5", Shown());
    }
}

