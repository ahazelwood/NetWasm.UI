using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Guards with navigation started inside a guard, self-redirects, and path variants of the same page.</summary>
public class RouterGuardEdgeTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterGuardEdgeTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private int Position => ((IBrowserHistory)history).Position;

    private static Node Shell() =>
        Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home")),
            Route("/a", () => H1("A")),
            Route("/b", () => H1("B")),
            Route("/login", () => H1("Login"))));

    [Fact]
    public async Task A_navigation_started_inside_a_guard_wins_and_later_guards_skip_the_old_one()
    {
        App.Mount(new Lambda(Shell), "#app");
        var seen = new List<string>();
        router.BeforeNavigate(nav =>
        {
            seen.Add("first " + nav.To);
            if (nav.To == "/a")
            {
                router.Navigate("/login");       // not Redirect: a plain navigation from inside the guard
            }

            return new ValueTask<bool>(true);
        });
        router.BeforeNavigate(nav =>
        {
            seen.Add("second " + nav.To);
            return new ValueTask<bool>(true);
        });

        var done = router.NavigateAsync("/a");

        Assert.True(done.IsCompleted);
        Assert.False(await done);                        // replaced by the navigation to /login
        Assert.Equal("/login", router.Path.Value);
        Assert.Equal("/login", history.Path);
        Assert.Equal(1, Position);                       // one entry, not two
        Assert.Contains("<h1>Login</h1>", Dom.Html);
        Assert.Equal(["first /a", "first /login", "second /login"], seen);
    }

    [Fact]
    public void A_guard_that_navigates_and_then_refuses_leaves_the_new_navigation_alone()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/a")
            {
                router.Navigate("/b");
                return new ValueTask<bool>(false);
            }

            return new ValueTask<bool>(true);
        });

        router.Navigate("/a");

        Assert.Equal("/b", router.Path.Value);
        Assert.Equal("/b", history.Path);
        Assert.Contains("<h1>B</h1>", Dom.Html);
    }

    [Fact]
    public async Task A_guard_that_navigates_and_answers_later_does_not_leave_the_old_navigation_waiting()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/a")
            {
                router.Navigate("/b");
                return new ValueTask<bool>(answer.Task);
            }

            return new ValueTask<bool>(true);
        });

        var first = router.NavigateAsync("/a");

        Assert.True(first.IsCompleted);                  // finished as replaced, not waiting for an answer nobody needs
        Assert.False(await first);
        Assert.Equal("/b", router.Path.Value);
        answer.SetResult(true);
        Assert.Equal("/b", router.Path.Value);
    }

    [Fact]
    public async Task A_navigation_started_inside_an_async_guards_continuation_cancels_the_waiting_one()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(nav => nav.To == "/a" ? new ValueTask<bool>(answer.Task) : new ValueTask<bool>(true));

        var first = router.NavigateAsync("/a");
        Assert.False(first.IsCompleted);

        router.Navigate("/b");                           // the user clicks elsewhere while the guard waits
        answer.SetResult(true);                          // the late answer must not take the app to /a

        Assert.False(await first);
        Assert.Equal("/b", router.Path.Value);
        Assert.Contains("<h1>B</h1>", Dom.Html);
    }

    [Fact]
    public async Task A_guard_that_redirects_to_its_own_target_is_dropped_as_a_loop()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            var hops = 0;
            router.BeforeNavigate(nav =>
            {
                hops++;
                nav.Redirect(nav.To);
                return new ValueTask<bool>(true);
            });
            App.Mount(new Lambda(Shell), "#app");

            Assert.False(await router.NavigateAsync("/a"));

            Assert.Equal(NavigationPipeline.MaxRedirects + 1, hops);
            Assert.Equal("/", router.Path.Value);
            Assert.Equal(0, Position);
            Assert.Contains("kept redirecting", Assert.Single(errors));
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public async Task A_redirect_to_the_current_page_stays_and_reports_false()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.BeforeNavigate(nav =>
        {
            nav.Redirect("/");
            return new ValueTask<bool>(true);
        });

        Assert.False(await router.NavigateAsync("/a"));

        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, Position);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Theory]
    [InlineData("/A")]
    [InlineData("/a/")]
    [InlineData("/a?x=1")]
    [InlineData("/a#top")]
    public void A_variant_of_the_same_path_keeps_the_page_and_skips_its_leave_guard(string variant)
    {
        var leaves = 0;
        var built = 0;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/a", () =>
            {
                built++;
                router.BeforeLeave(_ =>
                {
                    leaves++;
                    return new ValueTask<bool>(true);
                });
                return H1("A");
            })))), "#app");
        router.BeforeNavigate(_ => new ValueTask<bool>(true));
        router.Navigate("/a");
        Assert.Equal(1, built);

        router.Navigate(variant);

        Assert.Equal(variant, router.Path.Value);
        Assert.Equal(1, built);                          // same route, same parameters: the page stays
        Assert.Equal(0, leaves);
    }

    [Fact]
    public void The_empty_path_is_the_root()
    {
        App.Mount(new Lambda(Shell), "#app");
        var seen = new List<string>();
        router.BeforeNavigate(nav =>
        {
            seen.Add(nav.To);
            return new ValueTask<bool>(true);
        });

        router.Navigate("/a");
        router.Navigate("");

        Assert.Equal(["/a", ""], seen);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }
    [Fact]
    public async Task The_title_and_Match_change_only_when_a_waiting_navigation_commits()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home"), title: "Home"),
            Route("/a", () => H1("A"), title: "A"),
            Route("/b", () => H1("B"), title: "B")))), "#app");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(nav => nav.To == "/a" ? new ValueTask<bool>(answer.Task) : new ValueTask<bool>(true));
        Assert.Equal("Home", history.Title);

        var first = router.NavigateAsync("/a");
        Assert.Equal("Home", history.Title);             // nothing shows the target while its guard waits
        Assert.Equal("/", Assert.Single(router.Match.Value).Route.Pattern.Pattern);

        answer.SetResult(false);
        Assert.False(await first);
        Assert.Equal("Home", history.Title);

        router.Navigate("/b");
        Assert.Equal("B", history.Title);
    }

    [Fact]
    public async Task A_token_read_after_the_navigation_was_replaced_is_already_cancelled()
    {
        App.Mount(new Lambda(Shell), "#app");
        NavigationRequest? first = null;
        var answer = new TaskCompletionSource<bool>();
        using var guard = router.BeforeNavigate(nav =>
        {
            if (nav.To == "/a")
            {
                first = nav;                              // the guard doesn't read the token yet
                return new ValueTask<bool>(answer.Task);
            }

            return new ValueTask<bool>(true);
        });
        var done = router.NavigateAsync("/a");

        router.Navigate("/b");                            // replaces the navigation to /a

        Assert.True(first!.CancellationToken.IsCancellationRequested);
        Assert.True(done.IsCompleted);
        Assert.False(await done);
        answer.SetResult(true);                           // a late answer changes nothing
        Assert.Equal("/b", history.Path);
    }

    [Fact]
    public void ToMatch_is_read_once_and_is_empty_once_the_router_is_gone()
    {
        App.Mount(new Lambda(Shell), "#app");
        NavigationRequest? request = null;
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(nav =>
        {
            request = nav;
            return new ValueTask<bool>(answer.Task);
        });
        _ = router.NavigateAsync("/a");
        var first = request!.ToMatch;
        Assert.Equal("/a", Assert.Single(first).Route.Pattern.Pattern);
        Assert.Same(first, request.ToMatch);              // read once

        router.Navigate("/b");                            // a new request, read only after the router is gone
        Router.Reset();

        Assert.Empty(request.ToMatch);
    }

    [Fact]
    public async Task A_router_installed_while_a_guard_waits_drops_the_navigation()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(_ => new ValueTask<bool>(answer.Task));
        var done = router.NavigateAsync("/a");
        Assert.False(done.IsCompleted);

        Router.Install(new MemoryHistory("/"));          // the app starts over with another router
        answer.SetResult(true);

        Assert.True(done.IsCompleted);                    // NavigateAsync doesn't hang
        Assert.False(await done);
        Assert.Equal("/", history.Path);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public async Task NavigateAsync_with_query_pairs_goes_through_the_guards()
    {
        App.Mount(new Lambda(Shell), "#app");
        var seen = new List<string>();
        router.BeforeNavigate(nav =>
        {
            seen.Add(nav.To);
            return new ValueTask<bool>(true);
        });

        var done = router.NavigateAsync("/a", [("page", "2"), ("q", "x y")], replace: true);

        Assert.True(await done);
        Assert.Equal(["/a?page=2&q=x%20y"], seen);
        Assert.Equal("/a?page=2&q=x%20y", history.Path);
        Assert.Equal(0, Position);                        // replace: no new entry
    }

    [Fact]
    public void A_not_found_page_is_kept_between_unmatched_paths_and_asked_when_left()
    {
        var asked = new List<string>();
        App.Mount(new Lambda(() => Div(Routes(
            () =>
            {
                router.BeforeLeave(nav =>
                {
                    asked.Add(nav.To);
                    return new ValueTask<bool>(true);
                });
                return P("404");
            },
            Route("/", () => H1("Home"))))), "#app");
        router.Navigate("/nowhere");

        router.Navigate("/elsewhere");                    // still not found: the page stays, so it isn't left
        router.Navigate("/");

        Assert.Equal(["/"], asked);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public void ToMatch_skips_an_inner_outlet_that_is_gone()
    {
        var inner = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/settings", () => Section(new Show(() => inner.Value, () => Div(Routes()))), children:
            [
                Route("/", () => P("Overview")),
                Route("/profile", () => P("Profile")),
            ])))), "#app");
        router.Navigate("/settings");
        inner.Value = false;                              // the layout's inner outlet goes, and none replaces it
        IReadOnlyList<RouteMatch>? matches = null;
        router.BeforeNavigate(nav =>
        {
            matches = nav.ToMatch;
            return new ValueTask<bool>(true);
        });

        router.Navigate("/settings/profile");

        // The declared children still match, the default way.
        Assert.Equal(["/settings/*", "/profile"], matches!.Select(m => m.Route.Pattern.Pattern));
        Assert.Equal("/settings/profile", history.Path);
        Assert.DoesNotContain("<p>Profile</p>", Dom.Html);  // nothing shows the children now
    }

    [Fact]
    public void Disposing_a_guard_twice_is_harmless()
    {
        App.Mount(new Lambda(Shell), "#app");
        var asked = 0;
        var guard = router.BeforeNavigate(_ =>
        {
            asked++;
            return new ValueTask<bool>(true);
        });

        guard.Dispose();
        guard.Dispose();
        router.Navigate("/a");

        Assert.Equal(0, asked);
        Assert.Equal("/a", history.Path);
    }
}
