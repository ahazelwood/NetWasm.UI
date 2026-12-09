using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Query parsing and building with Unicode, percent-encoding and repeated keys.</summary>
public class RouteQueryEdgeTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouteQueryEdgeTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void Unicode_values_decode_from_upper_and_lower_case_escapes_and_raw_text()
    {
        var q = RouteQuery.Parse("a=caf%C3%A9&b=caf%c3%a9&c=%F0%9F%98%80&d=café😀&%C3%A9t%C3%A9=summer");

        Assert.Equal("café", (string?)q["a"]);
        Assert.Equal("café", (string?)q["b"]);
        Assert.Equal("😀", (string?)q["c"]);              // a surrogate pair from four escaped bytes
        Assert.Equal("café😀", (string?)q["d"]);         // characters the browser left unescaped
        Assert.Equal("summer", (string?)q["été"]);
        Assert.Equal("summer", (string?)q["ÉTÉ"]);       // keys ignore case beyond ASCII too, like ASP.NET Core
    }

    [Fact]
    public void Plus_is_a_space_in_names_and_values_and_an_escaped_plus_stays()
    {
        var q = RouteQuery.Parse("first+name=Ada+Lovelace&sum=1%2B1");

        Assert.Equal("Ada Lovelace", (string?)q["first name"]);
        Assert.Equal("1+1", (string?)q["sum"]);
    }

    [Fact]
    public void Repeated_keys_keep_every_value_in_order_including_empty_ones()
    {
        var q = RouteQuery.Parse("t=&T=x&t=&t=y");

        Assert.Equal(["", "x", "", "y"], q["t"].ToArray());
        Assert.Equal(1, q.Count);
    }

    [Fact]
    public void Invalid_utf8_does_not_throw()
    {
        var q = RouteQuery.Parse("a=%FF&b=%C3&c=%ED%A0%80&d=ok");

        Assert.NotNull((string?)q["a"]);
        Assert.NotNull((string?)q["b"]);
        Assert.NotNull((string?)q["c"]);                 // an encoded lone surrogate
        Assert.Equal("ok", (string?)q["d"]);
    }

    [Theory]
    [InlineData("1+1=2 & more")]
    [InlineData("a#b?c/d%e")]
    [InlineData("café 😀 日本")]
    [InlineData("")]
    [InlineData(" ")]
    public void Navigate_with_query_pairs_round_trips_through_Query(string value)
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/s", () => P("search"))))), "#app");

        router.Navigate("/s", [("q", value), ("ключ", value)]);

        Assert.Equal(value, (string?)router.Query.Value["q"]);
        Assert.Equal(value, (string?)router.Query.Value["ключ"]);
        Assert.Equal(2, router.Query.Value.Count);
        Assert.DoesNotContain(' ', history.Path);
        Assert.Single(history.Path.Split('#'));           // a '#' in a value doesn't become the fragment
    }

    [Fact]
    public void The_fragment_is_not_part_of_the_query()
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/s", () => P("search"))))), "#app");

        router.Navigate("/s?a=1&b=2#c=3&a=4");

        Assert.Equal("1", (string?)router.Query.Value["a"]);
        Assert.False(router.Query.Value.ContainsKey("c"));
        Assert.Equal(2, router.Query.Value.Count);
    }

    [Theory]
    [InlineData("/s?")]
    [InlineData("/s?&")]
    [InlineData("/s?&&")]
    [InlineData("/s#?a=1")]
    public void An_empty_query_has_no_keys(string path)
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/s", () => P("search"))))), "#app");

        router.Navigate(path);

        Assert.Equal(0, router.Query.Value.Count);
        Assert.Contains("<p>search</p>", Dom.Html);
    }

    [Fact]
    public void A_case_or_trailing_slash_variant_with_a_new_query_keeps_the_page()
    {
        var builds = 0;
        App.Mount(new Lambda(() => Div(Routes(Route("/todos", () =>
        {
            builds++;
            return P("todos");
        })))), "#app");
        router.Navigate("/todos?page=1");

        router.Navigate("/Todos/?page=2");

        Assert.Equal(1, builds);
        Assert.Equal("2", (string?)router.Query.Value["page"]);
    }

    [Fact]
    public void ToArray_copies_none_one_or_many_values()
    {
        var q = RouteQuery.Parse("one=1&many=a&many=b");

        Assert.Empty(q["missing"].ToArray());
        Assert.Equal(["1"], q["one"].ToArray());
        var many = q["many"].ToArray();
        Assert.Equal(["a", "b"], many);
        many[0] = "changed";                               // a copy: the parsed values stay
        Assert.Equal("a", q["many"][0]);
    }

    [Theory]
    [InlineData("/s", "/s?q=x")]
    [InlineData("/s?", "/s?q=x")]
    [InlineData("/s?page=2", "/s?page=2&q=x")]
    [InlineData("/s?page=2&", "/s?page=2&q=x")]
    [InlineData("/s?page=2#top", "/s?page=2&q=x#top")]
    public void Query_pairs_join_the_path_with_one_separator(string path, string expected)
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/s", () => P("search"))))), "#app");

        router.Navigate(path, [("q", "x"), ("skipped", null)]);

        Assert.Equal(expected, history.Path);
    }
}
