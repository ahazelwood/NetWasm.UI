using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Reactive.Models;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NetWasm.UI.Reactive.Models.Tests;

// Plain types, as a contracts project shared with a server would have them: no UI reference, nothing reactive.
public sealed record AddressDto(string Street, string City);

public sealed record LineDto(string Sku, int Qty);

public sealed record OrderDto(
    int Id,
    string Status,
    decimal Total,
    AddressDto? Ship,
    List<LineDto> Lines,
    string[] Notes,
    Dictionary<string, string> Tags,
    IReadOnlyDictionary<string, LineDto> Extras);

public sealed class CustomerDto
{
    public string Name { get; set; } = "";

    public IList<string> Emails { get; set; } = new List<string>();

    public CustomerDto? Referrer { get; set; }
}

[EditModel(typeof(AddressDto))]
public partial class AddressEdit;

[EditModel(typeof(LineDto))]
public partial class LineEdit;

[EditModel(typeof(OrderDto))]
public partial class OrderEdit;

[EditModel(typeof(CustomerDto))]
public partial class CustomerEdit;

internal sealed class Lambda(Func<Node> build) : Component
{
    protected override Node Build() => build();
}

/// <summary>[EditModel]: copying in and out, fine-grained reactivity, refresh by Apply, change tracking, cycles.</summary>
public sealed class EditModelTests
{
    internal static OrderDto Order(string status = "new", int qty = 1) => new(
        7,
        status,
        12.5m,
        new AddressDto("1 Main St", "Oslo"),
        [new LineDto("a", qty), new LineDto("b", 2)],
        ["fragile"],
        new Dictionary<string, string> { ["gift"] = "yes" },
        new Dictionary<string, LineDto> { ["x"] = new LineDto("x", 9) });

    [Fact]
    public void From_copies_every_member_and_nested_types_become_edit_models()
    {
        var order = OrderEdit.From(Order());

        Assert.Equal(7, order.Id);
        Assert.Equal("new", order.Status);
        Assert.Equal(12.5m, order.Total);
        Assert.IsType<AddressEdit>(order.Ship);
        Assert.Equal("Oslo", order.Ship!.City);
        Assert.IsType<SignalList<LineEdit>>(order.Lines);
        Assert.Equal(2, order.Lines[1].Qty);
        Assert.Equal(["fragile"], order.Notes);
        Assert.Equal("yes", order.Tags["gift"]);
        Assert.Equal(9, order.Extras["x"].Qty);
        Assert.False(order.IsDirty);
        Assert.Same(order.StatusSignal, order.StatusSignal);
        Assert.Equal("new", order.StatusSignal.Value);
    }

    [Fact]
    public void Edit_models_are_reactive_all_the_way_down()
    {
        var order = OrderEdit.From(Order());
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
        var order = OrderEdit.From(Order());
        var firstLine = order.Lines[0];
        var second = order.Lines[1];
        var statusReads = 0;
        var qty0Reads = 0;
        var qty1Reads = 0;
        _ = new Effect(() => { statusReads++; _ = order.Status; });
        _ = new Effect(() => { qty0Reads++; _ = firstLine.Qty; });
        _ = new Effect(() => { qty1Reads++; _ = second.Qty; });

        order.Apply(Order(qty: 4));   // only line 0's quantity differs

        Assert.Equal(1, statusReads);
        Assert.Equal(2, qty0Reads);
        Assert.Equal(1, qty1Reads);
        Assert.Same(firstLine, order.Lines[0]);   // edit models are updated in place, not replaced
        Assert.Equal(4, order.Lines[0].Qty);
    }

    [Fact]
    public void Apply_grows_and_shrinks_lists_and_dictionaries_and_clears_nulls()
    {
        var order = OrderEdit.From(Order());
        var dto = Order() with
        {
            Ship = null,
            Lines = [new LineDto("a", 1), new LineDto("b", 2), new LineDto("c", 3)],
            Notes = [],
            Tags = new Dictionary<string, string> { ["new"] = "1" },
            Extras = new Dictionary<string, LineDto> { ["y"] = new LineDto("y", 1) },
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
    public void Apply_takes_null_collections_and_null_items_in_a_list_of_edit_models()
    {
        var order = OrderEdit.From(Order());

        order.Apply(Order() with { Lines = [null!, new LineDto("b", 2)], Notes = null!, Tags = null!, Extras = null! });

        Assert.Null(order.Lines[0]);
        Assert.Equal("b", order.Lines[1].Sku);
        Assert.Empty(order.Notes);
        Assert.Equal(0, order.Tags.Count);
        Assert.Equal(0, order.Extras.Count);

        order.Apply(Order());   // a null item replaced by an edit model again
        Assert.Equal("a", order.Lines[0].Sku);
        Assert.Equal(9, order.Extras["x"].Qty);
    }

    [Fact]
    public void To_dto_rebuilds_the_source_with_copies()
    {
        var original = Order();
        var order = OrderEdit.From(original);
        order.Lines[0].Qty = 10;
        order.Notes.Add("urgent");

        var dto = order.ToDto();

        Assert.Equal(original.Id, dto.Id);
        Assert.Equal(original.Ship, dto.Ship);
        Assert.Equal(10, dto.Lines[0].Qty);
        Assert.Equal(["fragile", "urgent"], dto.Notes);
        Assert.Equal("yes", dto.Tags["gift"]);
        Assert.Equal(new LineDto("x", 9), dto.Extras["x"]);
        Assert.NotSame(original.Lines, dto.Lines);
        Assert.Equal(1, original.Lines[0].Qty);   // the source is never written

        var customer = CustomerEdit.From(new CustomerDto { Name = "Ada", Emails = ["a@x"] });
        var back = customer.ToDto();
        Assert.Equal("Ada", back.Name);
        Assert.Equal(["a@x"], back.Emails);
    }

    [Fact]
    public void Changes_are_tracked_deeply_and_can_be_accepted_or_reverted()
    {
        var order = OrderEdit.From(Order());
        var dirty = new List<bool>();
        _ = new Effect(() => dirty.Add(order.IsDirty));

        order.Status = "paid";
        order.Lines[1].Qty = 3;
        Assert.Equal(["Status", "Lines"], order.ChangedMembers);

        order.Ship = AddressEdit.From(new AddressDto("1 Main St", "Oslo"));   // equal values: not a change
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
        Assert.False(dirty[0]);
        Assert.Contains(true, dirty);
        Assert.False(dirty[^1]);
    }

    [Fact]
    public void List_length_and_null_changes_count_as_changes()
    {
        var order = OrderEdit.From(Order());
        order.Notes.Add("x");
        order.Ship = null;
        order.Tags.Remove("gift");

        Assert.Equal(["Ship", "Notes", "Tags"], order.ChangedMembers);

        order.RevertChanges();
        order.Lines.RemoveAt(1);
        order.Extras.Add("z", LineEdit.From(new LineDto("z", 1)));
        Assert.Equal(["Lines", "Extras"], order.ChangedMembers);
    }

    [Fact]
    public void A_new_edit_model_has_nothing_accepted_so_nothing_is_dirty_and_revert_does_nothing()
    {
        var order = new OrderEdit { Status = "draft" };

        Assert.False(order.IsDirty);
        Assert.Empty(order.ChangedMembers);
        order.RevertChanges();
        Assert.Equal("draft", order.Status);
    }

    [Fact]
    public void A_self_referencing_type_follows_its_chain_and_a_cycle_in_the_data_throws()
    {
        var c = new CustomerDto { Name = "c", Referrer = new CustomerDto { Name = "b", Referrer = new CustomerDto { Name = "a" } } };
        var edit = CustomerEdit.From(c);
        Assert.Equal("a", edit.Referrer!.Referrer!.Name);

        var loop = new CustomerDto { Name = "loop" };
        loop.Referrer = loop;
        var ex = Assert.Throws<InvalidOperationException>(() => CustomerEdit.From(loop));
        Assert.Contains("refers back to itself", ex.Message);
    }

    [Fact]
    public void A_page_over_an_edit_model_re_renders_only_what_a_refresh_changed()
    {
        var order = OrderEdit.From(Order());
        var lineBinds = 0;
        using var page = TestRenderer.Render(new Lambda(() => Ul(Each(() => order.Lines, l => l.Sku, l => Li(Text(() =>
        {
            lineBinds++;
            return l.Sku + "x" + l.Qty;
        }))))));
        Assert.Equal(2, lineBinds);

        order.Apply(Order(qty: 6));

        Assert.Equal(3, lineBinds);
        Assert.Equal(["ax6", "bx2"], page.FindAll("li").Select(li => li.Text));
    }
}
