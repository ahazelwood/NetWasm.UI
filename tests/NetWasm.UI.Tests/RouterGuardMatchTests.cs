using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>NavigationRequest.ToMatch, guards with custom outlets and side by side, and BeforeUnload.</summary>
public class RouterGuardMatchTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterGuardMatchTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private sealed record Access(string Role);

    private static Node Shell() =>
        Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home")),
            Route("/admin", () => H1("Admin"), meta: new Access("owner")),
            Route("/org/{org}/*", p => Section(Routes(
                Route("/repos/{repo}", q => P("Repo " + q.Get("repo")), meta: new Access("member")))))));

    [Fact]
    public void A_guard_reads_the_targets_meta_before_the_page_is_built()
    {
        var role = "member";
        var built = 0;
        router.BeforeNavigate(nav =>
        {
            foreach (var m in nav.ToMatch)
            {
                if (m.Route.Meta is Access access && access.Role != role)
                {
                    nav.Redirect("/");
                }
            }

            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(Routes(() => P("404"),
            Route("/", () => H1("Home")),
            Route("/admin", () => { built++; return H1("Admin"); }, meta: new Access("owner"))))), "#app");

        router.Navigate("/admin");
        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, built);                       // refused before the page was built

        role = "owner";
        router.Navigate("/admin");
        Assert.Contains("<h1>Admin</h1>", Dom.Html);
    }

    [Fact]
    public void ToMatch_lists_the_matched_chain_while_the_layout_is_shown()
    {
        IReadOnlyList<RouteMatch>? seen = null;
        router.BeforeNavigate(nav => { seen = nav.ToMatch; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(Shell), "#app");

        router.Navigate("/org/acme/repos/ui");      // the layout isn't shown yet: only the outer route is known
        Assert.Equal(["/org/{org}/*"], seen!.Select(m => m.Route.Pattern.Pattern));

        router.Navigate("/org/acme/repos/web?tab=1");   // now it is, and its own Routes is followed
        Assert.Equal(["/org/{org}/*", "/repos/{repo}"], seen!.Select(m => m.Route.Pattern.Pattern));
        Assert.Equal("acme", seen![0].Params.Get("org"));
        Assert.Equal("web", seen![1].Params.Get("repo"));

        router.Navigate("/nowhere");
        Assert.Empty(seen!);
    }

    [Fact]
    public void ToMatch_follows_declared_children_before_their_layout_is_built()
    {
        IReadOnlyList<RouteMatch>? seen = null;
        var role = "member";
        router.BeforeNavigate(nav =>
        {
            seen = nav.ToMatch;
            foreach (var m in nav.ToMatch)
            {
                if (m.Route.Meta is Access access && access.Role != role)
                {
                    nav.Redirect("/");
                }
            }

            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(Routes(() => P("404"),
            Route("/", () => H1("Home")),
            Route("/settings", () => Section(Routes()), children:
            [
                Route("/profile", () => P("Profile")),
                Route("/billing/{plan}", p => P("Billing " + p.Get("plan")), meta: new Access("owner")),
            ])))), "#app");

        router.Navigate("/settings/billing/pro");   // the layout hasn't been built: its children are declared
        Assert.Equal(["/settings/*", "/billing/{plan}"], seen!.Select(m => m.Route.Pattern.Pattern));
        Assert.Equal("pro", seen![1].Params.Get("plan"));
        Assert.Equal("/", router.Path.Value);

        role = "owner";
        router.Navigate("/settings/billing/pro");
        Assert.Contains("<p>Billing pro</p>", Dom.Html);
    }

    [Fact]
    public void ToMatch_is_computed_only_when_read()
    {
        var reads = 0;
        router.BeforeNavigate(nav => { reads++; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(Shell), "#app");

        router.Navigate("/admin");

        Assert.Equal(1, reads);
        Assert.Contains("<h1>Admin</h1>", Dom.Html);
    }

    [Fact]
    public void ToMatch_sees_every_branch_side_by_side()
    {
        IReadOnlyList<RouteMatch>? seen = null;
        router.BeforeNavigate(nav => { seen = nav.ToMatch; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(() => Div(
            Main(Routes(() => P("404"), Route("/", () => H1("Home")), Route("/mail/{id}", p => P("Mail " + p.Get("id"))))),
            El("aside", Routes(Route("/mail/*", () => P("Help: mail")), Route("/*", () => P("Help")))))), "#app");

        router.Navigate("/mail/7");

        Assert.Equal(["/mail/{id}", "/mail/*"], seen!.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void Guards_see_a_custom_outlets_match()
    {
        IReadOnlyList<RouteMatch>? seen = null;
        router.BeforeNavigate(nav => { seen = nav.ToMatch; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(() => Div(new LowerOutlet(Route("/inbox", () => H1("Inbox")), Route("/sent", () => H1("Sent"))))), "#app");

        router.Navigate("/Sent");

        Assert.Equal("/sent", Assert.Single(seen!).Route.Pattern.Pattern);
        Assert.Contains("<h1>Sent</h1>", Dom.Html);
    }

    [Fact]
    public void Leave_guards_find_a_page_in_a_custom_outlet()
    {
        var asked = 0;
        App.Mount(new Lambda(() => Div(new LowerOutlet(
            Route("/inbox/*", () =>
            {
                router.BeforeLeave(_ => { asked++; return new ValueTask<bool>(true); });
                return Div(Routes(Route("/", () => P("list")), Route("/{id}", p => P("Mail " + p.Get("id")))));
            }),
            Route("/sent", () => H1("Sent"))))), "#app");
        router.Navigate("/inbox");

        router.Navigate("/INBOX/3");                 // a change below the page: its guard doesn't ask
        Assert.Equal(0, asked);
        Assert.Contains("<p>Mail 3</p>", Dom.Html);

        router.Navigate("/sent");
        Assert.Equal(1, asked);
    }

    [Fact]
    public void BeforeUnload_follows_its_condition_and_goes_with_the_component()
    {
        var dirty = new Signal<bool>(false);
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(new Show(() => show.Value, () => new Lambda(() =>
        {
            router.BeforeUnload(() => dirty.Value);
            return P("form");
        }).Render()))), "#app");
        var other = router.BeforeUnload(() => true);
        Assert.True(history.UnloadWarning);

        other.Dispose();
        Assert.False(history.UnloadWarning);

        dirty.Value = true;
        Assert.True(history.UnloadWarning);

        show.Value = false;
        Assert.False(history.UnloadWarning);
    }

    [Fact]
    public void BeforeUnload_counts_several_warnings()
    {
        var a = new Signal<bool>(true);
        var b = new Signal<bool>(true);
        router.BeforeUnload(() => a.Value);
        router.BeforeUnload(() => b.Value);

        a.Value = false;
        Assert.True(history.UnloadWarning);          // b still wants it

        b.Value = false;
        Assert.False(history.UnloadWarning);

        a.Value = true;
        Assert.True(history.UnloadWarning);
    }

    [Fact]
    public void Guards_work_without_the_browser_bridge()
    {
        var plain = new PlainHistory("/");
        var r = Router.Install(plain);
        r.BeforeNavigate(_ => new ValueTask<bool>(true));
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/b", () => H1("B"))))), "#app");

        r.Navigate("/b");
        Assert.Equal("/b", plain.Path);

        using var off = r.BeforeUnload(() => true);  // no bridge: nothing to tell, and no error
        Assert.Contains("<h1>B</h1>", Dom.Html);
    }

    [Fact]
    public void A_redirect_loop_ends_when_the_guard_lets_the_target_through()
    {
        var hops = 0;
        router.BeforeNavigate(nav =>
        {
            if (nav.To != "/login")
            {
                hops++;
                nav.Redirect("/login");
            }

            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/login", () => H1("Login")), Route("/admin", () => H1("Admin"))))), "#app");

        router.Navigate("/admin");

        Assert.Equal("/login", router.Path.Value);
        Assert.Equal(1, hops);
    }

    [Fact]
    public async Task A_redirect_loop_is_dropped_and_reported()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            var hops = 0;
            router.BeforeNavigate(nav =>
            {
                hops++;
                nav.Redirect(nav.To == "/a" ? "/b" : "/a");   // a and b send each other back and forth
                return new ValueTask<bool>(true);
            });
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/a", () => H1("A")), Route("/b", () => H1("B"))))), "#app");

            var done = router.NavigateAsync("/a");

            Assert.False(await done);
            Assert.Equal(21, hops);                            // the first navigation and 20 redirects
            Assert.Equal("/", router.Path.Value);
            Assert.Equal("/", history.Path);
            Assert.Contains("<h1>Home</h1>", Dom.Html);
            Assert.Contains("kept redirecting", Assert.Single(errors));

            router.Navigate("/");                              // the router still works afterwards
            Assert.Equal("/", router.Path.Value);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public async Task An_async_redirect_loop_is_dropped_too()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            router.BeforeNavigate(async nav =>
            {
                await Task.Yield();
                nav.Redirect(nav.To == "/a" ? "/b" : "/a");
                return true;
            });
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/a", () => H1("A")), Route("/b", () => H1("B"))))), "#app");

            router.Navigate("/a");
            for (var i = 0; i < 200 && errors.Count == 0; i++)
            {
                await Task.Delay(5);
            }

            Assert.Single(errors);
            Assert.Equal("/", router.Path.Value);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void A_redirect_loop_after_back_puts_the_url_back()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/a", () => H1("A")), Route("/b", () => H1("B")), Route("/c", () => H1("C"))))), "#app");
            router.Navigate("/c");
            router.BeforeNavigate(nav =>
            {
                if (nav.To != "/c")
                {
                    nav.Redirect(nav.To == "/a" ? "/b" : "/a");
                }

                return new ValueTask<bool>(true);
            });

            history.Back();                                    // to "/", which starts the loop

            Assert.Equal("/c", router.Path.Value);
            Assert.Equal("/c", history.Path);
            Assert.Equal(1, ((IBrowserHistory)history).Position);   // stepped forward again: the history is intact
            Assert.Single(errors);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void A_chain_of_redirects_under_the_limit_arrives()
    {
        router.BeforeNavigate(nav =>
        {
            if (nav.To.StartsWith("/step/", StringComparison.Ordinal) && int.Parse(nav.To.Substring(6), System.Globalization.CultureInfo.InvariantCulture) is var n && n < 20)
            {
                nav.Redirect("/step/" + (n + 1));
            }

            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/step/{n}", p => H1("Step " + p.Get("n")))))), "#app");

        router.Navigate("/step/0");                           // 20 redirects: the most allowed

        Assert.Equal("/step/20", router.Path.Value);
    }

    // Matches paths ignoring case. The tests see the library's internals, so overrides here say "protected internal".
    private sealed class LowerOutlet : RouteOutlet
    {
        private readonly IReadOnlyList<Route> routes;

        public LowerOutlet(params Route[] routes) => this.routes = routes;

        protected internal override IReadOnlyList<Route> GetRoutes() => routes;

        protected internal override Route? Match(IReadOnlyList<Route> table, string path, out RouteParams parameters, out string rest) =>
            base.Match(table, path.ToLowerInvariant(), out parameters, out rest);
    }

    private sealed class PlainHistory : IHistory
    {
        public PlainHistory(string path) => Path = path;

        public string Path { get; private set; }

        public event Action<string>? Changed { add { } remove { } }

        public void Navigate(string path, bool replace) => Path = path;
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
