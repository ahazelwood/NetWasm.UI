using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>A [Computed] property in a C# file: partial, with its formula in ComputeTotal (ComputedGenerator).</summary>
public partial class ComputedOrder
{
    public int Runs;

    [Reactive] public partial int Quantity { get; set; }

    [Reactive] public partial decimal Price { get; set; }

    [Computed]
    public partial decimal Total { get; }

    public bool Fail { get; set; }

    private decimal ComputeTotal()
    {
        Runs++;
        return Fail ? throw new InvalidOperationException("formula failed") : Quantity * Price;
    }
}

/// <summary>A component whose [Computed] reads a signal that outlives it, as an app store or a context value does.</summary>
public sealed partial class StoreTotal(Signal<int> store) : Component
{
    public int Runs;

    [Computed]
    public partial int Doubled { get; }

    private int ComputeDoubled()
    {
        Runs++;
        return store.Value * 2;
    }

    protected override Node Build() => P(Text(() => Doubled + "|" + Doubled));
}

/// <summary>
/// A component whose cleanup, registered while building and so before the [Computed] cache is created, reads the
/// property while the component is being removed: the cache is disposed by then (a scope disposes in reverse order).
/// </summary>
public sealed partial class CleanupReader(Signal<int> store, List<int> seen) : Component
{
    [Computed]
    public partial int Doubled { get; }

    private int ComputeDoubled() => store.Value * 2;

    protected override Node Build()
    {
        OnCleanup(() => seen.Add(Doubled));
        return P(Text(() => Doubled.ToString()));
    }
}

/// <summary>A [Computed] override of a virtual property: the generated part keeps 'override'.</summary>
public class PricedItem
{
    public virtual int Price => 10;
}

public sealed partial class DiscountedItem : PricedItem
{
    public int Runs;

    [Computed]
    public override partial int Price { get; }

    private int ComputePrice()
    {
        Runs++;
        return 8;
    }
}

public sealed class ComputedTests : RendererTest
{
    // How many computations read the signal: a cache left subscribed to a longer-lived signal keeps its closure, and so
    // its component, alive.
    private static int Observers(Signal<int> signal)
    {
        var node = (SourceNode)typeof(Signal<int>).GetField("observers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(signal)!;
        return node.Observers.Count;
    }

    [Fact]
    public void A_computed_property_is_cached_and_follows_what_it_reads()
    {
        var order = new ComputedOrder { Quantity = 2, Price = 3m };
        var seen = new List<decimal>();
        _ = new Effect(() => seen.Add(order.Total));
        _ = new Effect(() => _ = order.Total);

        Assert.Equal(new[] { 6m }, seen);
        Assert.Equal(1, order.Runs);           // two readers, one computation

        order.Quantity = 4;
        Assert.Equal(new[] { 6m, 12m }, seen);
        Assert.Equal(2, order.Runs);
        Assert.Equal(12m, order.Total);        // cached outside any effect too
        Assert.Equal(2, order.Runs);
    }

    [Fact]
    public void Readers_rerun_only_when_the_result_changes()
    {
        var order = new ComputedOrder { Quantity = 2, Price = 3m };
        var runs = 0;
        _ = new Effect(() => { _ = order.Total; runs++; });

        Scheduler.Batch(() =>
        {
            order.Quantity = 3;
            order.Price = 2m;                  // still 6
        });

        Assert.Equal(1, runs);
    }

    [Fact]
    public void A_cache_created_inside_a_binding_survives_that_binding_running_again()
    {
        // The first read happens inside an effect; were the cache owned by it, its next run would dispose it.
        var order = new ComputedOrder { Quantity = 1, Price = 1m };
        var toggle = new Signal<int>(0);
        var seen = new List<decimal>();
        _ = new Effect(() => { _ = toggle.Value; seen.Add(order.Total); });

        toggle.Value = 1;
        order.Quantity = 5;

        Assert.Equal(new[] { 1m, 1m, 5m }, seen);
    }

    [Fact]
    public void A_formula_that_throws_throws_on_read_and_the_next_read_tries_again()
    {
        var order = new ComputedOrder { Quantity = 1, Price = 1m };
        order.Fail = true;
        order.Quantity = 2;

        Assert.Throws<InvalidOperationException>(() => order.Total);
        order.Fail = false;
        Assert.Equal(2m, order.Total);
        order.Quantity = 3;
        Assert.Equal(3m, order.Total);
    }

    [Fact]
    public void In_a_component_two_bindings_share_one_computation()
    {
        var store = new Signal<int>(2);
        var view = new StoreTotal(store);
        App.Mount(view, "#app");

        Assert.Equal("<p>4|4</p>", Dom.Query("p")!.ToHtml());
        Assert.Equal(1, view.Runs);

        store.Value = 5;
        Assert.Equal("<p>10|10</p>", Dom.Query("p")!.ToHtml());
        Assert.Equal(2, view.Runs);
    }

    [Fact]
    public void A_components_computed_is_released_with_the_component()
    {
        // The store outlives the component. Left subscribed, the cache would hold the component through its formula.
        var store = new Signal<int>(2);
        var view = new StoreTotal(store);
        App.Mount(view, "#app");
        Assert.True(Observers(store) > 0);

        view.Dispose();

        Assert.Equal(0, Observers(store));
        store.Value = 3;                       // nothing of the component runs
        Assert.Equal(1, view.Runs);
    }

    [Fact]
    public void Before_it_is_built_and_after_it_is_removed_a_component_works_the_formula_out_on_each_read()
    {
        var store = new Signal<int>(2);
        var view = new StoreTotal(store);

        Assert.Equal(4, view.Doubled);         // not built: nothing owns a cache yet
        Assert.Equal(4, view.Doubled);
        Assert.Equal(2, view.Runs);
        Assert.Equal(0, Observers(store));

        App.Mount(view, "#app");
        view.Dispose();
        var runs = view.Runs;

        store.Value = 4;
        Assert.Equal(8, view.Doubled);         // removed: a new cache would never be disposed
        Assert.Equal(runs + 1, view.Runs);
        Assert.Equal(0, Observers(store));
    }

    [Fact]
    public void A_read_after_removal_inside_an_effect_still_follows_the_signal()
    {
        // Worked out in the reader's own tracking, as a plain expression property would be.
        var store = new Signal<int>(1);
        var view = new StoreTotal(store);
        App.Mount(view, "#app");
        view.Dispose();
        var seen = new List<int>();

        using var effect = new Effect(() => seen.Add(view.Doubled));
        store.Value = 2;

        Assert.Equal(new[] { 2, 4 }, seen);
        effect.Dispose();
        Assert.Equal(0, Observers(store));
    }

    [Fact]
    public void A_cleanup_that_reads_the_property_while_the_component_goes_gets_the_value_and_leaves_nothing_subscribed()
    {
        var store = new Signal<int>(3);
        var seen = new List<int>();
        var view = new CleanupReader(store, seen);
        App.Mount(view, "#app");

        view.Dispose();

        Assert.Equal(new[] { 6 }, seen);
        Assert.Equal(0, Observers(store));
    }

    [Fact]
    public void A_component_built_again_gets_a_new_cache()
    {
        var store = new Signal<int>(1);
        var view = new StoreTotal(store);
        App.Mount(view, "#app");
        view.Dispose();

        App.Mount(view, "#app");
        store.Value = 7;

        Assert.Equal("<p>14|14</p>", Dom.Query("p")!.ToHtml());
        view.Dispose();
        Assert.Equal(0, Observers(store));
    }

    [Theory]
    [InlineData("[Computed] public int X => 1;", "must be partial with its formula in a method")]
    [InlineData("[Computed] public partial int X { get; set; } public partial int X { get => 1; set { } }", "has only a getter")]
    [InlineData("[Computed] public partial int X { get; }", "needs its formula in a parameterless instance method named 'ComputeX'")]
    [InlineData("[Computed] public static partial int X { get; } private static int ComputeX() => 1;", "can't be static")]
    [InlineData("[Computed] public partial int X { get; } public partial int X => 1; private int ComputeX() => 1;", "already has an implementation")]
    [InlineData("[Computed] public partial int X { get; } private int ComputeX(int a) => a;", "parameterless instance method named 'ComputeX'")]
    public void Invalid_shapes_are_errors(string member, string message)
    {
        var diagnostics = Run("using NetWasm.UI.Reactive; public partial class C { " + member + " }");

        Assert.Contains(diagnostics, d => d.Id == "NWUI024" && d.GetMessage().Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public partial struct S { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in a struct")]
    [InlineData("public partial record struct S { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in a struct")]
    [InlineData("public partial record R { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in record 'R'")]
    [InlineData("public class O { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } }", "is in 'O', which must be declared partial")]
    [InlineData("public partial interface I { [Computed] public partial int X { get; } }", "can't be in interface 'I'")]
    public void Types_whose_copies_would_share_the_cache_and_non_partial_outers_are_errors(string code, string message)
    {
        var diagnostics = Run("using NetWasm.UI.Reactive; " + code);

        Assert.Contains(diagnostics, d => d.Id == "NWUI024" && d.GetMessage().Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Namespaced_generic_and_nested_types_and_components_compile()
    {
        var diagnostics = Run(
            "using NetWasm.UI; using NetWasm.UI.Reactive; namespace A.B { public partial class O<T> { public partial class C { [Reactive] public partial int X { get; set; } [Computed] public partial int Y { get; } private int ComputeY() => X * 2; } } " +
            "public sealed partial class V : Component { [Computed] public partial int Z { get; } private int ComputeZ() => 1; protected override Node Build() => Html.P(); } }");

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("public partial class G { [Computed] public partial int X { get; } private int ComputeX() => 1; }")]
    [InlineData("namespace N { public partial record R { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } } }")]
    [InlineData("namespace N { public partial record struct R { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } } }")]
    [InlineData("namespace N { public partial struct S { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } } }")]
    [InlineData("namespace N { public partial interface I { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } } }")]
    [InlineData("namespace N { public partial class O<T, U> { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } } }")]
    [InlineData("public partial class A { [Computed] internal partial int W { get; } private int ComputeW() => 1; [Computed] protected partial int X { get; } private int ComputeX() => 1; [Computed] private partial int Y { get; } private int ComputeY() => 1; [Computed] protected internal partial int Z { get; } private int ComputeZ() => 1; }")]
    // Every modifier of the declaring part is repeated (CS8800 otherwise), and a keyword used as a name gets its '@'.
    [InlineData("public class B { public virtual int X => 0; } public partial class D : B { [Computed] public override partial int X { get; } private int ComputeX() => 1; }")]
    [InlineData("public class B { public virtual int X => 0; } public partial class D : B { [Computed] public sealed override partial int X { get; } private int ComputeX() => 1; }")]
    [InlineData("public partial class V { [Computed] public virtual partial int X { get; } private int ComputeX() => 1; }")]
    [InlineData("public class B { public int X => 0; } public partial class D : B { [Computed] public new partial int X { get; } private int ComputeX() => 1; }")]
    [InlineData("namespace @event.@class { public partial class @event { [Computed] public partial int @class { get; } private int Computeclass() => 1; } }")]
    [InlineData("public partial class G<@int> { [Computed] public partial int X { get; } private int ComputeX() => 1; }")]
    // Names that differ only in case, or that read the same once '<', '>' and ',' are replaced, get files of their own.
    [InlineData("public partial class H { [Computed] public partial int X { get; } private int ComputeX() => 1; [Computed] public partial int x { get; } private int Computex() => 2; }")]
    [InlineData("public partial class C<T> { [Computed] public partial int X { get; } private int ComputeX() => 1; } public partial class C_T_ { [Computed] public partial int X { get; } private int ComputeX() => 1; }")]
    public void The_generated_part_joins_its_type_in_any_namespace_nesting_and_access(string code)
    {
        Assert.Empty(Run("using NetWasm.UI.Reactive; " + code));
    }

    [Fact]
    public void A_read_that_finds_the_cache_allocates_nothing()
    {
        // The generated getter passes a static lambda, so a cache hit creates no delegate.
        var order = new ComputedOrder { Quantity = 2, Price = 3m };
        _ = order.Total;
        _ = order.Total;

        // The lowest of a few rounds: the runtime itself sometimes allocates a few bytes on the thread in the middle of
        // one, for example when it promotes a method to a higher tier. A read that allocates does so in every round.
        var lowest = long.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10_000; i++)
            {
                _ = order.Total;
            }

            lowest = Math.Min(lowest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, lowest);
        Assert.Equal(1, order.Runs);
    }

    [Fact]
    public void An_override_runs_its_own_formula_and_caches_it()
    {
        var item = new DiscountedItem();

        Assert.Equal(8, item.Price);
        Assert.Equal(8, item.Price);
        Assert.Equal(1, item.Runs);
    }

    // In @code the partial form works as in a C# file (TemplateReactiveTests); an expression body is the C# file's error.
    [Theory]
    [InlineData("    [Computed] public int X => 1;")]
    [InlineData("    [NetWasm.UI.Reactive.ComputedAttribute] public int X => 1;")]
    [InlineData("    [global::Computed] public int X => 1;")]
    public void Computed_in_a_template_code_block_without_the_partial_form_is_an_error_naming_the_property(string member)
    {
        var t = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@code {\n" + member + "\n}\n", "App", "C:\\p");

        Assert.Equal("NWUI024", t.Diagnostic!.Id);
        Assert.Contains("[Computed] property 'X' must be partial with its formula in a method", t.Diagnostic.Message);
        Assert.Equal(2, t.Diagnostic.Lines.Start.Line);
    }

    [Theory]
    [InlineData("    public partial class Inner\n    {\n        [Computed] public partial int X { get; }\n        private int ComputeX() => 1;\n    }")]
    [InlineData("    public partial class Outer\n    {\n        public partial class Inner\n        {\n            [Computed] public partial int X { get; }\n            private int ComputeX() => 1;\n        }\n    }")]
    // A nested type that is itself named like the wrapper the emitter parses the block in is still a nested type.
    [InlineData("    public partial class __C\n    {\n        [Computed] public partial int X { get; }\n        private int ComputeX() => 1;\n    }")]
    public void Computed_in_a_partial_class_nested_in_a_template_code_block_is_implemented(string member)
    {
        var t = TemplateCompiler.Compile("C:\\p\\Good.nwui", "<p></p>\n@code {\n" + member + "\n}\n", "App", "C:\\p");

        Assert.Null(t.Diagnostic);
        Assert.Contains("__nwComputed_X", t.Source);
    }

    // Nested or not, a shape that can't hold the cache is an error, never a property that compiles and doesn't cache.
    [Theory]
    [InlineData("    public class Inner\n    {\n        [Computed] public int X => 1;\n    }", "must be partial with its formula in a method", 4)]
    [InlineData("    public partial class Outer\n    {\n        public partial class Inner\n        {\n            [Computed] public int X => 1;\n        }\n    }", "must be partial with its formula in a method", 6)]
    [InlineData("    public struct Inner\n    {\n        [Computed] public int X => 1;\n    }", "must be partial with its formula in a method", 4)]
    [InlineData("    public record Inner\n    {\n        [Computed] public int X => 1;\n    }", "must be partial with its formula in a method", 4)]
    [InlineData("    public class __C\n    {\n        [Computed] public int X => 1;\n    }", "must be partial with its formula in a method", 4)]
    [InlineData("    public partial struct Inner\n    {\n        [Computed] public partial int X { get; }\n        private int ComputeX() => 1;\n    }", "can't be in a struct", 4)]
    [InlineData("    public partial record Inner\n    {\n        [Computed] public partial int X { get; }\n        private int ComputeX() => 1;\n    }", "can't be in record 'Inner'", 4)]
    public void Computed_in_a_type_nested_in_a_template_code_block_that_cannot_hold_it_is_an_error_naming_the_property(string member, string message, int line)
    {
        var t = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@code {\n" + member + "\n}\n", "App", "C:\\p");

        Assert.Equal("NWUI024", t.Diagnostic!.Id);
        Assert.Contains("[Computed] property 'X' " + message, t.Diagnostic.Message);
        Assert.Equal(line, t.Diagnostic.Lines.Start.Line);
    }

    [Fact]
    public void Types_nested_in_a_template_code_block_compile_and_their_reactive_properties_are_implemented()
    {
        var t = TemplateCompiler.Compile(
            "C:\\p\\Good.nwui",
            "<p>@Total</p>\n@code {\n    [Reactive] public partial int Count { get; set; }\n    public int Total => Count * 2;\n    public partial class Inner\n    {\n        public int X => 1;\n        [Reactive] public partial int Y { get; set; }\n    }\n}\n",
            "App",
            "C:\\p");

        // As in a C# file: a [Reactive] property of a class in the block is implemented, not only the component's.
        Assert.Null(t.Diagnostic);
        Assert.Contains("__nwReactive_Count", t.Source);
        Assert.Contains("__nwReactive_Y", t.Source);
    }

    [Fact]
    public void Computed_in_a_partial_class_nested_in_a_component_in_a_csharp_file_compiles()
    {
        // The C# file form of the nested @code case above.
        var diagnostics = Run(
            "using NetWasm.UI; using NetWasm.UI.Reactive; public sealed partial class V : Component { protected override Node Build() => Html.P(); " +
            "public partial class Inner { [Computed] public partial int X { get; } private int ComputeX() => 1; } }");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Generator_results_are_equal_only_when_every_part_is()
    {
        // The incremental pipeline compares results to skip unchanged ones: a result must equal only its like.
        var where = Location.Create("a.cs", default, default);
        var elsewhere = Location.Create("b.cs", default, default);
        var result = new ComputedGenerator.Result("h", "s", "e", where);

        Assert.True(result.Equals(new ComputedGenerator.Result("h", "s", "e", where)));
        Assert.True(result.Equals((object)new ComputedGenerator.Result("h", "s", "e", where)));
        Assert.Equal(new ComputedGenerator.Result("h", "s", "e", elsewhere).GetHashCode(), result.GetHashCode());
        Assert.False(result.Equals(null));
        Assert.False(result.Equals((object)"h"));
        Assert.False(result.Equals(new ComputedGenerator.Result("x", "s", "e", where)));
        Assert.False(result.Equals(new ComputedGenerator.Result("h", "x", "e", where)));
        Assert.False(result.Equals(new ComputedGenerator.Result("h", "s", "x", where)));
        Assert.False(result.Equals(new ComputedGenerator.Result("h", "s", "e", elsewhere)));
    }

    // Compiles the source with the [Reactive] and [Computed] generators; returns their diagnostics and the errors left.
    private static IReadOnlyList<Diagnostic> Run(string source)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        // Preview, for the 'field' keyword the [Reactive] generator writes; the driver parses its trees with the same options.
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(source, parse, path: "C:\\p\\S.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([new ReactiveGenerator().AsSourceGenerator(), new ComputedGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return diagnostics.Concat(output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error)).ToList();
    }
}
