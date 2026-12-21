using NetWasm.UI.Reactive;

namespace NetWasm.UI.Tests;

/// <summary>A [Computed] property in a C# file: partial, with its formula in ComputeTotal (ComputedGenerator).</summary>
[Reactive]
public partial class ComputedOrder
{
    public int Runs;

    public partial int Quantity { get; set; }

    public partial decimal Price { get; set; }

    [Computed]
    public partial decimal Total { get; }

    [NotReactive]
    public partial bool Fail { get; set; }

    private decimal ComputeTotal()
    {
        Runs++;
        return Fail ? throw new InvalidOperationException("formula failed") : Quantity * Price;
    }
}

/// <summary>The cache written by hand in a plain record, as [Computed] would be without the record error.</summary>
public sealed record SharedCacheRecord(int Qty)
{
    private Computed<int>? cache;

    public int Double => ComputedProperty.Get(ref cache, () => Qty * 2);
}

/// <summary>A [Reactive] record: its generated copy constructor leaves the cache behind, so a copy computes its own.</summary>
[Reactive]
public partial record ComputedLine
{
    public partial int Qty { get; set; }

    [Computed]
    public partial int Double { get; }

    private int ComputeDouble() => Qty * 2;
}

public sealed class ComputedTests : RendererTest
{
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

    [Theory]
    [InlineData("[Computed] public int X => 1;", "must be partial with its formula in a method")]
    [InlineData("[Computed] public partial int X { get; set; } public partial int X { get => 1; set { } }", "has only a getter")]
    [InlineData("[Computed] public partial int X { get; }", "needs its formula in a parameterless instance method named 'ComputeX'")]
    [InlineData("[Computed] public static partial int X { get; } private static int ComputeX() => 1;", "can't be static")]
    [InlineData("[Computed] public partial int X { get; } public partial int X => 1; private int ComputeX() => 1;", "already has an implementation")]
    [InlineData("[Computed] public partial int X { get; } private int ComputeX(int a) => a;", "parameterless instance method named 'ComputeX'")]
    public void Invalid_shapes_in_a_csharp_file_are_errors(string member, string message)
    {
        var diagnostics = ReactiveClassTests.Run("using NetWasm.UI.Reactive; public partial class C { " + member + " }");

        Assert.Contains(diagnostics, d => d.Id == "NWUI024" && d.GetMessage().Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public partial struct S { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in a struct")]
    [InlineData("public partial record struct S { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "can't be in a struct")]
    [InlineData("public partial record R { [Computed] public partial int X { get; } private int ComputeX() => 1; }", "record 'R', which needs [Reactive]")]
    [InlineData("public class O { public partial class C { [Computed] public partial int X { get; } private int ComputeX() => 1; } }", "is in 'O', which must be declared partial")]
    public void Types_whose_copies_would_share_the_cache_and_non_partial_outers_are_errors(string code, string message)
    {
        var diagnostics = ReactiveClassTests.Run("using NetWasm.UI.Reactive; " + code);

        Assert.Contains(diagnostics, d => d.Id == "NWUI024" && d.GetMessage().Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Namespaced_and_nested_types_compile()
    {
        var diagnostics = ReactiveClassTests.Run(
            "using NetWasm.UI.Reactive; namespace A.B { public partial class O { [Reactive] public partial record R { public partial int X { get; set; } [Computed] public partial int Y { get; } private int ComputeY() => X * 2; } } }");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_with_copy_of_a_reactive_record_gets_its_own_cache()
    {
        var a = new ComputedLine { Qty = 2 };
        Assert.Equal(4, a.Double);
        var b = a with { };
        b.Qty = 5;

        Assert.Equal(10, b.Double);
        Assert.Equal(4, a.Double);
        a.Qty = 3;
        Assert.Equal((6, 10), (a.Double, b.Double));
    }

    [Fact]
    public void Why_a_plain_record_is_an_error_its_compiler_written_copy_shares_the_cache()
    {
        // What the generator would produce in a record without [Reactive]: the compiler's copy constructor copies the
        // cache field, so the copy reads the original's cached value. NWUI024/NWUI002 reject that shape.
        var a = new SharedCacheRecord(2);
        Assert.Equal(4, a.Double);
        var b = a with { Qty = 5 };

        Assert.Equal(4, b.Double);             // stale: the original's cache
        Assert.Equal(10, b.Qty * 2);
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
    public void The_partial_form_compiles_in_a_reactive_class()
    {
        var diagnostics = ReactiveClassTests.Run(
            "using NetWasm.UI.Reactive; [Reactive] public partial class C { public partial int X { get; set; } [Computed] public partial int Y { get; } private int ComputeY() => X + 1; }");

        Assert.Empty(diagnostics);
    }
}
