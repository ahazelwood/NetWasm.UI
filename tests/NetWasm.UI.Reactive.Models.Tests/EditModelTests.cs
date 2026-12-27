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

// Names a JSON API gives: C# keywords, and names the generated code uses for its own parameters and variables.
public sealed record KeywordDto(
    string @class, List<int> @event, Dictionary<string, int> @new, LineDto? @object, List<LineDto> @params, Dictionary<string, LineDto> @case,
    string source, int depth, List<int> list, List<LineDto> items, Dictionary<string, int> map, Dictionary<string, LineDto> gone, int i, string s, int x,
    LineDto? mine, LineDto? theirs, string other, string key, string pair, string existing, string accepted, string changed, string result, string model)
{
    public string? @string { get; set; }
}

// Equal by id, as entity classes often are.
public sealed class EntityDto
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public override bool Equals(object? obj) => obj is EntityDto other && other.Id == Id;

    public override int GetHashCode() => Id;
}

[EditModel(typeof(EntityDto))]
public partial class EntityEdit;

[EditModel(typeof(KeywordDto))]
public partial class KeywordEdit;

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
    public void An_effect_that_applies_a_source_does_not_track_the_edit_model_it_fills()
    {
        var source = new Signal<OrderDto>(Order());
        var order = new OrderEdit();
        var runs = 0;
        _ = new Effect(() =>
        {
            runs++;
            order.Apply(source.Value);
        });

        // One edit for each kind of member: tracked, any of these would run the effect again and be overwritten.
        order.Status = "typed";
        order.Lines.Add(LineEdit.From(new LineDto("c", 3)));
        order.Lines[0].Qty = 8;
        order.Notes.Add("urgent");
        order.Tags["more"] = "1";
        order.Extras["z"] = LineEdit.From(new LineDto("z", 1));
        order.Ship!.City = "Bergen";
        order.Ship = null;

        Assert.Equal(1, runs);
        Assert.Equal("typed", order.Status);
        Assert.Equal(3, order.Lines.Count);
        Assert.Equal(8, order.Lines[0].Qty);
        Assert.Equal(["fragile", "urgent"], order.Notes);
        Assert.Equal("1", order.Tags["more"]);
        Assert.Equal(2, order.Extras.Count);
        Assert.Null(order.Ship);

        source.Value = Order("shipped");   // the effect still follows its source
        Assert.Equal(2, runs);
        Assert.Equal("shipped", order.Status);
        Assert.Equal(2, order.Lines.Count);
        Assert.Equal("Oslo", order.Ship!.City);
    }

    [Fact]
    public void From_in_an_effect_runs_once_and_in_a_computed_keeps_what_was_typed()
    {
        var source = new Signal<OrderDto>(Order());
        OrderEdit? made = null;
        var runs = 0;
        _ = new Effect(() =>
        {
            // Bounded, so that an effect that never settles fails the test instead of hanging it.
            if (++runs <= 5)
            {
                made = OrderEdit.From(source.Value);
            }
        });
        Assert.Equal(1, runs);
        made!.Lines[0].Qty = 5;
        made.Ship = null;
        Assert.Equal(1, runs);

        var computed = new Computed<OrderEdit>(() => OrderEdit.From(source.Value));
        var order = computed.Value;
        order.Status = "typed";
        order.Lines[1].Qty = 6;
        Assert.Same(order, computed.Value);
        Assert.Equal("typed", computed.Value.Status);
        Assert.True(order.IsDirty);

        source.Value = Order("shipped");
        Assert.Equal(2, runs);
        Assert.NotSame(order, computed.Value);
        Assert.Equal("shipped", computed.Value.Status);
    }

    [Fact]
    public void An_effect_that_accepts_or_reverts_does_not_do_it_again_for_later_edits()
    {
        var order = OrderEdit.From(Order());
        var saves = new Signal<int>(0);
        var cancels = new Signal<int>(0);
        _ = new Effect(() =>
        {
            if (saves.Value > 0)
            {
                order.AcceptChanges();
            }
        });
        _ = new Effect(() =>
        {
            if (cancels.Value > 0)
            {
                order.RevertChanges();
            }
        });

        order.Status = "paid";
        saves.Value++;
        Assert.False(order.IsDirty);

        order.Status = "typed after the save";
        order.Lines[0].Qty = 9;
        Assert.Equal(["Status", "Lines"], order.ChangedMembers);

        cancels.Value++;
        Assert.False(order.IsDirty);
        Assert.Equal("paid", order.Status);

        order.Lines.RemoveAt(0);
        Assert.Equal(["Lines"], order.ChangedMembers);
    }

    [Fact]
    public void To_dto_stays_tracked()
    {
        var order = OrderEdit.From(Order());
        var json = new Computed<string>(() => order.ToDto().Status + order.ToDto().Lines[0].Qty);
        Assert.Equal("new1", json.Value);

        order.Status = "paid";
        order.Lines[0].Qty = 2;
        Assert.Equal("paid2", json.Value);
    }

    [Fact]
    public void Properties_named_like_a_keyword_or_a_variable_of_the_generated_code_are_copied()
    {
        LineDto Line(string sku) => new(sku, 1);
        var dto = new KeywordDto(
            "class", [1], new() { ["new"] = 2 }, Line("object"), [Line("params")], new() { ["case"] = Line("case") },
            "source", 3, [4], [Line("items")], new() { ["map"] = 5 }, new() { ["gone"] = Line("gone") }, 6, "s", 7,
            Line("mine"), Line("theirs"), "other", "key", "pair", "existing", "accepted", "changed", "result", "model") { @string = "string" };

        var edit = KeywordEdit.From(dto);
        Assert.False(edit.IsDirty);
        Assert.Equal("class", edit.@class);
        Assert.Same(edit.classSignal, edit.classSignal);

        edit.@class = "changed";
        edit.source = "changed";
        edit.items[0].Qty = 9;
        edit.@object = null;
        Assert.Equal(["class", "object", "source", "items"], edit.ChangedMembers);

        var back = edit.ToDto();
        Assert.Equal("changed", back.source);
        Assert.Equal(9, back.items[0].Qty);
        Assert.Null(back.@object);

        edit.Apply(dto);
        Assert.False(edit.IsDirty);
        back = edit.ToDto();
        Assert.Equal(("class", "source", 3, 6, "s", 7), (back.@class, back.source, back.depth, back.i, back.s, back.x));
        Assert.Equal(("other", "key", "pair", "existing"), (back.other, back.key, back.pair, back.existing));
        Assert.Equal(("accepted", "changed", "result", "model", "string"), (back.accepted, back.changed, back.result, back.model, back.@string));
        Assert.Equal([1], back.@event);
        Assert.Equal([4], back.list);
        Assert.Equal((2, 5), (back.@new["new"], back.map["map"]));
        Assert.Equal(("params", "case", "items", "gone"), (back.@params[0].Sku, back.@case["case"].Sku, back.items[0].Sku, back.gone["gone"].Sku));
        Assert.Equal((Line("object"), Line("mine"), Line("theirs")), (back.@object, back.mine, back.theirs));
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
    public void Changes_are_accepted_also_when_the_source_compares_equal_by_id()
    {
        var edit = EntityEdit.From(new EntityDto { Id = 1, Name = "old" });
        var dirty = new List<bool>();
        _ = new Effect(() => dirty.Add(edit.IsDirty));

        edit.Name = "saved";
        edit.AcceptChanges();
        Assert.False(edit.IsDirty);
        Assert.Equal([false, true, false], dirty);

        edit.Name = "typed after the save";
        edit.RevertChanges();
        Assert.Equal("saved", edit.Name);
    }

    [Fact]
    public void An_effect_that_accepts_and_reads_whether_the_model_is_dirty_settles()
    {
        var edit = EntityEdit.From(new EntityDto { Id = 1 });
        var runs = 0;
        _ = new Effect(() =>
        {
            Assert.True(++runs < 20, "the effect doesn't settle");
            edit.AcceptChanges();
            _ = edit.IsDirty;
        });
        Assert.InRange(runs, 1, 2);
    }

    [Fact]
    public void An_entry_whose_key_changes_case_is_replaced_also_when_the_source_ignores_case()
    {
        static OrderDto With(string key) => Order() with
        {
            Extras = new Dictionary<string, LineDto>(StringComparer.OrdinalIgnoreCase) { [key] = new LineDto("x", 9) },
        };
        var order = OrderEdit.From(With("Blue"));

        order.Apply(With("blue"));

        Assert.Equal(["blue"], order.Extras.Keys);
        Assert.Equal("blue", Assert.Single(order.ToDto().Extras).Key);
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
