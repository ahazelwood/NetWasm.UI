using NetWasm.UI.Dom;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary><c>@bind="Selected?.Name"</c> (<c>MaybeBinds.nwui</c>): the inputs follow <c>Selected</c>, and do nothing while it is null.</summary>
public class MaybeBindTests : RendererTest
{
    private readonly List<Exception> errors = new();

    private MaybeBinds Mount()
    {
        App.OnError = errors.Add;
        var view = new MaybeBinds();
        App.Mount(view, "#app");
        return view;
    }

    private FakeDomHost.FakeNode ById(string id) => Dom.Query("input", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    private string Shown(string id) => ById(id).Properties.TryGetValue("value", out var v) ? v.ToString()! : "";

    private bool Checked(string id) => ById(id).Properties.TryGetValue("checked", out var v) && v is true;

    [Fact]
    public void While_nothing_is_selected_the_inputs_are_empty_and_typing_changes_nothing()
    {
        var view = Mount();

        Assert.Equal("", Shown("name"));
        Assert.False(Checked("done"));

        Fire(ById("name"), "input", "typed");
        Fire(ById("done"), new DomEvent("change", "on", isChecked: true));

        Assert.Null(view.Selected);
        Assert.Empty(errors);
    }

    [Fact]
    public void The_inputs_follow_the_selected_item()
    {
        var view = Mount();
        var first = new MaybeItem { Name = "first", Done = true };
        var second = new MaybeItem { Name = "second" };

        view.Selected = first;
        Assert.Equal("first", Shown("name"));
        Assert.True(Checked("done"));

        first.Name = "changed";
        Assert.Equal("changed", Shown("name"));

        view.Selected = second;
        Assert.Equal("second", Shown("name"));
        Assert.False(Checked("done"));

        Fire(ById("name"), "input", "typed");
        Fire(ById("done"), new DomEvent("change", "on", isChecked: true));
        Assert.Equal(("changed", true), (first.Name, first.Done));
        Assert.Equal(("typed", true), (second.Name, second.Done));

        view.Selected = null;
        Assert.Equal("", Shown("name"));
        Assert.False(Checked("done"));
        Assert.Empty(errors);
    }

    [Fact]
    public void A_property_only_the_component_sets_is_bound_in_its_template()
    {
        var view = Mount();
        Assert.Equal("k", Shown("kept"));

        Fire(ById("kept"), "input", "typed");

        Assert.Equal("typed", view.Kept);
    }
}
