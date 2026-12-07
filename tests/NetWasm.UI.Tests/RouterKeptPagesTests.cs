using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Kept pages: Route(…, keep: n), OnActivated and OnDeactivated, and how they work with guards, reload and titles.</summary>
public class RouterKeptPagesTests : RendererTest
{
    private readonly MemoryHistory history = new("/inbox");
    private readonly Router router;
    private readonly List<string> log = new();
    private int inboxBuilds;
    private int userBuilds;
    private int mailBuilds;

    public RouterKeptPagesTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Node Inbox()
    {
        inboxBuilds++;
        var count = new Signal<int>(0);
        OnActivated(() => log.Add("inbox on"));
        OnDeactivated(() => log.Add("inbox off"));
        OnCleanup(() => log.Add("inbox gone"));
        return Div(H1("Inbox"), Button(Id("more"), OnClick(() => count.Value++), Text(() => count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    private Node Shell() => Div(Routes(
        () => P("404"),
        Route("/inbox", Inbox, title: "Inbox", keep: 1),
        Route("/users/{id}", p => { userBuilds++; return H1("User " + p.Get("id")); }, keep: 2),
        Route("/mail", () => { mailBuilds++; return Section(Routes(() => P("No mail"))); }, keep: 1, children:
        [
            Route("/", () => P("Mail home")),
            Route("/sent", () => P("Sent")),
        ]),
        Route("/settings", () => H1("Settings"), title: "Settings")));

    [Fact]
    public void A_kept_page_comes_back_with_its_state()
    {
        App.Mount(new Lambda(Shell), "#app");
        Fire(Dom.Query("button")!, new DomEvent("click"));
        Fire(Dom.Query("button")!, new DomEvent("click"));
        var button = Dom.Query("button");

        router.Navigate("/settings");
        Assert.DoesNotContain("Inbox", Dom.Html);
        router.Navigate("/inbox");

        Assert.Same(button, Dom.Query("button"));
        Assert.Contains(">2</button>", Dom.Html);
        Assert.Equal(1, inboxBuilds);
        Assert.Equal("Inbox", history.Title);
    }

    [Fact]
    public void Activation_hooks_run_when_the_page_is_shown_and_put_aside_but_not_when_disposed()
    {
        App.Mount(new Lambda(Shell), "#app");
        Assert.Equal(["inbox on"], log);

        router.Navigate("/settings");
        router.Navigate("/inbox");
        Assert.Equal(["inbox on", "inbox off", "inbox on"], log);

        router.Reload();                         // a reload discards the kept page
        Assert.Equal(["inbox on", "inbox off", "inbox on", "inbox gone", "inbox on"], log);
        Assert.Equal(2, inboxBuilds);
    }

    [Fact]
    public void Each_set_of_parameters_is_a_page_and_the_oldest_past_the_limit_is_disposed()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/users/1");
        router.Navigate("/users/2");
        router.Navigate("/users/1");
        Assert.Equal(2, userBuilds);              // 1 came back

        router.Navigate("/users/3");              // keep: 2, so 2 is the oldest kept and goes
        router.Navigate("/users/1");
        Assert.Equal(3, userBuilds);
        router.Navigate("/users/2");
        Assert.Equal(4, userBuilds);
    }

    [Fact]
    public void A_kept_layout_keeps_its_page_and_shows_the_child_for_the_new_path()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/mail");
        Assert.Contains("<p>Mail home</p>", Dom.Html);

        router.Navigate("/settings");
        router.Navigate("/mail/sent");

        Assert.Contains("<p>Sent</p>", Dom.Html);
        Assert.Equal(1, mailBuilds);
        Assert.Equal(["/mail/*", "/sent"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void Routes_in_a_kept_page_that_is_put_aside_wait()
    {
        var innerBuilds = 0;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/inbox", () => Div(Routes(() => { innerBuilds++; return P("inner 404"); },
                Route("/inbox", () => { innerBuilds++; return P("inner inbox"); }))), keep: 1),
            Route("/settings", () => H1("Settings"))))), "#app");
        Assert.Equal(1, innerBuilds);

        router.Navigate("/settings");             // the inner Routes reads the same path, but its page is put aside
        Assert.Equal(1, innerBuilds);

        router.Navigate("/inbox");
        Assert.Equal(1, innerBuilds);
        Assert.Contains("<p>inner inbox</p>", Dom.Html);
    }

    [Fact]
    public void The_leave_guard_of_a_page_put_aside_does_not_ask()
    {
        var asked = 0;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/inbox", () => { router.BeforeLeave(_ => { asked++; return new ValueTask<bool>(true); }); return H1("Inbox"); }, keep: 1),
            Route("/a", () => H1("A")),
            Route("/b", () => H1("B"))))), "#app");

        router.Navigate("/a");
        router.Navigate("/b");
        Assert.Equal(1, asked);

        router.Navigate("/inbox");
        router.Navigate("/a");
        Assert.Equal(2, asked);
    }

    [Fact]
    public void The_scroll_position_comes_back_with_the_page()
    {
        App.Mount(new Lambda(Shell), "#app");
        history.ScrollY = 300;
        router.Navigate("/settings");
        history.ScrollY = 0;

        router.Navigate("/inbox");

        Assert.Equal(300, history.ScrollY);
    }

    [Fact]
    public void A_kept_page_whose_route_leaves_a_reactive_table_is_disposed()
    {
        var admin = new Signal<bool>(true);
        var adminRoute = Route("/inbox", Inbox, keep: 1);
        var home = Route("/", () => H1("Home"));
        App.Mount(new Lambda(() => Div(Routes(() => admin.Value ? new[] { home, adminRoute } : new[] { home }))), "#app");

        router.Navigate("/");
        Assert.DoesNotContain("inbox gone", log);

        admin.Value = false;
        Assert.Contains("inbox gone", log);
    }

    [Fact]
    public void A_timer_started_in_OnActivated_belongs_to_the_page()
    {
        IDisposable? timer = null;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/inbox", () =>
            {
                OnActivated(() => timer = SetInterval(() => { }, 1000));
                OnDeactivated(() => timer?.Dispose());
                return H1("Inbox");
            }, keep: 1),
            Route("/a", () => H1("A"))))), "#app");
        Assert.NotNull(timer);

        router.Navigate("/a");
        router.Navigate("/inbox");
        Assert.NotNull(timer);
    }

    [Fact]
    public void KeepAtMost_limits_the_kept_pages_of_all_routes_together()
    {
        var builds = new Dictionary<string, int>();
        Node Page(string name)
        {
            builds[name] = builds.GetValueOrDefault(name) + 1;
            return H1(name);
        }

        App.Mount(new Lambda(() => Div(Routes(
            Route("/inbox", () => Page("inbox"), keep: 1),
            Route("/a", () => Page("a"), keep: 1),
            Route("/b", () => Page("b"), keep: 1),
            Route("/c", () => Page("c"))).KeepAtMost(2))), "#app");

        router.Navigate("/a");                    // inbox put aside
        router.Navigate("/b");                    // a put aside
        router.Navigate("/c");                    // b put aside: three, so inbox goes
        router.Navigate("/a");
        router.Navigate("/b");
        router.Navigate("/inbox");

        Assert.Equal(1, builds["a"]);
        Assert.Equal(1, builds["b"]);
        Assert.Equal(2, builds["inbox"]);
        Assert.Throws<ArgumentOutOfRangeException>(() => Routes(Route("/", () => P("x"))).KeepAtMost(-1));
    }

    [Fact]
    public void Keep_cannot_be_negative()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Route("/x", () => P("x"), keep: -1));
    }

    [Fact]
    public void Activation_hooks_outside_a_kept_page_never_run()
    {
        var runs = 0;
        App.Mount(new Lambda(() =>
        {
            OnActivated(() => runs++);
            OnDeactivated(() => runs++);
            return Div(Routes(Route("/inbox", () => H1("Inbox")), Route("/a", () => H1("A"))));
        }), "#app");

        router.Navigate("/a");
        Assert.Equal(0, runs);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
