using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

// Plain types, as a contracts project shared with a server would have them: no UI reference, nothing reactive.
public sealed record ViewAddressDto(string Street, string City);

public sealed record ViewLineDto(string Sku, int Qty);

public sealed record ViewOrderDto(
    int Id,
    string Status,
    decimal Total,
    ViewAddressDto? Ship,
    List<ViewLineDto> Lines,
    string[] Notes,
    Dictionary<string, string> Tags,
    IReadOnlyDictionary<string, ViewLineDto> Extras);

public sealed class ViewCustomerDto
{
    public string Name { get; set; } = "";

    public IList<string> Emails { get; set; } = new List<string>();

    public ViewCustomerDto? Referrer { get; set; }
}

[ReactiveView(typeof(ViewAddressDto))]
public partial class ViewAddress;

[ReactiveView(typeof(ViewLineDto))]
public partial class ViewLine;

[ReactiveView(typeof(ViewOrderDto))]
public partial class ViewOrder;

[ReactiveView(typeof(ViewCustomerDto))]
public partial class ViewCustomer;

/// <summary>[ReactiveView]: copying in and out, fine-grained reactivity, refresh by Apply, change tracking, cycles, diagnostics.</summary>
public sealed class ReactiveViewTests : RendererTest
{
    private static ViewOrderDto Order(string status = "new", int qty = 1) => new(
        7,
        status,
        12.5m,
        new ViewAddressDto("1 Main St", "Oslo"),
        [new ViewLineDto("a", qty), new ViewLineDto("b", 2)],
        ["fragile"],
        new Dictionary<string, string> { ["gift"] = "yes" },
        new Dictionary<string, ViewLineDto> { ["x"] = new ViewLineDto("x", 9) });

    [Fact]
    public void From_copies_every_member_and_nested_types_become_views()
    {
        var order = ViewOrder.From(Order());

        Assert.Equal(7, order.Id);
        Assert.Equal("new", order.Status);
        Assert.Equal(12.5m, order.Total);
        Assert.IsType<ViewAddress>(order.Ship);
        Assert.Equal("Oslo", order.Ship!.City);
        Assert.IsType<SignalList<ViewLine>>(order.Lines);
        Assert.Equal(2, order.Lines[1].Qty);
        Assert.Equal(["fragile"], order.Notes);
        Assert.Equal("yes", order.Tags["gift"]);
        Assert.Equal(9, order.Extras["x"].Qty);
        Assert.False(order.IsDirty);
    }

    [Fact]
    public void Views_are_reactive_all_the_way_down()
    {
        var order = ViewOrder.From(Order());
        var statusReads = 0;
        var qtyReads = 0;
        _ = new Effect(() => { statusReads++; _ = order.Status; });
        _ = new Effect(() => { qtyReads++; _ = order.Lines[0].Qty; });

        order.Lines[1].Qty = 5;        // another line's quantity: neither reader re-runs
        Assert.Equal(1, statusReads);
        Assert.Equal(1, qtyReads);

        order.Lines[0].Qty = 3;
        Assert.Equal(2, qtyReads);

        order.Status = "shipped";
        Assert.Equal(2, statusReads);
    }

    [Fact]
    public void Apply_writes_only_what_differs()
    {
        var order = ViewOrder.From(Order());
        var firstLine = order.Lines[0];
        var statusReads = 0;
        var qty0Reads = 0;
        var qty1Reads = 0;
        _ = new Effect(() => { statusReads++; _ = order.Status; });
        _ = new Effect(() => { qty0Reads++; _ = firstLine.Qty; });
        var second = order.Lines[1];
        _ = new Effect(() => { qty1Reads++; _ = second.Qty; });

        order.Apply(Order(qty: 4));   // only line 0's quantity differs

        Assert.Equal(1, statusReads);
        Assert.Equal(2, qty0Reads);
        Assert.Equal(1, qty1Reads);
        Assert.Same(firstLine, order.Lines[0]);   // views are updated in place, not replaced
        Assert.Equal(4, order.Lines[0].Qty);
    }

    [Fact]
    public void Apply_grows_and_shrinks_lists_and_dictionaries_and_clears_nulls()
    {
        var order = ViewOrder.From(Order());
        var dto = Order() with
        {
            Ship = null,
            Lines = [new ViewLineDto("a", 1), new ViewLineDto("b", 2), new ViewLineDto("c", 3)],
            Notes = [],
            Tags = new Dictionary<string, string> { ["new"] = "1" },
            Extras = new Dictionary<string, ViewLineDto> { ["y"] = new ViewLineDto("y", 1) },
        };

        order.Apply(dto);

        Assert.Null(order.Ship);
        Assert.Equal(3, order.Lines.Count);
        Assert.Equal("c", order.Lines[2].Sku);
        Assert.Empty(order.Notes);
        Assert.False(order.Tags.ContainsKey("gift"));
        Assert.Equal("1", order.Tags["new"]);
        Assert.False(order.Extras.ContainsKey("x"));
        Assert.Equal(1, order.Extras["y"].Qty);

        order.Apply(Order());
        Assert.Equal(2, order.Lines.Count);
        Assert.NotNull(order.Ship);
        Assert.Throws<ArgumentNullException>(() => order.Apply(null!));
    }

    [Fact]
    public void To_dto_rebuilds_the_source_with_copies()
    {
        var original = Order();
        var order = ViewOrder.From(original);
        order.Lines[0].Qty = 10;
        order.Notes.Add("urgent");

        var dto = order.ToDto();

        Assert.Equal(original.Id, dto.Id);
        Assert.Equal(original.Ship, dto.Ship);
        Assert.Equal(10, dto.Lines[0].Qty);
        Assert.Equal(["fragile", "urgent"], dto.Notes);
        Assert.Equal("yes", dto.Tags["gift"]);
        Assert.Equal(new ViewLineDto("x", 9), dto.Extras["x"]);
        Assert.NotSame(original.Lines, dto.Lines);
        Assert.Equal(1, original.Lines[0].Qty);   // the source is never written

        var customer = ViewCustomer.From(new ViewCustomerDto { Name = "Ada", Emails = ["a@x"] });
        var back = customer.ToDto();
        Assert.Equal("Ada", back.Name);
        Assert.Equal(["a@x"], back.Emails);
    }

    [Fact]
    public void Changes_are_tracked_deeply_and_can_be_accepted_or_reverted()
    {
        var order = ViewOrder.From(Order());
        var dirty = new List<bool>();
        _ = new Effect(() => dirty.Add(order.IsDirty));

        order.Status = "paid";
        order.Lines[1].Qty = 3;
        Assert.Equal(["Status", "Lines"], order.ChangedMembers);

        order.Ship = ViewAddress.From(new ViewAddressDto("1 Main St", "Oslo"));   // equal values: not a change
        Assert.DoesNotContain("Ship", order.ChangedMembers);
        order.Tags["gift"] = "no";
        order.Extras["x"].Qty = 1;
        Assert.Equal(["Status", "Lines", "Tags", "Extras"], order.ChangedMembers);

        order.RevertChanges();
        Assert.False(order.IsDirty);
        Assert.Equal("new", order.Status);
        Assert.Equal(2, order.Lines[1].Qty);

        order.Status = "paid";
        order.AcceptChanges();
        Assert.False(order.IsDirty);
        Assert.Equal("paid", order.Status);
        Assert.Equal(false, dirty[0]);
        Assert.Contains(true, dirty);
        Assert.Equal(false, dirty[^1]);
    }

    [Fact]
    public void List_length_and_null_changes_count_as_changes()
    {
        var order = ViewOrder.From(Order());
        order.Notes.Add("x");
        order.Ship = null;
        order.Tags.Remove("gift");

        Assert.Equal(["Ship", "Notes", "Tags"], order.ChangedMembers);
    }

    [Fact]
    public void A_self_referencing_type_follows_its_chain_and_a_cycle_in_the_data_throws()
    {
        var c = new ViewCustomerDto { Name = "c", Referrer = new ViewCustomerDto { Name = "b", Referrer = new ViewCustomerDto { Name = "a" } } };
        var view = ViewCustomer.From(c);
        Assert.Equal("a", view.Referrer!.Referrer!.Name);

        var loop = new ViewCustomerDto { Name = "loop" };
        loop.Referrer = loop;
        var ex = Assert.Throws<InvalidOperationException>(() => ViewCustomer.From(loop));
        Assert.Contains("refers back to itself", ex.Message);
    }

    [Fact]
    public void A_page_over_a_view_re_renders_only_what_a_refresh_changed()
    {
        var order = ViewOrder.From(Order());
        var lineBinds = 0;
        App.Mount(new Lambda(() => Ul(Each(() => order.Lines, l => l.Sku, l => Li(Text(() =>
        {
            lineBinds++;
            return l.Sku + "x" + l.Qty;
        }))))), "#app");
        Assert.Equal(2, lineBinds);

        order.Apply(Order(qty: 6));

        Assert.Equal(3, lineBinds);
        Assert.Equal("<ul><li>ax6</li><li>bx2</li><!----></ul>", Dom.Html);
    }

    // --- Diagnostics ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_source_that_cannot_be_rebuilt_gets_a_warning_and_no_to_dto()
    {
        var d = Run("""
            using NetWasm.UI.Reactive;
            public sealed class Dto { public Dto(int a) { A = a; } public int A { get; } public int B { get; } }
            public sealed class Holder { public Dto? Inner { get; set; } }
            [ReactiveView(typeof(Dto))] public partial class DtoView;
            [ReactiveView(typeof(Holder))] public partial class HolderView;
            public static class Use { public static void M(Dto d) { _ = DtoView.From(d).A; } }
            """);
        var warnings = d.Where(x => x.Id == "NWUI023").Select(x => x.GetMessage()).ToList();
        Assert.Contains(warnings, m => m.Contains("'Dto.B' is neither a constructor parameter nor publicly settable"));
        Assert.Contains(warnings, m => m.Contains("'HolderView' can't rebuild 'Holder': a view it holds can't rebuild its own source"));
        Assert.DoesNotContain(d, x => x.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Invalid_views_are_errors()
    {
        var d = Run("""
            using NetWasm.UI.Reactive;
            public struct S { public int A { get; set; } }
            public sealed class C { public int A { get; set; } }
            [ReactiveView(typeof(S))] public partial class SView;
            [ReactiveView(typeof(C))] public partial class CView;
            [ReactiveView(typeof(C))] public partial class CView2;
            [ReactiveView(typeof(C))] public class NotPartial;
            [ReactiveView(typeof(C))] public partial class Generic<T>;
            """);
        var errors = d.Where(x => x.Id == "NWUI022").Select(x => x.GetMessage()).ToList();
        Assert.Contains(errors, m => m.Contains("must be a class or record class, not a struct"));
        Assert.Contains(errors, m => m.Contains("already has a view, 'CView'"));
        Assert.Contains(errors, m => m.Contains("'NotPartial', which must be declared partial"));
        Assert.Contains(errors, m => m.Contains("cannot be generic"));
    }

    [Fact]
    public void Valid_views_compile_without_diagnostics()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            namespace N;
            public record Base { public int A { get; init; } }
            public sealed record Derived(string B) : Base { public IEnumerable<int>? Nums { get; init; } public IReadOnlyCollection<Base> Bases { get; init; } = []; }
            [ReactiveView(typeof(Base))] public partial class BaseView;
            [ReactiveView(typeof(Derived))] public partial class DerivedView;
            public static class Use { public static string M(Derived d) { var v = DerivedView.From(d); return v.B + v.A + v.Nums.Count + v.Bases.Count + v.ToDto().B; } }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Every_member_shape_compiles_and_a_non_class_type_argument_is_an_error()
    {
        var d = Run("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            public sealed record Leaf(string Name);
            public sealed record Tree(
                Leaf? One, Leaf[] Array, List<Leaf> List, IReadOnlyList<int> Numbers, int[] Raw,
                Dictionary<string, Leaf> Map, IDictionary<int, string> Plain, IReadOnlyDictionary<string, Leaf?> Read);
            [ReactiveView(typeof(Leaf))] public partial class LeafView;
            [ReactiveView(typeof(Tree))] public partial class TreeView;
            [ReactiveView(typeof(int[]))] public partial class ArrayView;
            public static class Use
            {
                public static object M(Tree t)
                {
                    var v = TreeView.From(t);
                    v.Apply(t);
                    return (v.ToDto(), v.IsDirty, v.ChangedMembers, v.Array.Count, v.Map.Count, v.Plain.Count, v.Read.Count);
                }
            }
            """);
        Assert.Contains(d, x => x.Id == "NWUI022" && x.GetMessage().Contains("needs a class or record type"));
        Assert.Single(d);
    }

    [Fact]
    public void Running_twice_reuses_the_first_result()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using NetWasm.UI.Reactive; using System.Collections.Generic;
            public sealed record Dto(int A, List<string> B);
            [ReactiveView(typeof(Dto))] public partial class DtoView;
            [Reactive] public partial class Model { public partial int X { get; set; } public partial IList<int> Y { get; } }
            public partial class Prop { [Reactive] public partial IList<int> Z { get; } }
            """, path: "C:\\p\\S.cs");
        var compilation = CSharpCompilation.Create("T", [tree], References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ReactiveViewGenerator().AsSourceGenerator(), new ReactiveClassGenerator().AsSourceGenerator(), new ReactiveGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        var first = driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).ToList();

        // An unrelated edit: every generator's result compares equal to the last one, so nothing is generated again.
        var edited = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Other { }", path: "C:\\p\\O.cs"));
        driver = driver.RunGenerators(edited);
        var result = driver.GetRunResult();

        Assert.Equal(first, result.GeneratedTrees.Select(t => t.ToString()).ToList());
        Assert.Equal(3, first.Count);   // the view, the class and the property
        foreach (var r in result.Results)
        {
            Assert.All(r.TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs), o =>
                Assert.Contains(o.Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged }));
        }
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

    private static IReadOnlyList<Diagnostic> Run(string source)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(source, path: "C:\\p\\S.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new ReactiveViewGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var errors = output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error);
        return diagnostics.Concat(errors).ToList();
    }
}
