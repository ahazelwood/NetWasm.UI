using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class RouteQueryTests
{
    [Fact]
    public void Parses_like_aspnet_core()
    {
        var q = RouteQuery.Parse("?tag=a&Tag=b&q=hello+world&name=Ada%20L&empty=&flag&&=x");

        Assert.Equal(["a", "b"], q["TAG"].ToArray());
        Assert.Equal("a,b", (string?)q["tag"]);
        Assert.Equal("hello world", q["q"].ToString());
        Assert.Equal("Ada L", (string?)q["name"]);
        Assert.Equal("", (string?)q["empty"]);
        Assert.Equal("", (string?)q["flag"]);
        Assert.Equal("x", (string?)q[""]);
        Assert.Equal(6, q.Count);
        Assert.Equal(["tag", "q", "name", "empty", "flag", ""], q.Keys);
    }

    [Fact]
    public void Missing_keys_are_empty()
    {
        var q = RouteQuery.Parse("a=1");

        Assert.Equal(0, q["b"].Count);
        Assert.Null((string?)q["b"]);
        Assert.Equal("", q["b"].ToString());
        Assert.False(q.ContainsKey("b"));
        Assert.True(q.TryGetValue("A", out var a));
        Assert.Equal("1", a[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => q["b"][0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?")]
    [InlineData("&&")]
    public void Empty_queries_have_no_keys(string query) => Assert.Equal(0, RouteQuery.Parse(query).Count);

    [Fact]
    public void Enumerates_keys_and_values()
    {
        var seen = new List<string>();
        foreach (var pair in RouteQuery.Parse("a=1&b=2&a=3"))
        {
            foreach (var value in pair.Value)
            {
                seen.Add(pair.Key + "=" + value);
            }
        }

        Assert.Equal(["a=1", "a=3", "b=2"], seen);
    }
}

public class RouterQueryTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterQueryTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void A_query_change_keeps_the_page_and_Query_follows_it()
    {
        var builds = 0;
        App.Mount(new Lambda(() => Div(Routes(Route("/todos", p =>
        {
            builds++;
            return Ul(Li(Text(() => "page " + router.Query.Value["page"])), Li("built with " + p.Query));
        })))), "#app");
        router.Navigate("/todos?page=1");
        var list = Dom.Query("ul");

        router.Navigate("/todos?page=2");

        Assert.Equal(1, builds);
        Assert.Same(list, Dom.Query("ul"));
        Assert.Contains("page 2", Dom.Html);
        Assert.Contains("built with page=1", Dom.Html);   // RouteParams.Query is the query the page was built with
    }

    [Fact]
    public void Query_changes_only_when_the_query_does()
    {
        var runs = 0;
        _ = new Effect(() => { _ = router.Query.Value; runs++; });

        router.Navigate("/a?x=1");
        router.Navigate("/b?x=1");
        router.Navigate("/b?x=1#h");
        router.Navigate("/b?x=2");

        Assert.Equal(3, runs);
        Assert.Equal("2", (string?)router.Query.Value["x"]);
    }

    [Fact]
    public void Query_first_read_while_a_page_builds_outlives_the_page()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => P(Text(() => "q=" + router.Query.Value["q"]))),
            Route("/other", () => P("other"))))), "#app");

        router.Navigate("/other");
        router.Navigate("/other?q=2");

        Assert.Equal("2", (string?)router.Query.Value["q"]);
    }

    [Fact]
    public void Navigate_adds_query_pairs()
    {
        router.Navigate("/search", [("q", "a b&c"), ("tag", "x"), ("tag", "y"), ("page", null)]);
        Assert.Equal("/search?q=a%20b%26c&tag=x&tag=y", history.Path);
        Assert.Equal(["x", "y"], router.Query.Value["tag"].ToArray());
        Assert.Equal("a b&c", (string?)router.Query.Value["q"]);

        router.Navigate("/search?sort=asc#results", [("q", "z")], replace: true);
        Assert.Equal("/search?sort=asc&q=z#results", history.Path);

        router.Navigate("/plain", [("none", null)]);
        Assert.Equal("/plain", history.Path);
    }

    [Fact]
    public async Task NavigateAsync_adds_query_pairs()
    {
        Assert.True(await router.NavigateAsync("/s", [("q", "1")]));
        Assert.Equal("/s?q=1", history.Path);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
