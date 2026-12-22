using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// When <see cref="RouterOptions.Focus"/> and <see cref="RouterOptions.Announce"/> act: after a navigation to another
/// path has committed, and never on the first page, for a query or fragment change, for the path already shown, for a
/// refused navigation, or with the options off. Where focus goes in the page (the selector, main, the first heading)
/// is the browser module's part, checked in the browser tests.
/// </summary>
public class RouterFocusTests : RendererTest
{
    private readonly MemoryHistory history = new("/");

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Router Install(RouterOptions? options = null) =>
        Router.Install(history, options ?? new RouterOptions { Focus = true, Announce = true });

    private static Node Shell() =>
        Div(Main(Routes(
            () => H1("Not found"),
            Route("/", () => H1("Home")),
            Route("/a", () => H1("Page A")),
            Route("/b", () => H1("Page B")),
            Route("/users/{id}", p => H1("User " + p.Get("id"))),
            Route("/plain", () => P("No heading")).ReloadOnSameLink())));

    private void Mount() => App.Mount(new Lambda(Shell), "#app");

    [Theory]
    [InlineData(null, "/", false)]                    // the first page: the browser announced the load itself
    [InlineData("/a", "/a?x=1", false)]               // query only: the page is kept
    [InlineData("/a?x=1", "/a?x=2", false)]
    [InlineData("/a?x=1", "/a", false)]
    [InlineData("/a", "/a#part", false)]              // a fragment jump within the page
    [InlineData("/a#one", "/a#two", false)]
    [InlineData("/a#part", "/a", false)]
    [InlineData("/a", "/a/", false)]                  // route matching ignores a trailing slash
    [InlineData("/", "", false)]                      // the empty path is the root
    [InlineData("/?x=1", "/", false)]
    [InlineData("/a?next=/b", "/a?next=/c", false)]   // a slash in the query is not part of the path
    [InlineData("/a", "/b", true)]
    [InlineData("/users/1", "/users/2", true)]        // the same route with other parameters is another page
    [InlineData("/a#part", "/b#part", true)]          // another page, even with a fragment
    [InlineData("/a?q=1", "/b?q=1", true)]
    [InlineData("/a", "/a/b", true)]
    [InlineData("/a", "/A", true)]                    // compared as written: acting on a kept page is harmless
    public void Another_page_is_another_path_before_the_query_and_fragment(string? shown, string next, bool expected) =>
        Assert.Equal(expected, PageAnnouncer.IsOtherPage(shown, next));

    [Fact]
    public void Without_options_nothing_is_called()
    {
        Router.Install(history);
        Mount();

        Router.Current!.Navigate("/a");
        history.Back();

        Assert.Empty(Dom.Announcements);
    }

    [Fact]
    public void With_both_options_off_nothing_is_called()
    {
        var router = Install(new RouterOptions { FocusTarget = "#content" });
        Mount();

        router.Navigate("/a");

        Assert.Empty(Dom.Announcements);
    }

    [Fact]
    public void Nothing_happens_on_the_first_page()
    {
        Install();
        Mount();

        Assert.Empty(Dom.Announcements);
    }

    [Fact]
    public void A_navigation_to_another_page_calls_the_host_once_the_new_page_is_in_the_document()
    {
        var router = Install();
        Mount();

        router.Navigate("/a");

        var call = Assert.Single(Dom.Announcements);
        Assert.True(call.Focus);
        Assert.True(call.Announce);
        Assert.Equal("", call.FocusTarget);                    // the default: main, then the first heading
        Assert.Contains("<h1>Page A</h1>", call.Html);          // not the page it came from
        Assert.DoesNotContain("<h1>Home</h1>", call.Html);
    }

    [Theory]
    [InlineData(true, false, null, "")]
    [InlineData(false, true, null, "")]
    [InlineData(true, true, "#content > h2", "#content > h2")]
    public void The_options_are_passed_as_given(bool focus, bool announce, string? target, string expected)
    {
        var router = Install(new RouterOptions { Focus = focus, Announce = announce, FocusTarget = target });
        Mount();

        router.Navigate("/a");

        var call = Assert.Single(Dom.Announcements);
        Assert.Equal((focus, expected, announce), (call.Focus, call.FocusTarget, call.Announce));
    }

    [Fact]
    public void A_query_only_change_and_a_fragment_jump_do_nothing()
    {
        var router = Install();
        Mount();
        router.Navigate("/a");
        Dom.Announcements.Clear();

        router.Navigate("/a?sort=name");
        router.Navigate("/a?sort=date");
        router.Navigate("/a?sort=date#reviews");
        router.Navigate("/a#top");
        router.Navigate("/a/");

        Assert.Empty(Dom.Announcements);
    }

    [Fact]
    public void A_navigation_to_the_path_shown_and_a_reload_do_nothing()
    {
        var router = Install();
        Mount();
        router.Navigate("/plain");
        Dom.Announcements.Clear();

        router.Navigate("/plain");                              // ReloadOnSameLink: rebuilds the page, same path
        router.Reload();

        Assert.Empty(Dom.Announcements);
    }

    [Fact]
    public void The_same_route_with_other_parameters_and_back_and_forward_call_it()
    {
        var router = Install();
        Mount();

        router.Navigate("/users/1");
        router.Navigate("/users/2");
        history.Back();
        history.Forward();

        Assert.Equal(4, Dom.Announcements.Count);
        Assert.Contains("<h1>User 1</h1>", Dom.Announcements[2].Html);
        Assert.Contains("<h1>User 2</h1>", Dom.Announcements[3].Html);
    }

    [Fact]
    public void Two_navigations_in_one_update_call_it_once_for_the_last_page()
    {
        var router = Install();
        Mount();

        Scheduler.Batch(() =>
        {
            router.Navigate("/a");
            router.Navigate("/b");
        });

        var call = Assert.Single(Dom.Announcements);
        Assert.Contains("<h1>Page B</h1>", call.Html);
    }

    [Fact]
    public void A_navigation_a_guard_refuses_does_nothing_and_one_it_allows_calls_it()
    {
        var router = Install();
        Mount();
        var allow = false;
        router.BeforeNavigate(_ => new ValueTask<bool>(allow));

        router.Navigate("/a");
        Assert.Empty(Dom.Announcements);

        allow = true;
        router.Navigate("/a");
        Assert.Single(Dom.Announcements);
    }

    [Fact]
    public async Task A_navigation_a_guard_redirects_calls_it_for_the_page_it_ends_on()
    {
        var router = Install();
        Mount();
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/a")
            {
                nav.Redirect("/b");
            }

            return new ValueTask<bool>(true);
        });

        await router.NavigateAsync("/a");

        var call = Assert.Single(Dom.Announcements);
        Assert.Contains("<h1>Page B</h1>", call.Html);
    }

    [Fact]
    public void A_page_without_a_heading_or_a_main_still_calls_it()
    {
        // Which element gets focus is decided in the page by the browser module: main, else the first heading, else
        // none. Whether to act doesn't depend on either.
        var router = Install();
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => P("Home")),
            Route("/a", () => P("A"))))), "#app");

        router.Navigate("/a");

        var call = Assert.Single(Dom.Announcements);
        Assert.DoesNotContain("<main", call.Html);
        Assert.DoesNotContain("<h1", call.Html);
    }

    [Fact]
    public void A_router_replaced_by_another_stops_watching()
    {
        Install();
        var plain = Router.Install(history);                    // the next Install disposes the first router
        Mount();

        plain.Navigate("/a");
        history.Back();

        Assert.Empty(Dom.Announcements);
    }

    [Fact]
    public void Installed_while_a_component_builds_it_outlives_that_component()
    {
        // Installed unowned: disposing what was building at the time must not stop it.
        var shown = new Signal<bool>(true);
        Router? router = null;
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () =>
        {
            router = Install();
            return P("installer");
        }))), "#app");
        shown.Value = false;

        router!.Navigate("/a");

        Assert.Single(Dom.Announcements);
    }

    [Fact]
    public void Null_options_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => Router.Install(history, (RouterOptions)null!));
    }

    [Fact]
    public void Install_with_null_as_its_second_argument_still_means_the_base_path()
    {
        // Overload resolution: (history, string? basePath) takes every argument as given, so it wins over the options
        // overload, which would need its default basePath; code written before the options compiles as it did.
        var router = Router.Install(history, null);

        Assert.Equal("", router.BasePath);
    }
}
