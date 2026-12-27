using NetWasm.UI.Reactive.Models.Tests.Templates;
using NetWasm.UI.Testing;

namespace NetWasm.UI.Reactive.Models.Tests;

/// <summary>
/// With model binding on, a template binds an edit model's properties (<c>@bind="Order.Status"</c>), its nested edit
/// models' and its signals, both ways.
/// </summary>
public sealed class EditModelBindTests
{
    [Fact]
    public void Inputs_show_the_edit_model_and_typing_writes_it()
    {
        var form = new OrderForm();
        using var page = TestRenderer.Render(form);
        Assert.Equal("new", page.Find("#status").Value);
        Assert.Equal("Oslo", page.Find("#city").Value);
        Assert.Equal("clean", page.Find("p").Text);

        page.Input(page.Find("#status"), "paid");
        page.Input(page.Find("#city"), "Bergen");
        page.Input(page.Find("#total"), "20");

        Assert.Equal("paid", form.Order.Status);
        Assert.Equal("Bergen", form.Order.Ship!.City);
        Assert.Equal(20m, form.Order.Total);
        Assert.Equal("paid", page.Find("#signal").Value);   // the signal binding shows the same value
        Assert.Equal("dirty", page.Find("p").Text);
        Assert.Equal(["Status", "Total", "Ship"], form.Order.ChangedMembers);
    }

    [Fact]
    public void Writing_the_edit_model_in_code_updates_the_inputs()
    {
        var form = new OrderForm();
        using var page = TestRenderer.Render(form);

        form.Order.Apply(EditModelTests.Order(status: "shipped") with { Ship = new AddressDto("2 Side St", "Bergen") });

        Assert.Equal("shipped", page.Find("#status").Value);
        Assert.Equal("shipped", page.Find("#signal").Value);
        Assert.Equal("Bergen", page.Find("#city").Value);

        form.Order.RevertChanges();
        Assert.Equal("new", page.Find("#status").Value);
        Assert.Equal("clean", page.Find("p").Text);
    }

    [Fact]
    public void An_apply_that_clears_a_nested_edit_model_removes_its_input_before_the_binding_runs()
    {
        var form = new OrderForm();
        using var page = TestRenderer.Render(form);
        var ship = form.Order.Ship!;

        form.Order.Apply(EditModelTests.Order() with { Ship = null });
        Assert.Empty(page.FindAll("#city"));
        Assert.Equal(["Ship"], form.Order.ChangedMembers);

        // The old nested edit model is no longer shown: writing it changes nothing on the page.
        ship.City = "Gone";
        Assert.Empty(page.FindAll("#city"));

        form.Order.Apply(EditModelTests.Order() with { Ship = new AddressDto("3 New St", "Tromso") });
        Assert.Equal("Tromso", page.Find("#city").Value);

        page.Input(page.Find("#city"), "Bodo");
        Assert.Equal("Bodo", form.Order.Ship!.City);

        form.Order.RevertChanges();
        Assert.Equal("Oslo", page.Find("#city").Value);
        Assert.Equal("clean", page.Find("p").Text);
    }
}
