using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A back or forward step that waits on a guard has already moved the URL. These cover a newer navigation that
/// replaces it, and exceptions thrown after an async guard answers.
/// </summary>
public class RouterGuardSupersedeTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private TaskCompletionSource<bool> answer = new();
    private CancellationToken token;

    public RouterGuardSupersedeTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private int Position => ((IBrowserHistory)history).Position;

    /// <summary>"/edit" asks before back or forward leaves it, and refuses links when <paramref name="refuseLinks"/>.</summary>
    private Node Shell(bool refuseLinks = false) =>
        Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home")),
            Route("/a", () => H1("A")),
            Route("/other", () => H1("Other")),
            Route("/edit", () =>
            {
                router.BeforeLeave(nav =>
                {
                    if (nav.Kind == NavigationKind.Traverse)
                    {
                        token = nav.CancellationToken;
                        return new ValueTask<bool>(answer.Task);
                    }

                    return new ValueTask<bool>(!refuseLinks);
                });
                return H1("Edit");
            })));

    /// <summary>History [/, /edit] at /edit, with a back step to "/" waiting on the leave guard.</summary>
    private void BackWaitsOnEdit(bool refuseLinks = false)
    {
        App.Mount(new Lambda(() => Shell(refuseLinks)), "#app");
        router.Navigate("/edit");
        history.Back();
        Assert.Equal("/", history.Path);                        // the browser has moved...
        Assert.Equal("/edit", router.Path.Value);               // ...the app waits for the guard
    }

    [Fact]
    public async Task Navigating_to_the_current_page_while_a_back_step_waits_puts_the_url_back()
    {
        BackWaitsOnEdit();

        Assert.True(await router.NavigateAsync("/edit"));       // a "Stay" button, or a link to the current page

        Assert.True(token.IsCancellationRequested);
        Assert.Equal("/edit", history.Path);
        Assert.Equal("/edit", router.Path.Value);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Edit</h1>", Dom.Html);

        answer.SetResult(true);                                 // the old step's late answer changes nothing
        Assert.Equal("/edit", history.Path);
        Assert.Contains("<h1>Edit</h1>", Dom.Html);

        // The recorded position is still right: the next back step leaves for "/" and the history is intact.
        answer = new TaskCompletionSource<bool>();
        history.Back();
        answer.SetResult(true);
        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, Position);
        history.Forward();
        Assert.Equal("/edit", router.Path.Value);
    }

    [Fact]
    public void A_refused_link_while_a_back_step_waits_puts_the_url_back()
    {
        BackWaitsOnEdit(refuseLinks: true);

        router.Navigate("/other");

        Assert.True(token.IsCancellationRequested);
        Assert.Equal("/edit", history.Path);
        Assert.Equal("/edit", router.Path.Value);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Edit</h1>", Dom.Html);
    }

    [Fact]
    public async Task An_allowed_link_while_a_back_step_waits_adds_its_entry_after_the_one_shown()
    {
        BackWaitsOnEdit();

        Assert.True(await router.NavigateAsync("/other"));

        Assert.Equal("/other", history.Path);
        Assert.Equal("/other", router.Path.Value);
        Assert.Equal(1, Position);                              // after "/", where the browser is
        Assert.Contains("<h1>Other</h1>", Dom.Html);
        history.Back();
        Assert.Equal("/", router.Path.Value);
    }

    [Fact]
    public void A_refused_replace_while_a_back_step_waits_puts_the_url_back()
    {
        BackWaitsOnEdit(refuseLinks: true);

        router.Navigate("/other", replace: true);

        Assert.Equal("/edit", history.Path);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Edit</h1>", Dom.Html);
    }

    [Fact]
    public void A_redirect_to_the_current_page_while_a_back_step_waits_puts_the_url_back()
    {
        BackWaitsOnEdit();
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/other")
            {
                nav.Redirect("/edit");
            }

            return new ValueTask<bool>(true);
        });

        router.Navigate("/other");

        Assert.Equal("/edit", history.Path);
        Assert.Equal("/edit", router.Path.Value);
        Assert.Equal(1, Position);
    }

    [Fact]
    public void A_reload_while_a_back_step_waits_rebuilds_the_page_and_puts_the_url_back()
    {
        var builds = 0;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/edit", () =>
            {
                builds++;
                router.BeforeLeave(nav => nav.Kind == NavigationKind.Traverse ? new ValueTask<bool>(answer.Task) : new ValueTask<bool>(true));
                return H1("Edit " + builds);
            })))), "#app");
        router.Navigate("/edit");
        history.Back();
        Assert.Equal("/", history.Path);

        router.Reload();

        Assert.Equal("/edit", history.Path);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Edit 2</h1>", Dom.Html);
        answer.SetResult(true);                                 // the dropped step's late answer
        Assert.Equal("/edit", router.Path.Value);
        Assert.Contains("<h1>Edit 2</h1>", Dom.Html);
    }

    [Fact]
    public void A_refused_reload_while_a_back_step_waits_puts_the_url_back()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/edit", () =>
            {
                router.BeforeLeave(nav => nav.Kind == NavigationKind.Traverse ? new ValueTask<bool>(answer.Task) : new ValueTask<bool>(false));
                return H1("Edit");
            })))), "#app");
        router.Navigate("/edit");
        history.Back();

        router.Reload();

        Assert.Equal("/edit", history.Path);
        Assert.Equal(1, Position);
        Assert.Equal("/edit", router.Path.Value);
    }

    [Fact]
    public void A_newer_back_step_that_is_allowed_lands_where_the_browser_is()
    {
        App.Mount(new Lambda(() => Shell()), "#app");
        router.Navigate("/a");
        router.Navigate("/edit");
        var first = answer;
        history.Back();                                         // to /a: waits on the first answer
        answer = new TaskCompletionSource<bool>();
        history.Back();                                         // to "/": replaces the waiting step

        answer.SetResult(true);

        Assert.Equal("/", history.Path);
        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, Position);
        first.SetResult(true);                                  // the replaced step's late answer
        Assert.Equal("/", router.Path.Value);
        history.Forward();
        Assert.Equal("/a", router.Path.Value);
    }

    [Fact]
    public void A_newer_back_step_refused_steps_forward_over_both()
    {
        App.Mount(new Lambda(() => Shell()), "#app");
        router.Navigate("/a");
        router.Navigate("/edit");
        var first = answer;
        history.Back();                                         // to /a: waits on the first answer
        answer = new TaskCompletionSource<bool>();
        history.Back();                                         // to "/": waits on the second

        answer.SetResult(false);

        Assert.Equal("/edit", history.Path);
        Assert.Equal(2, Position);
        Assert.Equal("/edit", router.Path.Value);
        first.SetResult(true);                                  // the replaced step's late answer
        Assert.Equal("/edit", router.Path.Value);
        Assert.Equal(2, Position);
    }

    [Fact]
    public void Forward_to_the_page_shown_while_a_back_step_waits_ends_it_without_moving_again()
    {
        BackWaitsOnEdit();

        history.Forward();                                      // the user goes forward again by hand

        Assert.True(token.IsCancellationRequested);
        Assert.Equal("/edit", history.Path);
        Assert.Equal(1, Position);
        answer.SetResult(true);
        Assert.Equal("/edit", router.Path.Value);
    }

    [Fact]
    public void A_refused_redirect_of_a_back_step_puts_the_url_back()
    {
        App.Mount(new Lambda(() => Shell()), "#app");
        router.Navigate("/a");
        router.Navigate("/other");
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/a")
            {
                nav.Redirect("/edit");                          // the back step becomes a replace to /edit...
            }

            return new ValueTask<bool>(nav.To != "/edit");      // ...which is refused
        });

        history.Back();

        Assert.Equal("/other", history.Path);
        Assert.Equal(2, Position);
        Assert.Equal("/other", router.Path.Value);
    }

    [Fact]
    public void Without_positions_a_same_page_navigation_while_a_back_step_waits_replaces_the_url()
    {
        Router.Reset();
        var plain = new RouterGuardTests.PlainHistory("/edit");
        var r = Router.Install(plain);
        var waiting = new TaskCompletionSource<bool>();
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/edit", () =>
            {
                r.BeforeLeave(_ => new ValueTask<bool>(waiting.Task));
                return H1("Edit");
            })))), "#app");

        plain.Pop("/");
        r.Navigate("/edit");

        Assert.Equal(["replace /edit"], plain.Calls);
        Assert.Equal("/edit", plain.Path);
        Assert.Equal("/edit", r.Path.Value);
    }

    [Fact]
    public async Task A_guard_that_throws_after_an_async_guard_reaches_OnError()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            App.Mount(new Lambda(() => Shell()), "#app");
            var first = new TaskCompletionSource<bool>();
            router.BeforeNavigate(_ => new ValueTask<bool>(first.Task));
            router.BeforeNavigate(_ => throw new InvalidOperationException("late guard"));

            var done = router.NavigateAsync("/a");
            first.SetResult(true);

            Assert.True(done.IsCompleted);
            Assert.False(await done);
            Assert.Equal(["late guard"], errors);
            Assert.Equal("/", router.Path.Value);
            Assert.Equal("/", history.Path);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public async Task A_history_that_throws_on_commit_after_an_async_guard_reaches_OnError_and_ends_the_navigation()
    {
        Router.Reset();
        var throwing = new RouterGuardTests.PlainHistory("/") { ThrowOnNavigate = true };
        var r = Router.Install(throwing);
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/a", () => H1("A"))))), "#app");
            var allow = new TaskCompletionSource<bool>();
            r.BeforeNavigate(_ => new ValueTask<bool>(allow.Task));

            var done = r.NavigateAsync("/a");
            allow.SetResult(true);

            Assert.True(done.IsCompleted);                      // not left waiting forever
            Assert.False(await done);
            Assert.Equal(["history failed"], errors);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public async Task A_guard_that_throws_on_the_hop_after_an_async_redirect_reaches_OnError()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            App.Mount(new Lambda(() => Shell()), "#app");
            var later = new TaskCompletionSource<bool>();
            async ValueTask<bool> RedirectLater(NavigationRequest nav)
            {
                await later.Task;
                nav.Redirect("/other");                         // after the guard has gone async
                return true;
            }

            router.BeforeNavigate(nav => nav.To == "/a" ? RedirectLater(nav) : throw new InvalidOperationException("hop guard"));

            var done = router.NavigateAsync("/a");
            later.SetResult(true);

            Assert.False(await done);
            Assert.Equal(["hop guard"], errors);
            Assert.Equal("/", router.Path.Value);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void A_guard_that_throws_synchronously_still_reaches_the_caller()
    {
        App.Mount(new Lambda(() => Shell()), "#app");
        router.BeforeNavigate(_ => throw new InvalidOperationException("sync guard"));

        var ex = Assert.Throws<InvalidOperationException>(() => router.Navigate("/a"));

        Assert.Equal("sync guard", ex.Message);
        Assert.Equal("/", router.Path.Value);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
