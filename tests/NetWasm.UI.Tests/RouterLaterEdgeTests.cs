using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Kept pages going away with what holds them, and route tables that change while a navigation waits.</summary>
public class RouterLaterEdgeTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private readonly List<string> log = new();

    public RouterLaterEdgeTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Node Page(string name)
    {
        OnCleanup(() => log.Add(name + " gone"));
        return H1(name);
    }

    [Fact]
    public void Unmounting_the_app_disposes_kept_pages_once()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => Page("home")),
            Route("/inbox", () => Page("inbox"), keep: 1),
            Route("/settings", () => Page("settings"))))), "#app");
        router.Navigate("/inbox");
        router.Navigate("/settings");                    // the inbox is put aside, not disposed
        Assert.DoesNotContain("inbox gone", log);

        App.Unmount();

        Assert.Single(log, "inbox gone");
        Assert.Single(log, "settings gone");
    }

    [Fact]
    public void Leaving_a_layout_disposes_the_pages_it_kept()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => Page("home")),
            Route("/app/*", () => Section(Routes(
                Route("/a", () => Page("a"), keep: 1),
                Route("/b", () => Page("b"))))),
            Route("/out", () => Page("out"))))), "#app");
        router.Navigate("/app/a");
        router.Navigate("/app/b");
        Assert.DoesNotContain("a gone", log);

        router.Navigate("/out");                         // the layout goes, and the page it kept with it

        Assert.Single(log, "a gone");
        Assert.Single(log, "b gone");
        Assert.Contains("<h1>out</h1>", Dom.Html);
    }

    [Fact]
    public void A_kept_page_disposed_past_the_limit_runs_its_cleanup_but_not_OnDeactivated_again()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => Page("home")),
            Route("/u/{id}", p =>
            {
                var id = p.Get("id");
                OnDeactivated(() => log.Add(id + " off"));
                return Page(id!);
            }, keep: 1)))), "#app");
        router.Navigate("/u/1");
        router.Navigate("/u/2");                          // 1 is kept
        router.Navigate("/u/3");                          // 2 is kept, 1 is past the limit

        Assert.Equal(["home gone", "1 off", "2 off", "1 gone"], log);
    }

    [Fact]
    public void A_route_that_leaves_the_table_while_its_guard_waits_shows_not_found()
    {
        var isAdmin = new Signal<bool>(true);
        var home = Route("/", () => H1("Home"));
        var admin = Route("/admin", () => H1("Admin"));
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(nav => nav.To == "/admin" ? new ValueTask<bool>(answer.Task) : new ValueTask<bool>(true));
        App.Mount(new Lambda(() => Div(Routes(
            () => isAdmin.Value ? new[] { home, admin } : new[] { home },
            () => P("404")))), "#app");

        var done = router.NavigateAsync("/admin");
        isAdmin.Value = false;                            // the permission goes while the guard waits
        answer.SetResult(true);

        Assert.True(done.Result);
        Assert.Equal("/admin", router.Path.Value);
        Assert.Contains("<p>404</p>", Dom.Html);

        isAdmin.Value = true;
        Assert.Contains("<h1>Admin</h1>", Dom.Html);
    }

    [Fact]
    public void A_guard_that_changes_the_table_sees_its_change_when_the_navigation_commits()
    {
        var isAdmin = new Signal<bool>(false);
        var home = Route("/", () => H1("Home"));
        var admin = Route("/admin", () => H1("Admin"));
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/admin")
            {
                isAdmin.Value = true;                     // say, a sign-in that finished inside the guard
            }

            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(Routes(
            () => isAdmin.Value ? new[] { home, admin } : new[] { home },
            () => P("404")))), "#app");

        router.Navigate("/admin");

        Assert.Contains("<h1>Admin</h1>", Dom.Html);
        Assert.DoesNotContain("404", Dom.Html);
    }
}
