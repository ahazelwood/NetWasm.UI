using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route names: PathFor and HasRoute.</summary>
public class RouterNamesTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterNamesTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Route[] Table() =>
    [
        Route("/", () => H1("Home"), name: "t-home"),
        Route("/users/{id}", p => H1("User " + p.Get("id")), name: "t-user"),
        Route("/files/{*path}", p => H1("File " + p.Get("path")), name: "t-file"),
        Route("/org/{org}/*", () => Section(Routes()), name: "t-org", children:
        [
            Route("/", () => P("Org home")),
            Route("/repos/{repo}", p => P("Repo " + p.Get("repo")), name: "t-repo"),
        ]),
        Route("/settings", () => Section(Routes()), name: "t-settings", children:
        [
            Route("/", () => P("Overview")),
            Route("/profile", () => P("Profile"), name: "t-profile"),
        ]),
    ];

    private void MountTable() => App.Mount(new Lambda(() => Div(Routes(Table()))), "#app");

    [Fact]
    public void PathFor_builds_paths_from_the_tables_built_now()
    {
        MountTable();

        Assert.Equal("/", router.PathFor("t-home"));
        Assert.Equal("/users/42", router.PathFor("t-user", ("id", "42")));
        Assert.Equal("/users/Ada%20L", router.PathFor("t-user", ("id", "Ada L")));
        Assert.Equal("/files/a/b%20c", router.PathFor("t-file", ("path", "a/b c")));
        Assert.Equal("/org/acme", router.PathFor("t-org", ("org", "acme")));
        Assert.Equal("/org/acme/repos/ui", router.PathFor("t-repo", ("org", "acme"), ("repo", "ui")));
        Assert.Equal("/settings", router.PathFor("t-settings"));            // children: a prefix without the /*
        Assert.Equal("/settings/profile", router.PathFor("t-profile"));
    }

    [Fact]
    public void PathFor_reports_missing_and_extra_values_and_unknown_names()
    {
        MountTable();

        Assert.Throws<ArgumentException>(() => router.PathFor("t-user"));
        Assert.Throws<ArgumentException>(() => router.PathFor("t-user", ("id", "1"), ("page", "2")));
        Assert.Throws<InvalidOperationException>(() => router.PathFor("t-nope"));
    }

    [Theory]
    [InlineData("a/b", "/users/a%2Fb")]
    [InlineData("a?x=1", "/users/a%3Fx%3D1")]
    [InlineData("a#top", "/users/a%23top")]
    [InlineData("%2F", "/users/%252F")]
    [InlineData("100%", "/users/100%25")]
    [InlineData("Zoë 日本", "/users/Zo%C3%AB%20%E6%97%A5%E6%9C%AC")]
    [InlineData("...", "/users/...")]
    [InlineData(".hidden", "/users/.hidden")]
    public void PathFor_encodes_values_so_they_stay_in_their_segment(string value, string expected)
    {
        MountTable();

        var path = router.PathFor("t-user", ("id", value));

        Assert.Equal(expected, path);
        router.Navigate(path);
        Assert.Contains("User " + value.Replace("&", "&amp;"), Dom.Html);   // round-trips to the same route and value
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public void PathFor_rejects_values_the_browser_would_resolve_elsewhere(string value)
    {
        MountTable();

        // "/users/.." would resolve to "/", and browsers treat %2E%2E as ".." too, so encoding can't help.
        Assert.Throws<ArgumentException>(() => router.PathFor("t-user", ("id", value)));
    }

    [Theory]
    [InlineData("a/../../admin")]
    [InlineData("../admin")]
    [InlineData("a/./b")]
    public void A_catch_all_keeps_its_slashes_but_not_dot_segments(string value)
    {
        MountTable();

        Assert.Throws<ArgumentException>(() => router.PathFor("t-file", ("path", value)));
    }

    [Fact]
    public void A_catch_all_encodes_each_segment_and_drops_empty_ones()
    {
        MountTable();

        Assert.Equal("/files/a/b%3Fc/d%23e", router.PathFor("t-file", ("path", "/a//b?c/d#e/")));
    }

    [Fact]
    public void A_route_in_a_layouts_own_Routes_is_found_once_the_layout_is_shown()
    {
        var inner = Route("/edit", () => P("Edit"), name: "t-own-edit");
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/docs/*", () => Section(Routes(Route("/", () => P("Docs")), inner)))))), "#app");

        var error = Assert.Throws<InvalidOperationException>(() => router.PathFor("t-own-edit"));
        Assert.Contains("children:", error.Message);                 // says how to find it before
        Assert.False(router.HasRoute("t-own-edit"));

        router.Navigate("/docs");
        Assert.Equal("/docs/edit", router.PathFor("t-own-edit"));
        Assert.True(router.HasRoute("t-own-edit"));

        router.Navigate("/");                                        // the layout is gone, and its table with it
        Assert.False(router.HasRoute("t-own-edit"));
    }

    [Fact]
    public void PathFor_finds_nothing_before_any_Routes_is_built()
    {
        _ = Table();

        var error = Assert.Throws<InvalidOperationException>(() => router.PathFor("t-home"));
        Assert.Contains("No route named 't-home'", error.Message);
        Assert.False(router.HasRoute("t-home"));
    }

    [Fact]
    public void HasRoute_is_true_for_named_routes_in_a_table()
    {
        App.Mount(new Lambda(() => Div(Routes(Table()))), "#app");

        Assert.True(router.HasRoute("t-home"));
        Assert.True(router.HasRoute("t-repo"));                       // through declared children
        Assert.False(router.HasRoute("t-nope"));

        _ = Route("/elsewhere", () => P("x"), name: "t-loose");      // named, but in no table
        Assert.False(router.HasRoute("t-loose"));
    }

    [Fact]
    public void HasRoute_sees_every_branch_side_by_side()
    {
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/", () => H1("Home")))),
            El("aside", Routes(Route("/", () => P("Help"), name: "sb-help"))))), "#app");

        Assert.True(router.HasRoute("sb-help"));                      // in the second outermost table
    }

    [Fact]
    public void A_branch_that_is_gone_no_longer_counts()
    {
        var showSide = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/", () => H1("Home")))),
            new Show(() => showSide.Value, () => El("aside", Routes(Route("/", () => P("Help"), name: "gone-help")))))), "#app");
        Assert.True(router.HasRoute("gone-help"));

        showSide.Value = false;

        Assert.False(router.HasRoute("gone-help"));
    }

    [Fact]
    public void Two_routes_with_one_name_and_one_path_are_fine()
    {
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/help", () => H1("Help"), name: "t-same"))),
            El("aside", Routes(Route("/help", () => P("Help"), name: "t-same"))))), "#app");

        Assert.Equal("/help", router.PathFor("t-same"));
    }

    [Fact]
    public void Two_routes_with_one_name_and_two_paths_throw_from_PathFor()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/old", () => P("Old"), name: "t-dup"),
            Route("/new", () => P("New"), name: "t-dup")))), "#app");

        var error = Assert.Throws<InvalidOperationException>(() => router.PathFor("t-dup"));

        Assert.Contains("'/old' and '/new'", error.Message);
        Assert.True(router.HasRoute("t-dup"));
    }

    [Fact]
    public void A_page_of_links_walks_the_tables_once()
    {
        var reads = 0;
        var counted = new Counted(() => reads++, [Route("/users/{id}", p => H1("User"), name: "t-counted")]);
        App.Mount(new Lambda(() => Div(counted)), "#app");
        var before = reads;

        for (var i = 0; i < 100; i++)
        {
            _ = router.PathFor("t-counted", ("id", i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        Assert.Equal(1, reads - before);

        router.Navigate("/users/1");                                 // a match may change the tables: walked again
        before = reads;
        _ = router.PathFor("t-counted", ("id", "2"));
        _ = router.PathFor("t-counted", ("id", "3"));
        Assert.Equal(1, reads - before);
    }

    [Fact]
    public void Rows_that_each_show_a_Routes_and_ask_for_a_path_read_the_outer_table_once()
    {
        var reads = 0;
        var rows = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 50).ToArray());
        Node Row(int i) => Div(
            Routes(Route("/", () => P("Row"), name: "t-row-" + i)),
            P(router.PathFor("t-list")));                             // asked while the page is built, row by row
        var counted = new Counted(() => reads++, [Route("/", () => Div(Each(rows, i => i, Row)), name: "t-list")]);
        App.Mount(new Lambda(() => Div(counted)), "#app");

        // One read to match, one for the first PathFor; each later row adds only its own table.
        Assert.Equal(2, reads);
        Assert.True(router.HasRoute("t-row-49"));
        Assert.Equal("/", router.PathFor("t-row-7"));

        // A row shown after the names were made is found without walking the outer table again.
        rows.Value = [.. rows.Peek(), 50];
        Assert.Equal("/", router.PathFor("t-row-50"));
        Assert.Equal(2, reads);

        // A row that goes drops the names: walked again, without it.
        rows.Value = rows.Peek().Where(i => i != 3).ToArray();
        Assert.False(router.HasRoute("t-row-3"));
        Assert.True(router.HasRoute("t-row-50"));
        Assert.Equal(3, reads);
    }

    [Fact]
    public void A_Routes_shown_later_in_a_prefix_routes_page_gets_that_route_as_its_parent()
    {
        router.Navigate("/org/acme");
        var tabs = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home"), name: "t-home"),
            Route("/org/{org}/*", () => Section(When(() => tabs.Value, () => Div(Routes(
                Route("/", () => P("Overview")),
                Route("/members/{member}", p => P("Member"), name: "t-member"))))), name: "t-org")))), "#app");

        Assert.False(router.HasRoute("t-member"));                     // names made before the tabs are shown

        tabs.Value = true;
        Assert.Equal("/org/acme/members/ada", router.PathFor("t-member", ("org", "acme"), ("member", "ada")));
    }

    [Fact]
    public void An_outlet_shown_while_a_queued_table_is_read_gets_its_names_too()
    {
        var showHooked = new Signal<bool>(false);
        var showLate = new Signal<bool>(false);
        var armed = false;
        // Its table read shows another outlet, as a GetRoutes override with a side effect could.
        var hooked = new Counted(() => { if (armed) { armed = false; showLate.Value = true; } }, [Route("/", () => P("Hooked"), name: "t-hooked")]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => showHooked.Value, () => Div(hooked)),
            When(() => showLate.Value, () => Div(Routes(Route("/", () => P("Late"), name: "t-late")))))), "#app");

        Assert.True(router.HasRoute("t-home"));                         // names made
        showHooked.Value = true;                                        // queued
        armed = true;

        Assert.True(router.HasRoute("t-hooked"));
        Assert.True(router.HasRoute("t-late"));                         // queued while the queue was read
        Assert.Equal("/", router.PathFor("t-late"));
    }

    [Fact]
    public void An_outlet_that_goes_while_a_queued_table_is_read_has_the_names_made_again()
    {
        var showOld = new Signal<bool>(true);
        var showPlain = new Signal<bool>(false);
        var showHooked = new Signal<bool>(false);
        var armed = false;
        // Its table read hides an outlet the names already hold, which drops them.
        var hooked = new Counted(() => { if (armed) { armed = false; showOld.Value = false; } }, [Route("/", () => P("Hooked"), name: "t-hooked")]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => showOld.Value, () => Div(Routes(Route("/", () => P("Old"), name: "t-old")))),
            When(() => showPlain.Value, () => Div(Routes(Route("/", () => P("Plain"), name: "t-plain")))),
            When(() => showHooked.Value, () => Div(hooked)))), "#app");

        Assert.True(router.HasRoute("t-old"));                          // names made, with the old outlet
        showPlain.Value = true;                                         // queued second: read after the hooked one
        showHooked.Value = true;
        armed = true;

        Assert.True(router.HasRoute("t-hooked"));
        Assert.False(router.HasRoute("t-old"));
        Assert.True(router.HasRoute("t-plain"));
        Assert.True(router.HasRoute("t-home"));
        Assert.Equal("/", router.PathFor("t-plain"));
    }

    [Fact]
    public void Two_outlets_queued_together_are_both_added()
    {
        var show = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => show.Value, () => Div(
                Routes(Route("/", () => P("A"), name: "t-a")),
                Routes(Route("/", () => P("B"), name: "t-b")))))), "#app");

        Assert.True(router.HasRoute("t-home"));
        show.Value = true;

        Assert.True(router.HasRoute("t-a"));
        Assert.True(router.HasRoute("t-b"));
    }

    [Fact]
    public void A_table_that_throws_is_read_again()
    {
        var show = new Signal<bool>(false);
        var fail = false;
        var hooked = new Counted(
            () => { if (fail) { fail = false; throw new InvalidOperationException("table"); } },
            [Route("/", () => P("Hooked"), name: "t-hooked")]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => show.Value, () => Div(
                hooked,
                Routes(Route("/", () => P("Plain"), name: "t-plain")))))), "#app");
        Assert.True(router.HasRoute("t-home"));

        show.Value = true;
        fail = true;
        Assert.Throws<InvalidOperationException>(() => router.HasRoute("t-hooked"));

        Assert.True(router.HasRoute("t-hooked"));
        Assert.True(router.HasRoute("t-plain"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_throw_at_any_place_in_the_queue_loses_no_names(int failing)
    {
        var show = new Signal<bool>(false);
        var fails = 0;
        Counted Table(int at) => new(
            () => { if (at == failing && fails > 0) { fails--; throw new InvalidOperationException("table"); } },
            [Route("/", () => P("Page"), name: "t-" + at)]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => show.Value, () => Div(Table(0), Table(1), Table(2))))), "#app");
        Assert.True(router.HasRoute("t-home"));

        show.Value = true;
        fails = 2;                                                      // the walk of every table throws as well
        Assert.Throws<InvalidOperationException>(() => router.HasRoute("t-home"));
        Assert.Throws<InvalidOperationException>(() => router.PathFor("t-0"));

        Assert.Equal("/", router.PathFor("t-0"));                       // one path: no name was added twice
        Assert.Equal("/", router.PathFor("t-1"));
        Assert.Equal("/", router.PathFor("t-2"));
        Assert.True(router.HasRoute("t-home"));
    }

    [Fact]
    public void An_outlet_shown_by_a_table_that_then_throws_gets_its_names()
    {
        var showHooked = new Signal<bool>(false);
        var showLate = new Signal<bool>(false);
        var armed = false;
        var hooked = new Counted(
            () => { if (armed) { armed = false; showLate.Value = true; throw new InvalidOperationException("table"); } },
            [Route("/", () => P("Hooked"), name: "t-hooked")]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => showHooked.Value, () => Div(hooked)),
            When(() => showLate.Value, () => Div(Routes(Route("/", () => P("Late"), name: "t-late")))))), "#app");
        Assert.True(router.HasRoute("t-home"));

        showHooked.Value = true;
        armed = true;
        Assert.Throws<InvalidOperationException>(() => router.HasRoute("t-late"));

        Assert.True(router.HasRoute("t-late"));
        Assert.True(router.HasRoute("t-hooked"));
    }

    [Fact]
    public void An_outlet_shown_after_a_throw_and_one_that_went_are_both_right_at_the_next_lookup()
    {
        var showHooked = new Signal<bool>(false);
        var showOld = new Signal<bool>(true);
        var showNew = new Signal<bool>(false);
        var fail = false;
        var hooked = new Counted(
            () => { if (fail) { fail = false; throw new InvalidOperationException("table"); } },
            [Route("/", () => P("Hooked"), name: "t-hooked")]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => showHooked.Value, () => Div(hooked)),
            When(() => showOld.Value, () => Div(Routes(Route("/", () => P("Old"), name: "t-old")))),
            When(() => showNew.Value, () => Div(Routes(Route("/", () => P("New"), name: "t-new")))))), "#app");
        Assert.True(router.HasRoute("t-old"));

        showHooked.Value = true;
        fail = true;
        Assert.Throws<InvalidOperationException>(() => router.HasRoute("t-hooked"));
        showOld.Value = false;
        showNew.Value = true;

        Assert.True(router.HasRoute("t-hooked"));
        Assert.True(router.HasRoute("t-new"));
        Assert.False(router.HasRoute("t-old"));
    }

    [Fact]
    public void A_table_read_can_look_a_name_up_itself()
    {
        var show = new Signal<bool>(false);
        var asked = 0;
        var hooked = new Counted(
            () => { if (asked == 1) { asked = 2; Assert.True(router.HasRoute("t-plain")); } },
            [Route("/", () => P("Hooked"), name: "t-hooked")]);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), name: "t-home")),
            When(() => show.Value, () => Div(
                Routes(Route("/", () => P("Plain"), name: "t-plain")),
                hooked)))), "#app");
        Assert.True(router.HasRoute("t-home"));

        show.Value = true;
        asked = 1;                                                      // queued last, so read first

        Assert.True(router.HasRoute("t-hooked"));
        Assert.Equal(2, asked);
        Assert.True(router.HasRoute("t-plain"));
    }

    /// <summary>An outlet that counts the reads of its table.</summary>
    private sealed class Counted : RouteOutlet
    {
        private readonly Action read;
        private readonly Route[] table;

        public Counted(Action read, Route[] table)
        {
            this.read = read;
            this.table = table;
        }

        protected internal override IReadOnlyList<Route> GetRoutes()
        {
            read();
            return table;
        }
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
