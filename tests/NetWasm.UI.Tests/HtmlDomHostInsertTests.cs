using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The server's HTML tree keeps children as sibling links, so a keyed list places every row in constant time on each
/// path it takes: the first render (each row before the one placed just before), rows added to a list that has rows,
/// reordering and removal. These check the order each path leaves.
/// </summary>
public class HtmlDomHostInsertTests : RendererTest
{
    private const int Rows = 5_000;

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private static HtmlDomHost MountOnHtmlHost(Func<Node> build)
    {
        Renderer.Reset();
        var host = new HtmlDomHost();
        Renderer.Initialize(host);
        App.Mount(new Lambda(build), "#app");
        return host;
    }

    private static IReadOnlyList<int> Numbers(int from, int count) => Enumerable.Range(from, count).ToArray();

    private static string Items(IEnumerable<int> items) => string.Concat(items.Select(i => "<li>" + i + "</li>"));

    [Fact]
    public void A_keyed_list_renders_its_rows_in_order()
    {
        var host = MountOnHtmlHost(() => El("ul", Each(() => Numbers(0, Rows), i => i, i => El("li", i.ToString()))));

        Assert.Equal("<ul>" + Items(Numbers(0, Rows)) + "<!----></ul>", host.Html());
    }

    [Fact]
    public void Rows_added_to_a_list_that_has_rows_go_after_them()
    {
        var items = new Signal<IReadOnlyList<int>>(Numbers(0, Rows / 2));
        var host = MountOnHtmlHost(() => El("ul", Each(items, i => i, i => El("li", i.ToString()))));

        items.Value = Numbers(0, Rows);

        Assert.Equal("<ul>" + Items(Numbers(0, Rows)) + "<!----></ul>", host.Html());
    }

    [Fact]
    public void Rows_inserted_at_the_start_and_in_the_middle_go_where_their_items_are()
    {
        var items = new Signal<IReadOnlyList<int>>(new[] { 10, 20, 30 });
        var host = MountOnHtmlHost(() => El("ul", Each(items, i => i, i => El("li", i.ToString()))));

        items.Value = new[] { 5, 10, 15, 20, 25, 30, 35 };

        Assert.Equal("<ul>" + Items(new[] { 5, 10, 15, 20, 25, 30, 35 }) + "<!----></ul>", host.Html());
    }

    [Fact]
    public void A_reversed_list_and_a_cleared_list_come_out_as_their_items()
    {
        var items = new Signal<IReadOnlyList<int>>(Numbers(0, Rows));
        var host = MountOnHtmlHost(() => El("ul", Each(items, i => i, i => El("li", i.ToString()))));

        items.Value = Numbers(0, Rows).Reverse().ToArray();
        Assert.Equal("<ul>" + Items(Numbers(0, Rows).Reverse()) + "<!----></ul>", host.Html());

        items.Value = Array.Empty<int>();
        Assert.Equal("<ul><!----></ul>", host.Html());
    }

    [Fact]
    public void A_list_followed_by_siblings_keeps_them_after_its_rows()
    {
        var items = new Signal<IReadOnlyList<int>>(Numbers(0, 3));
        var host = MountOnHtmlHost(() => El("div", El("h2", "top"), Each(items, i => i, i => El("p", i.ToString())), El("hr"), El("footer", "end")));

        items.Value = Numbers(0, 6);

        Assert.Equal("<div><h2>top</h2><p>0</p><p>1</p><p>2</p><p>3</p><p>4</p><p>5</p><!----><hr><footer>end</footer></div>", host.Html());
    }

    private static HtmlNode Element(string tag) => new(HtmlNodeKind.Element, tag);

    private static HtmlNode Parent(out HtmlNode a, out HtmlNode b, out HtmlNode c)
    {
        var parent = Element("ul");
        parent.Insert(a = Element("a"), null);
        parent.Insert(b = Element("b"), null);
        parent.Insert(c = Element("c"), null);
        return parent;
    }

    [Fact]
    public void Insert_puts_the_child_before_the_reference_at_any_position()
    {
        var parent = Parent(out var a, out _, out var c);

        parent.Insert(Element("first"), a);
        parent.Insert(Element("mid"), c);

        Assert.Equal("<ul><first></first><a></a><b></b><mid></mid><c></c></ul>", parent.ToHtml());
        Assert.Equal("first", parent.FirstChild!.Tag);
        Assert.Same(c, parent.LastChild);
    }

    [Fact]
    public void Insert_moves_a_child_that_is_already_there_and_one_before_itself_stays()
    {
        var parent = Parent(out var a, out var b, out var c);

        parent.Insert(c, a);
        Assert.Equal("<ul><c></c><a></a><b></b></ul>", parent.ToHtml());

        parent.Insert(c, null);
        Assert.Equal("<ul><a></a><b></b><c></c></ul>", parent.ToHtml());

        parent.Insert(b, b);
        Assert.Equal("<ul><a></a><b></b><c></c></ul>", parent.ToHtml());

        // Before its own next sibling: already there.
        parent.Insert(a, b);
        Assert.Equal("<ul><a></a><b></b><c></c></ul>", parent.ToHtml());
        Assert.Same(parent, a.Parent);
    }

    [Fact]
    public void Insert_takes_a_child_from_another_parent()
    {
        var parent = Parent(out _, out var b, out _);
        var other = Element("ol");
        var moved = Element("li");
        other.Insert(moved, null);

        parent.Insert(moved, b);

        Assert.Equal("<ol></ol>", other.ToHtml());
        Assert.Null(other.FirstChild);
        Assert.Null(other.LastChild);
        Assert.Equal("<ul><a></a><li></li><b></b><c></c></ul>", parent.ToHtml());
    }

    [Fact]
    public void Insert_before_a_node_of_another_parent_throws()
    {
        var parent = Element("ul");
        var other = Element("ol");
        var stranger = Element("li");
        other.Insert(stranger, null);

        Assert.Throws<InvalidOperationException>(() => parent.Insert(Element("li"), stranger));
        Assert.Null(parent.FirstChild);
    }

    [Fact]
    public void Detach_unlinks_the_first_the_middle_and_the_last_child()
    {
        var parent = Parent(out var a, out var b, out var c);

        b.Detach();
        Assert.Equal("<ul><a></a><c></c></ul>", parent.ToHtml());
        Assert.Same(c, a.NextSibling);
        Assert.Same(a, c.PreviousSibling);
        Assert.Null(b.Parent);
        Assert.Null(b.NextSibling);
        Assert.Null(b.PreviousSibling);

        a.Detach();
        c.Detach();
        Assert.Null(parent.FirstChild);
        Assert.Null(parent.LastChild);
        a.Detach();
    }

    [Fact]
    public void RemoveChildren_empties_the_node_and_DeepClone_keeps_the_order()
    {
        var parent = Parent(out var a, out _, out _);
        a.Insert(new HtmlNode(HtmlNodeKind.Text, text: "x"), null);

        var copy = parent.DeepClone(null);
        parent.RemoveChildren();

        Assert.Equal("<ul></ul>", parent.ToHtml());
        Assert.Null(a.Parent);
        Assert.Equal("<ul><a>x</a><b></b><c></c></ul>", copy.ToHtml());
        Assert.Same(copy, copy.LastChild!.Parent);
    }
}
