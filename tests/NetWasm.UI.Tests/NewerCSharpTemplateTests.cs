using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>C# of recent versions, C# 14 included, in a template the SDK's compiler builds (<c>NewerCSharp.nwui</c>).</summary>
public class NewerCSharpTemplateTests : RendererTest
{
    private NewerCSharp Mount(params (string, int)[] rows)
    {
        var view = new NewerCSharp { Rows = rows };
        App.Mount(view, "#app");
        return view;
    }

    private FakeDomHost.FakeNode ById(string id) => Dom.Query(id is "rename" or "grow" ? "button" : "p", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    [Fact]
    public void An_index_after_a_question_or_exclamation_mark_is_part_of_the_expression()
    {
        Mount(("a", 1), ("b", 2));

        Assert.Equal("<p id=\"first\">a!</p>", ById("first").ToHtml());
        Assert.Equal("<p id=\"last\">b? [2]</p>", ById("last").ToHtml());
    }

    [Fact]
    public void A_loop_takes_its_items_apart()
    {
        var view = Mount(("a", 1), ("b", 2));
        var rows = Dom.QueryAll("li");
        Assert.Equal("<li title=\"a\">a: 1</li>", rows[0].ToHtml());
        Assert.Contains("<b>b 2</b>", rows[3].ToHtml());

        Fire(rows[1], "click");
        Assert.Equal("b2", view.Clicked);

        // The rows follow the item of their key, as with a loop variable.
        view.Rows = [("b", 5), ("a", 1)];
        var after = Dom.QueryAll("li");
        Assert.Same(rows[1], after[0]);
        Assert.Equal("<li title=\"b\">b: 5</li>", after[0].ToHtml());
        Assert.Contains("<b>b 5</b>", after[2].ToHtml());
        Fire(after[0], "click");
        Assert.Equal("b5", view.Clicked);
    }

    [Fact]
    public void A_variable_of_an_if_shows_the_item_that_matches_now()
    {
        var view = Mount(("a", 1));
        Assert.NotNull(Dom.Query("h2"));

        var first = new NewerItem { Name = "first" };
        view.Selected = first;
        var block = Dom.Query("h1")!;
        Assert.Null(Dom.Query("h2"));
        Assert.Contains("<b>first</b>", block.ToHtml());

        // A change in the same item keeps the block, with what was typed into it.
        first.Name = "changed";
        view.Selected = first;
        Assert.Same(block, Dom.Query("h1"));
        Assert.Contains("<b>changed</b>", block.ToHtml());

        // Another item has it built again; the old item no longer reaches the page.
        view.Selected = new NewerItem { Name = "second" };
        Assert.Contains("<b>second</b>", Assert.Single(Dom.QueryAll("h1")).ToHtml());
        first.Name = "late";
        Assert.DoesNotContain("late", Dom.Query("h1")!.ToHtml());

        view.Selected = null;
        Assert.Null(Dom.Query("h1"));
        Assert.NotNull(Dom.Query("h2"));
    }

    // What a template's '@if (Selected is { Size: > 2 } item) { … }' compiles to, built by hand to change only what the
    // condition reads.
    private sealed class BigItem(Signal<NewerItem?> selected, bool animate) : Component
    {
        protected override Node Build()
        {
            object?[]? Select() => selected.Value is { Size: > 2 } item ? new object?[] { 0, item } : null;
            Node Block() => Html.H1(Html.Text(() => selected.Value?.Name));
            return Html.Div(animate ? TemplateRuntime.AnimatedMatch(Select, Block) : TemplateRuntime.Match(Select, Block));
        }
    }

    [Fact]
    public void The_block_of_an_if_stays_when_its_condition_matches_the_same_item_again()
    {
        var item = new NewerItem { Name = "a", Size = 3 };
        App.Mount(new BigItem(new Signal<NewerItem?>(item), animate: false), "#app");
        var block = Dom.Query("h1")!;

        Dom.Log.Clear();
        item.Size = 4;   // the condition reads it, and matches as before
        Assert.Empty(Dom.Log);
        Assert.Same(block, Dom.Query("h1"));

        item.Size = 1;
        Assert.Null(Dom.Query("h1"));
        item.Size = 5;
        Assert.NotNull(Dom.Query("h1"));
    }

    [Fact]
    public void The_block_of_an_if_with_a_variable_can_animate_out()
    {
        var selected = new Signal<NewerItem?>(new NewerItem { Name = "a", Size = 3 });
        App.Mount(new BigItem(selected, animate: true), "#app");
        Assert.Contains("<h1 data-state=\"open\">a</h1>", Dom.Html);

        // Another item: the old block animates out while the new one is shown.
        Dom.Log.Clear();
        selected.Value = new NewerItem { Name = "b", Size = 3 };
        Assert.Single(Dom.Log, l => l.Op == "RemoveAnimated");
        Assert.Contains("<h1 data-state=\"open\">b</h1>", Dom.Html);

        Dom.Log.Clear();
        selected.Value = null;
        Assert.Single(Dom.Log, l => l.Op == "RemoveAnimated");
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");
        Assert.DoesNotContain("<h1", Dom.Html);
    }

    [Fact]
    public void Each_else_can_use_the_variables_of_the_conditions_before_it()
    {
        var view = Mount(("a", 1));
        Assert.Equal("<h3>none</h3>", Dom.Query("h3")!.ToHtml());

        view.Shape = 5;
        var five = Dom.Query("h5")!;
        Assert.Equal("<h5>5</h5>", five.ToHtml());
        view.Shape = 5;   // another object, the same number
        Assert.Same(five, Dom.Query("h5"));
        view.Shape = 6;
        Assert.Equal("<h5>6</h5>", Dom.Query("h5")!.ToHtml());

        view.Shape = 10;
        Assert.Equal("<h5>10</h5>", Dom.Query("h5")!.ToHtml());
        view.Selected = new NewerItem { Size = 3 };
        Assert.Null(Dom.Query("h5"));
        Assert.Equal("<h4>10 and 3</h4>", Dom.Query("h4")!.ToHtml());
        view.Selected.Size = 4;
        Assert.Equal("<h4>10 and 4</h4>", Dom.Query("h4")!.ToHtml());

        view.Shape = "text";
        Assert.Null(Dom.Query("h4"));
        Assert.Equal("<h3>text</h3>", Dom.Query("h3")!.ToHtml());
    }

    [Fact]
    public void A_default_of_a_prop_can_take_its_type_from_the_prop()
    {
        var view = Mount(("a", 1));

        Assert.Equal([1, 2], view.Numbers.Value);
        Assert.Equal(3, view.Next.Value(2));
        Assert.Equal("a", Assert.Single(view.Names.Value));
        Assert.Equal(7, view.Fixed.Value);   // 'new' with an argument still makes the Prop, here from a getter
        Assert.True(view.Fixed.IsReactive);
    }

    [Fact]
    public void A_handler_assigns_through_a_question_mark()
    {
        var view = Mount(("a", 1));
        Fire(ById("rename"), "click");
        Fire(ById("grow"), "click");
        Assert.Null(view.Selected);

        view.Selected = new NewerItem { Name = "old", Size = 1 };
        Fire(ById("rename"), "click");
        Fire(ById("grow"), "click");
        Assert.Equal(("renamed", 3), (view.Selected.Name, view.Selected.Size));
        Assert.Equal("<p id=\"name\">renamed</p>", ById("name").ToHtml());
    }
}
