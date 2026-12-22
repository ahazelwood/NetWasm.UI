using NetWasm.UI.Dom;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@foreach</c> rows over strings, with <c>@key</c> and without (<c>StringRows.nwui</c>): a row that gets an equal
/// string keeps its component's state and its bound value; a row that gets another string is built again.
/// </summary>
public class StringRowTemplateTests : RendererTest
{
    private StringRows Mount()
    {
        var view = new StringRows();
        App.Mount(view, "#app");
        return view;
    }

    private List<FakeDomHost.FakeNode> Rows(string list) =>
        Dom.Query("ul", n => n.Attributes.TryGetValue("class", out var v) && v == list)!
            .Children.Where(c => c.Tag == "li").ToList();

    private static FakeDomHost.FakeNode Find(FakeDomHost.FakeNode row, string tag) =>
        row.Descendants().First(n => n.Tag == tag);

    // What the row's component has bound from its input.
    private static string Bound(FakeDomHost.FakeNode row) => Find(row, "b").ToHtml();

    // Clicks the row's counter once and types into its input, so a rebuilt row would show it.
    private void Use(FakeDomHost.FakeNode row, string typed)
    {
        Fire(Find(row, "button"), "click");
        Fire(Find(row, "input"), "input", typed);
    }

    private static string Clicks(FakeDomHost.FakeNode row) => Find(row, "button").ToHtml();

    // Equal strings that are other objects, as a list built again or fetched again has.
    private static string[] Copies(params string[] names) => names.Select(n => new string(n.AsSpan())).ToArray();

    [Theory]
    [InlineData("keyed")]
    [InlineData("initial")]
    [InlineData("plain")]
    public void An_equal_string_keeps_the_row_its_component_state_and_its_bound_value(string list)
    {
        var view = Mount();
        var before = Rows(list);
        Use(before[0], "typed");
        Dom.Log.Clear();

        var items = list switch { "keyed" => view.Keyed, "initial" => view.ByInitial, _ => view.Plain };
        items.Value = Copies("ann", "bo");

        var after = Rows(list);
        Assert.Equal(before, after);
        Assert.Equal("<button>1</button>", Clicks(after[0]));
        Assert.Equal("<b>typed</b>", Bound(after[0]));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "CloneTemplate" or "CreateElement" or "Remove");
    }

    [Fact]
    public void Another_string_for_a_key_that_stays_builds_the_row_again()
    {
        var view = Mount();
        var before = Rows("initial");
        Use(before[0], "typed");
        Use(before[1], "kept");

        // "amy" keeps "ann"'s key (its first letter) with another value.
        // "bo" stays the very same object, so only the key whose string changed is built again.
        view.ByInitial.Value = ["amy", view.ByInitial.Value[1]];

        var after = Rows("initial");
        Assert.NotSame(before[0], after[0]);
        Assert.StartsWith("<li>amy", after[0].ToHtml());
        Assert.Equal("<button>0</button>", Clicks(after[0]));
        Assert.Equal("<b></b>", Bound(after[0]));
        Assert.Same(before[1], after[1]);
        Assert.Equal("<b>kept</b>", Bound(after[1]));
    }

    [Fact]
    public void A_row_with_an_if_keeps_its_branch_for_an_equal_string()
    {
        var view = Mount();
        var em = Find(Rows("keyed")[0], "em");

        view.Keyed.Value = Copies("ann", "bo");

        Assert.Same(em, Find(Rows("keyed")[0], "em"));
    }
}
