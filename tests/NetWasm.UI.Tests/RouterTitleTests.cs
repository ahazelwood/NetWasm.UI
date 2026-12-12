using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Titles from route parameters, <see cref="Html.PageTitle(string)"/>, and <see cref="IHistory.SetTitle"/>.</summary>
public class RouterTitleTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterTitleTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    // A title from parameters

    [Fact]
    public void A_title_from_the_parameters_follows_them()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home"), title: "Home"),
            Route("/users/{id}", p => P("User " + p.Get("id")), title: p => "User " + p.Get("id"))))), "#app");

        router.Navigate("/users/42");
        Assert.Equal("User 42", history.Title);

        router.Navigate("/users/7");                      // the same route, other parameters
        Assert.Equal("User 7", history.Title);

        router.Navigate("/");
        Assert.Equal("Home", history.Title);
    }

    [Fact]
    public void A_title_from_the_parameters_that_is_null_leaves_the_layouts()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/users/*", () => Section(Routes(
                Route("/{id}", p => P(p.Get("id")), title: p => p.Get("id") == "new" ? null : "User " + p.Get("id")))),
                title: "Users")))), "#app");

        router.Navigate("/users/new");
        Assert.Equal("Users", history.Title);

        router.Navigate("/users/3");
        Assert.Equal("User 3", history.Title);
    }

    [Fact]
    public void A_route_with_a_title_from_parameters_has_no_fixed_title_and_keeps_its_meta()
    {
        var meta = new object();
        var route = Route("/users/{id}", () => P("User"), title: p => "User " + p.Get("id"), meta: meta);
        App.Mount(new Lambda(() => Div(Routes(route))), "#app");
        router.Navigate("/users/5");

        Assert.Null(route.Title);
        Assert.Same(meta, Assert.Single(router.Match.Value).Route.Meta);
        Assert.Equal("User 5", history.Title);
    }

    // PageTitle

    [Fact]
    public void A_page_title_wins_over_the_routes_and_goes_with_its_page()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home"), title: "Home"),
            Route("/about", () => Div(PageTitle("About us"), H1("About")), title: "About")))), "#app");
        Assert.Equal("Home", history.Title);

        router.Navigate("/about");
        Assert.Equal("About us", history.Title);
        Assert.Contains("<div><h1>About</h1></div>", Dom.Html);     // renders nothing of its own

        router.Navigate("/");
        Assert.Equal("Home", history.Title);
        Assert.Null(router.LastPageTitle);
    }

    [Fact]
    public void A_page_title_follows_its_signal_and_null_leaves_the_routes()
    {
        var name = new Signal<string?>(null);
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => Div(PageTitle(() => name.Value), H1("Home")), title: "Home")))), "#app");
        Assert.Equal("Home", history.Title);

        name.Value = "Ada";
        Assert.Equal("Ada", history.Title);
        var sets = history.TitleSets;

        name.Value = "Ada";                               // no change: no call
        Assert.Equal(sets, history.TitleSets);

        name.Value = null;
        Assert.Equal("Home", history.Title);
    }

    [Fact]
    public void A_page_title_works_with_no_route_titles_and_restores_the_documents()
    {
        var shown = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"))),
            new Show(() => shown.Value, () => Span(PageTitle("Busy"))))), "#app");
        Assert.Equal("Busy", history.Title);

        shown.Value = false;

        Assert.Null(history.Title);
    }

    [Fact]
    public void The_page_title_built_last_wins_and_the_others_take_over_in_turn()
    {
        var a = new Signal<bool>(true);
        var b = new Signal<bool>(true);
        var c = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            new Show(() => a.Value, () => Span(PageTitle("A"))),
            new Show(() => b.Value, () => Span(PageTitle("B"))),
            new Show(() => c.Value, () => Span(PageTitle("C"))))), "#app");
        Assert.Equal("C", history.Title);

        b.Value = false;                                  // one in the middle goes
        Assert.Equal("C", history.Title);

        c.Value = false;                                  // the last goes: the one before it, skipping the gone one
        Assert.Equal("A", history.Title);

        b.Value = true;                                   // built again: last now
        Assert.Equal("B", history.Title);

        a.Value = false;                                  // the first goes
        b.Value = false;
        Assert.Null(history.Title);
        Assert.Null(router.LastPageTitle);
    }

    [Fact]
    public void A_page_title_with_a_value_wins_over_a_later_one_without()
    {
        var later = new Signal<string?>(null);
        var shown = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(
            PageTitle("First"),
            new Show(() => shown.Value, () => Span(PageTitle(() => later.Value))))), "#app");
        shown.Value = true;                               // built last, but no value yet
        Assert.Equal("First", history.Title);

        later.Value = "Later";
        Assert.Equal("Later", history.Title);
    }

    [Fact]
    public void A_child_pages_title_wins_over_its_layouts_though_the_child_is_built_first()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/docs/*", () => Div(
                PageTitle("Docs (layout)"),               // applied after the Section below is built
                Section(Routes(
                    Route("/intro", () => Div(PageTitle("Intro (page)"), P("Intro"))),
                    Route("/api", () => P("API"), title: "API"),
                    Route("/faq", () => P("FAQ"))))),
                title: "Docs")))), "#app");

        router.Navigate("/docs/intro");                   // a page title in the child page, the deepest
        Assert.Equal("Intro (page)", history.Title);

        router.Navigate("/docs/api");                     // a route title in the child beats the layout's page title
        Assert.Equal("API", history.Title);

        router.Navigate("/docs/faq");                     // nothing in the child: the layout's page title beats its route's
        Assert.Equal("Docs (layout)", history.Title);
    }

    [Fact]
    public void A_page_title_outside_any_route_page_applies_only_without_route_titles()
    {
        App.Mount(new Lambda(() => Div(
            PageTitle("Shell"),
            Routes(
                Route("/", () => H1("Home"), title: "Home"),
                Route("/plain", () => H1("Plain"))))), "#app");
        Assert.Equal("Home", history.Title);

        router.Navigate("/plain");

        Assert.Equal("Shell", history.Title);
    }

    [Fact]
    public void The_same_page_title_shown_again_counts_once()
    {
        var title = PageTitle("Again");
        var shown = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(new Show(() => shown.Value, () => Span(title)))), "#app");

        shown.Value = false;
        Assert.Null(history.Title);

        shown.Value = true;
        Assert.Equal("Again", history.Title);
        Assert.Null(router.LastPageTitle!.Before);
    }

    [Fact]
    public void A_page_title_applied_twice_while_shown_counts_once()
    {
        var title = PageTitle("Twice");
        App.Mount(new Lambda(() => Div(Span(title), Span(title))), "#app");

        Assert.Equal("Twice", history.Title);
        Assert.Null(router.LastPageTitle!.Before);
    }

    [Fact]
    public void A_page_title_without_a_router_does_nothing()
    {
        Router.Reset();

        App.Mount(new Lambda(() => Div(PageTitle("Nowhere"), H1("Hi"))), "#app");

        Assert.Contains("<div><h1>Hi</h1></div>", Dom.Html);
        Assert.Null(history.Title);
    }

    [Fact]
    public void A_page_title_that_goes_after_the_router_is_replaced_leaves_the_new_router_alone()
    {
        var shown = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(new Show(() => shown.Value, () => Span(PageTitle("Old"))))), "#app");
        Assert.Equal("Old", history.Title);
        var next = new MemoryHistory("/");
        var replaced = Router.Install(next);

        shown.Value = false;

        Assert.Null(replaced.LastPageTitle);
        Assert.Equal(0, next.TitleSets);                  // nothing to set: no title, as before
        Assert.Equal("Old", history.Title);               // the old router's history is left as it was
    }

    [Fact]
    public void A_page_title_does_not_track_what_route_titles_read()
    {
        var suffix = new Signal<string>("!");
        var runs = 0;
        App.Mount(new Lambda(() => Div(
            Routes(Route("/", () => H1("Home"), title: _ => "Home" + suffix.Value)),
            PageTitle(() => { runs++; return null; }))), "#app");
        Assert.Equal("Home!", history.Title);
        var before = runs;

        suffix.Value = "?";                               // read while the page title's effect worked the title out

        Assert.Equal(before, runs);
    }

    [Fact]
    public void A_page_title_and_its_page_change_in_one_update_with_one_call()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => Div(PageTitle("Home page")), title: "Home"),
            Route("/b", () => Div(PageTitle("B page")), title: "B")))), "#app");
        var sets = history.TitleSets;

        router.Navigate("/b");

        Assert.Equal(("B page", sets + 1), (history.Title, history.TitleSets));
    }

    [Fact]
    public void The_first_of_three_page_titles_goes_from_the_end_of_the_list()
    {
        var a = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            new Show(() => a.Value, () => Span(PageTitle("A"))),
            Span(PageTitle("B")),
            Span(PageTitle("C")))), "#app");

        a.Value = false;                                  // two links back from the last

        Assert.Equal("C", history.Title);
        Assert.Equal("B", router.LastPageTitle!.Before!.Value);
        Assert.Null(router.LastPageTitle.Before.Before);
    }

    [Fact]
    public void Outside_an_update_a_page_title_is_set_and_cleared_at_once()
    {
        var scope = new Scope();

        scope.Run(() => Div(PageTitle("Loose")));         // no batch or flush around it
        Assert.Equal("Loose", history.Title);

        scope.Dispose();
        Assert.Null(history.Title);
    }

    [Fact]
    public void A_page_title_never_shown_disposes_quietly()
    {
        ((IDisposable)PageTitle("Unused")).Dispose();

        Assert.Null(router.LastPageTitle);
        Assert.Equal(0, history.TitleSets);
    }

    [Fact]
    public void A_title_update_queued_before_the_router_is_replaced_is_dropped()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home"), title: "Home"),
            Route("/b", () => H1("B"), title: "B")))), "#app");
        var next = new MemoryHistory("/");
        _ = new Effect(() =>
        {
            // Runs after the outlet in the same flush: the old router has queued its title by then.
            if (router.Path.Value == "/b")
            {
                Router.Install(next);
            }
        });

        router.Navigate("/b");

        Assert.NotSame(router, Router.Current);
        Assert.Equal("Home", history.Title);              // the old router no longer sets it
        Assert.Equal(0, next.TitleSets);
    }

    // IHistory.SetTitle

    [Fact]
    public void A_custom_history_gets_titles_by_implementing_SetTitle()
    {
        var custom = new TitledHistory("/");
        var r = Router.Install(custom);
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home"), title: "Home"),
            Route("/plain", () => H1("Plain"))))), "#app");

        r.Navigate("/plain");

        Assert.Equal(["Home", null], custom.Titles);
    }

    [Fact]
    public void A_custom_history_without_SetTitle_ignores_titles()
    {
        IHistory plain = new PlainHistory("/");
        Router.Install(plain);
        App.Mount(new Lambda(() => Div(PageTitle("Ignored"), Routes(Route("/", () => H1("Home"), title: "Home")))), "#app");

        plain.SetTitle("direct");                         // the default does nothing

        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    private sealed class PlainHistory(string path) : IHistory
    {
        public string Path { get; private set; } = path;

        public event Action<string>? Changed { add { } remove { } }

        public void Navigate(string path, bool replace) => Path = path;
    }

    private sealed class TitledHistory(string path) : IHistory
    {
        public List<string?> Titles { get; } = [];

        public string Path { get; private set; } = path;

        public event Action<string>? Changed { add { } remove { } }

        public void Navigate(string path, bool replace) => Path = path;

        public void SetTitle(string? title) => Titles.Add(title);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
