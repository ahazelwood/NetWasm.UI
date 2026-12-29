using NetWasm.UI.Dom;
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
