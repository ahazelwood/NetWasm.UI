using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Kept pages (Route.KeepAlive), with OnActivated, OnDeactivated and RefreshIf.</summary>
public class RouterKeptPagesTests : RendererTest
{
    private readonly MemoryHistory history = new("/inbox");
    private readonly Router router;
    private readonly List<string> log = new();
    private readonly List<Exception> errors = new();
    private readonly Signal<int> tick = new(0);

    public RouterKeptPagesTests() => router = Router.Install(history);

    public override void Dispose()
    {
        App.OnError = null;
        Router.Reset();
        base.Dispose();
    }

    private void Mount(params Route[] routes) => Mount(Routes(() => P("404"), routes));

    private void Mount(Routes routes) => App.Mount(new Lambda(() => Div(routes)), "#app");

    private static Route Other(string path = "/other") => Route(path, () => P("other"));

    private Node Logged(string name)
    {
        log.Add(name + " built");
        OnActivated(() => { log.Add(name + " on"); OnCleanup(() => log.Add(name + " stopped")); });
        OnDeactivated(() => log.Add(name + " off"));
        OnCleanup(() => log.Add(name + " gone"));
        return P(name);
    }

    private void Go(params string[] paths)
    {
        foreach (var path in paths)
        {
            router.Navigate(path);
        }
    }

    [Fact]
    public void A_kept_page_comes_back_with_its_state_and_its_nodes()
    {
        var count = new Signal<int>(0);
        Mount(Route("/inbox", () => Button(Id("more"), OnClick(() => count.Value++), Text(() => "n" + count.Value)), title: "Inbox").KeepAlive(),
            Route("/other", () => P("other"), title: "Other"));
        Fire(Dom.Query("button")!, new DomEvent("click"));
        var button = Dom.Query("button");

        Go("/other");
        Assert.DoesNotContain("button", Dom.Html);
        Assert.Equal("Other", history.Title);
        Go("/inbox");

        Assert.Same(button, Dom.Query("button"));
        Assert.Contains("n1", Dom.Html);
        Assert.Equal("Inbox", history.Title);
        Assert.Equal(["hide True", "show True"], Dom.KeptCalls);
    }

    [Fact]
    public void Callbacks_run_when_the_page_is_shown_and_put_aside()
    {
        Mount(Route("/inbox", () => Logged("inbox")).KeepAlive(), Other());
        Go("/other", "/inbox");
        Assert.Equal(["inbox built", "inbox on", "inbox stopped", "inbox off", "inbox on"], log);

        log.Clear();
        router.Reload();
        Assert.Equal(["inbox built", "inbox gone", "inbox stopped", "inbox on"], log.OrderBy(l => l == "inbox built" ? 0 : l == "inbox gone" ? 1 : l == "inbox stopped" ? 2 : 3));
    }

    [Fact]
    public void Outside_a_kept_page_OnActivated_runs_once_and_OnDeactivated_never()
    {
        App.Mount(new Lambda(() => { OnActivated(() => log.Add("shell on")); OnDeactivated(() => log.Add("shell off")); return Div(Routes(Route("/inbox", () => Logged("plain")), Other())); }), "#app");
        Go("/other", "/inbox");
        Assert.DoesNotContain("shell off", log);
        Assert.DoesNotContain("plain off", log);
        Assert.Single(log, "shell on");
        Assert.Equal(2, log.Count(l => l == "plain on"));
        Assert.Single(log, "plain stopped");
    }

    [Fact]
    public void Effects_wait_and_run_once_on_return()
    {
        var builds = 0;
        var runs = 0;
        var shell = 0;
        App.Mount(new Lambda(() => Div(P(Text(() => { shell++; return "shell" + tick.Value; })), Routes(
            Route("/inbox", () => { builds++; return Div(Text(() => { runs++; return "A" + tick.Value + router.Path.Value; }), When(() => tick.Value > 1, () => Span(Text(() => "big" + tick.Value)))); }).KeepAlive(),
            Other()))), "#app");

        Go("/other");
        for (var i = 1; i <= 5; i++)
        {
            tick.Value = i;
        }

        Assert.Equal((1, 6), (runs, shell));
        Go("/inbox");
        Assert.Equal(2, runs);
        Assert.Contains("A5/inbox", Dom.Html);
        Assert.Contains("big5", Dom.Html);
        tick.Value = 6;
        Assert.Equal(3, runs);
        Assert.Contains("big6", Dom.Html);
        Assert.Equal(1, builds);
    }

    [Fact]
    public void Effects_held_in_a_page_that_is_dropped_never_run_and_later_updates_work()
    {
        var runs = 0;
        var admin = new Signal<bool>(true);
        var inbox = Route("/inbox", () => Div(When(() => tick.Value % 2 == 0, () => P(Text(() => { runs++; return "x" + tick.Value; }))))).KeepAlive();
        var other = Route("/other", () => P(When(() => tick.Value > 0, () => Span(Text(() => "o" + tick.Value)))));
        Mount(Routes(() => admin.Value ? [inbox, other] : [other]));
        Go("/other");
        tick.Value = 1;
        admin.Value = false;
        tick.Value = 2;

        Assert.Equal(1, runs);
        Assert.Contains("o2", Dom.Html);
        Assert.Equal(0, Scheduler.WaitingDrivers);
    }

    [Fact]
    public void RunWhileHidden_keeps_effects_running_but_not_nested_outlets()
    {
        var runs = 0;
        var inner = 0;
        Mount(Route("/inbox", () => Div(Text(() => { runs++; return "A" + tick.Value; }), Routes(() => { inner++; return P("inner"); }, Route("/inbox", () => { inner++; return P("in"); })))).KeepAlive().RunWhileHidden(), Other());
        Go("/other");
        tick.Value = 1;
        Assert.Equal((2, 1), (runs, inner));
        Go("/inbox");
        Assert.Equal((2, 1), (runs, inner));
        Assert.Contains("A1", Dom.Html);
    }

    [Fact]
    public void RunWhileHidden_also_runs_an_effect_whose_branch_is_checked_in_the_same_update()
    {
        var first = new Signal<int>(0);
        var second = new Signal<int>(0);
        var seen = new List<int>();
        Mount(Route("/inbox", () => Div(When(() => second.Value < 5, () => P(Text(() => { seen.Add(first.Value); return ""; }))))).KeepAlive().RunWhileHidden(), Other());
        Go("/other");
        Scheduler.Batch(() =>
        {
            first.Value = 1;
            second.Value = 1;
        });
        Assert.Equal([0, 1], seen);
    }

    [Fact]
    public void A_layout_that_builds_its_children_while_hidden_finds_them_in_its_own_route()
    {
        var ready = new Signal<bool>(false);
        Mount(Route("/set", () => Div(When(() => ready.Value, () => Div(Routes()))), children: [Route("/users", () => Logged("users"))]).KeepAlive().RunWhileHidden(), Other());
        Go("/set/users", "/other");
        ready.Value = true;
        Assert.Contains("users built", log);
        Go("/set/users");
        Assert.Contains("<p>users</p>", Dom.Html);
    }

    [Fact]
    public void A_question_of_a_page_inside_a_kept_layout_is_not_asked_for_the_layout()
    {
        var asked = 0;
        Mount(Route("/set/*", () => Div(Routes(Route("/a", () => { RefreshIf(() => { asked++; return true; }); return Logged("a"); }).KeepAlive(), Route("/b", () => P("b"))))).KeepAlive(), Other());
        Go("/set/a", "/other", "/set/a");
        Assert.Equal(0, asked);
        Assert.Single(log, "a built");
        Go("/set/b", "/set/a");
        Assert.Equal(1, asked);
        Assert.Equal(2, log.Count(l => l == "a built"));
    }

    [Fact]
    public void The_unload_warning_goes_when_a_save_finishes_in_a_hidden_page()
    {
        var dirty = new Signal<bool>(true);
        Mount(Route("/inbox", () => { router.BeforeUnload(() => dirty.Value); return P("form"); }).KeepAlive(), Other());
        Go("/other");
        Assert.True(history.UnloadWarning);
        dirty.Value = false;
        Assert.False(history.UnloadWarning);
    }

    [Fact]
    public void Each_set_of_parameters_is_a_page_and_the_one_shown_longest_ago_goes()
    {
        Mount(Route("/u/{id}", p => Logged(p["id"]!)).KeepAlive(2), Other());
        Go("/u/1", "/u/2", "/u/1", "/u/3", "/other");
        Assert.Single(log, "2 gone");
        Assert.DoesNotContain("1 gone", log);
        Assert.DoesNotContain("3 gone", log);
        Go("/u/1");
        Assert.Single(log, "1 built");
    }

    [Fact]
    public void KeepAtMost_limits_all_routes_together()
    {
        Mount(Routes(Route("/inbox", () => Logged("inbox")).KeepAlive(), Route("/a", () => Logged("a")).KeepAlive(), Route("/b", () => Logged("b")).KeepAlive(), Other()).KeepAtMost(2));
        Go("/a", "/b", "/other");
        Assert.Contains("inbox gone", log);
        Assert.DoesNotContain("a gone", log);
        Assert.Throws<ArgumentOutOfRangeException>(() => Routes(Other()).KeepAtMost(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Other().KeepAlive(0));
    }

    [Fact]
    public void A_kept_layout_shows_the_child_for_the_new_path()
    {
        Mount(Route("/mail", () => Section(Text(() => "q" + router.Query.Value["q"]), Routes()), children: [Route("/", () => Logged("home")), Route("/sent", () => Logged("sent"))]).KeepAlive(), Other());
        Go("/mail", "/other", "/mail/sent");
        Assert.Contains("<p>sent</p>", Dom.Html);
        Assert.Contains("home gone", log);
        Assert.Equal(["/mail/*", "/sent"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void Kept_pages_inside_a_kept_layout_are_active_only_while_both_are_shown()
    {
        Mount(Route("/mail", () => Section(Routes()), children: [Route("/", () => Logged("home")).KeepAlive(), Route("/sent", () => Logged("sent"))]).KeepAlive(), Other());
        Go("/mail");
        log.Clear();
        Go("/other");
        Assert.Equal(["home stopped", "home off"], log);
        Go("/mail");
        Assert.Equal(["home stopped", "home off", "home on"], log);
        Go("/mail/sent", "/other");
        log.Clear();
        Go("/mail/sent");
        Assert.DoesNotContain("home on", log);
    }

    [Fact]
    public void A_leave_guard_asks_when_the_page_is_left_and_not_while_it_is_hidden()
    {
        var asked = 0;
        ValueTask<bool> Ask(NavigationRequest _) { asked++; return new ValueTask<bool>(true); }
        Mount(Route("/inbox", () => Section(Routes(Route("/inbox", () => { router.BeforeLeave(Ask); return P("in"); })))).KeepAlive(), Route("/form", () => { router.BeforeLeave(Ask); return P("form"); }).KeepAlive(), Other("/a"), Other("/b"));
        Go("/a", "/b");
        Assert.Equal(1, asked);
        Go("/inbox", "/a");
        Assert.Equal(2, asked);
        Go("/form", "/a", "/b");
        Assert.Equal(3, asked);
    }

    [Fact]
    public void ReloadAll_drops_every_kept_page_once_it_commits()
    {
        var allow = false;
        Mount(Route("/inbox", () => Logged("inbox")).KeepAlive(), Other());
        Go("/other");
        router.BeforeNavigate(_ => new ValueTask<bool>(allow));
        router.Reload(RouteLevel.All);
        Assert.DoesNotContain("inbox gone", log);
        allow = true;
        router.Reload();
        Assert.DoesNotContain("inbox gone", log);
        router.Reload(RouteLevel.All);
        Assert.Contains("inbox gone", log);
    }

    [Fact]
    public void ReloadAll_drops_the_kept_pages_of_each_outermost_Routes()
    {
        App.Mount(new Lambda(() => Div(
            Routes(Route("/inbox", () => Logged("inbox")).KeepAlive(), Other()),
            Routes(Route("/inbox", () => Logged("aside")).KeepAlive(), Other()))), "#app");
        Go("/other");
        router.Reload(RouteLevel.All);
        Assert.Single(log, "inbox gone");
        Assert.Single(log, "aside gone");
    }

    [Fact]
    public void Routes_whose_place_is_going_no_longer_count()
    {
        var shown = new Signal<bool>(true);
        var whileGoing = -1;
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () =>
        {
            var node = Div(Routes(Route("/inbox", () => P("inbox"))));
            OnCleanup(() => whileGoing = router.ReloadTargets(RouteLevel.All).Count);
            return node;
        }))), "#app");
        Assert.Single(router.ReloadTargets(RouteLevel.All));
        shown.Value = false;
        Assert.Equal(0, whileGoing);
    }

    [Fact]
    public void A_page_whose_route_leaves_the_table_is_dropped_hidden_or_shown()
    {
        var admin = new Signal<bool>(true);
        var inbox = Route("/inbox", () => Logged("inbox")).KeepAlive();
        var other = Other();
        Mount(Routes(() => admin.Value ? [inbox, other] : [other], () => P("404")));
        Go("/other");
        admin.Value = false;
        Assert.Single(log, "inbox gone");

        admin.Value = true;
        Go("/inbox");
        admin.Value = false;
        Assert.Equal(2, log.Count(l => l == "inbox gone"));
        Assert.Contains("404", Dom.Html);
    }

    [Fact]
    public void A_hidden_page_never_wins_the_title()
    {
        var title = new Signal<string>("one");
        Mount(Route("/inbox", () => Div(PageTitle(() => title.Value), P("inbox"))).KeepAlive(), Route("/other", () => P("other"), title: "Other"), Other("/plain"));
        Assert.Equal("one", history.Title);
        Go("/other");
        title.Value = "two";
        Assert.Equal("Other", history.Title);
        Go("/plain");
        Assert.Null(history.Title);
        Go("/inbox");
        Assert.Equal("two", history.Title);
    }

    [Fact]
    public void A_portal_goes_and_comes_back_with_the_page()
    {
        Mount(Route("/inbox", () => Div(new Portal { ChildContent = new Slot(() => P("toast")) })).KeepAlive(), Other());
        Assert.Contains("toast", Dom.Html);
        Go("/other");
        Assert.DoesNotContain("toast", Dom.Html);
        Go("/inbox");
        Assert.Contains("toast", Dom.Html);
    }

    [Fact]
    public void Errors_in_the_callbacks_do_not_stop_the_navigation()
    {
        App.OnError = errors.Add;
        Mount(Route("/inbox", () => { OnActivated(() => throw new InvalidOperationException("on")); OnDeactivated(() => throw new InvalidOperationException("off")); return P("inbox"); }).KeepAlive(), Other());
        Go("/other");
        Assert.Contains("other", Dom.Html);
        Assert.Equal(["on", "off"], errors.Select(e => e.Message));
        Go("/inbox");
        Assert.Contains("inbox", Dom.Html);
    }

    [Fact]
    public void An_error_in_a_hidden_page_drops_that_page_and_leaves_the_boundary_around_it_alone()
    {
        App.OnError = errors.Add;
        Scope? page = null;
        App.Mount(new Lambda(() => Div(new ErrorBoundary(
            () => Div(Routes(Route("/inbox", () => { page = Scope.Current; OnCleanup(() => log.Add("gone")); return P("inbox"); }).KeepAlive(), Other())),
            _ => P("fallback")))), "#app");
        Go("/other");

        Lifecycle.Invoke(() => throw new InvalidOperationException("timer"), page);

        Assert.Equal("timer", Assert.Single(errors).Message);
        Assert.Contains("other", Dom.Html);
        Go("/inbox");
        Assert.Equal(["gone"], log);     // with the next page change, which shows a new one
        Assert.Contains("inbox", Dom.Html);
    }

    [Fact]
    public void A_boundary_inside_the_hidden_page_gets_its_error()
    {
        Scope? inside = null;
        Mount(Route("/inbox", () => Div(new ErrorBoundary(() => { inside = Scope.Current; return P("inbox"); }, _ => P("fallback")))).KeepAlive(), Other());
        Go("/other");
        Lifecycle.Invoke(() => throw new InvalidOperationException("timer"), inside);
        Go("/inbox");
        Assert.Contains("fallback", Dom.Html);
    }

    [Fact]
    public void A_boundary_that_goes_in_a_hidden_page_leaves_its_cleanup_error_to_the_page()
    {
        App.OnError = errors.Add;
        Scope? inside = null;
        var built = 0;
        Mount(Route("/inbox", () =>
        {
            built++;
            return Div(new ErrorBoundary(() =>
            {
                inside = Scope.Current;
                // Work of the boundary's own content, as a handler is; a cleanup's own error has no owner.
                OnCleanup(() => Lifecycle.Invoke(() => throw new InvalidOperationException("cleanup"), inside));
                return P("inbox");
            }, _ => P("fallback")));
        }).KeepAlive(), Other());
        Go("/other");

        inside!.Dispose();

        Assert.Equal("cleanup", Assert.Single(errors).Message);
        Go("/inbox");
        Assert.Equal(2, built);
        Assert.Contains("inbox", Dom.Html);
    }

    [Fact]
    public void Cleanup_errors_of_dropped_pages_come_after_the_new_page_is_shown()
    {
        App.OnError = e => { errors.Add(e); throw e; };
        Mount(Route("/u/{id}", p => { OnCleanup(() => throw new InvalidOperationException("c" + p["id"])); return P("u" + p["id"]); }).KeepAlive(), Other());
        Go("/u/1", "/u/2");
        Assert.ThrowsAny<Exception>(() => Go("/other"));

        // An App.OnError that throws ends the update before its output is sent; it waits for the next one.
        Renderer.Flush();
        Assert.Contains("other", Dom.Html);
        Assert.Equal("c1", errors[0].Message);
    }

    [Fact]
    public void OnActivated_tells_a_return_from_the_first_visit()
    {
        var kept = new List<bool>();
        var plain = new List<bool>();
        Mount(Route("/inbox", () => { OnActivated(back => kept.Add(back)); return P("inbox"); }).KeepAlive(),
            Route("/other", () => { OnActivated(back => plain.Add(back)); return P("other"); }));
        Go("/other", "/inbox", "/other", "/inbox");
        Assert.Equal([false, true, true], kept);
        Assert.Equal([false, false], plain);
    }

    [Fact]
    public void A_resource_whose_source_changed_loads_once_on_return()
    {
        var version = new Signal<int>(1);
        var loads = new List<string>();
        Mount(Route("/inbox", () =>
        {
            var orders = Resource.Create(() => "v" + version.Value, (v, _) => { loads.Add(v); return Task.FromResult(v); });
            return P(Text(() => orders.Latest ?? ""));
        }).KeepAlive(), Other());

        Go("/other");
        version.Value = 2;
        version.Value = 3;
        Assert.Equal(["v1"], loads);
        Go("/inbox");
        Assert.Equal(["v1", "v3"], loads);
        Assert.Contains("v3", Dom.Html);
        Go("/other", "/inbox");
        Assert.Equal(["v1", "v3"], loads);
    }

    [Fact]
    public void RefreshIf_is_asked_on_return_and_builds_a_new_page_when_true()
    {
        var asked = 0;
        var version = 1;
        Mount(Route("/inbox", () =>
        {
            var loaded = version;
            RefreshIf(() => { asked++; return version != loaded; });
            return Logged("v" + loaded);
        }).KeepAlive(), Other());

        Go("/other", "/inbox");
        Assert.Equal(1, asked);
        Assert.Contains("v1", Dom.Html);
        Go("/other");
        version = 2;
        log.Clear();
        Go("/inbox");
        Assert.Equal(["v1 gone", "v2 built", "v2 on"], log);
        Assert.Contains("v2", Dom.Html);
        Assert.DoesNotContain("v1", Dom.Html);
    }

    [Fact]
    public void RefreshIf_that_throws_builds_a_new_page_and_the_error_comes_out()
    {
        var builds = 0;
        App.OnError = errors.Add;
        Mount(Route("/inbox", () => { builds++; RefreshIf(() => throw new InvalidOperationException("check")); return P("n" + builds); }).KeepAlive(), Other());
        Go("/other", "/inbox");
        Assert.Contains("n2", Dom.Html);
        Assert.Equal("check", Assert.Single(errors).Message);
    }

    [Fact]
    public void RemoveKeptPages_removes_one_route_or_all_and_leaves_the_shown_page()
    {
        var inbox = Route("/inbox", () => Logged("inbox")).KeepAlive();
        var sent = Route("/sent", () => Logged("sent")).KeepAlive();
        Mount(inbox, sent, Other());
        Go("/sent", "/other");
        log.Clear();
        router.RemoveKeptPages(inbox);
        Assert.Equal(["inbox gone"], log);
        Go("/sent");
        router.RemoveKeptPages(sent);
        Assert.DoesNotContain("sent gone", log);
        Go("/other");
        log.Clear();
        router.RemoveKeptPages();
        Assert.Equal(["sent gone"], log);
        Go("/sent");
        Assert.Contains("sent built", log);
    }

    [Fact]
    public void RemoveKeptPages_reaches_pages_kept_in_a_layout_that_is_put_aside()
    {
        var a = Route("/a", () => Logged("a")).KeepAlive();
        Mount(Route("/set/*", () => Div(Routes(a, Route("/b", () => Logged("b"))))).KeepAlive(), Other());
        Go("/set/a", "/set/b", "/other");
        log.Clear();
        router.RemoveKeptPages(a);
        Assert.Equal(["a gone"], log);
        Go("/set/b");
        Assert.Contains("b", Dom.Html);
        Go("/set/a");
        Assert.Contains("a built", log);
    }

    private sealed class Throwing(IReadOnlyList<Route> routes) : RouteOutlet
    {
        public bool OnRemove;
        public bool OnInsert;
        public int Limit { set => MaxKeptPages = value; }

        protected internal override IReadOnlyList<Route> GetRoutes() => routes;

        protected internal override bool ShouldKeep(Route route) => route.Meta is "keep";

        protected internal override void RemovePage(Node page)
        {
            base.RemovePage(page);
            if (OnRemove)
            {
                throw new InvalidOperationException("remove");
            }
        }

        protected internal override void InsertPage(Node page)
        {
            if (OnInsert)
            {
                throw new InvalidOperationException("insert");
            }

            base.InsertPage(page);
        }
    }

    [Fact]
    public void A_custom_outlet_keeps_by_its_own_rule_and_survives_its_own_errors()
    {
        App.OnError = errors.Add;
        var outlet = new Throwing([Route("/inbox", () => Logged("inbox"), meta: "keep"), Route("/a", () => Logged("a"), meta: "keep"), Other()]) { Limit = 2 };
        App.Mount(new Lambda(() => Div(outlet)), "#app");
        Go("/a", "/other", "/inbox");
        Assert.Single(log, "inbox built");

        outlet.OnRemove = true;
        Go("/other");
        outlet.OnRemove = false;
        Assert.Equal("remove", Assert.Single(errors).Message);

        // As in an app that keeps no page: the update stops there, and the next navigation goes on from the same page.
        Go("/a", "/other");
        Assert.DoesNotContain("inbox gone", log);
        Assert.Contains("other", Dom.Html);

        outlet.OnInsert = true;
        Go("/a");
        outlet.OnInsert = false;
        Assert.Equal("insert", errors[1].Message);
        Go("/other", "/a");
        Assert.Single(log, "a built");
        Assert.Contains("<p>a</p>", Dom.Html);
        Assert.Equal(0, Scheduler.WaitingDrivers);
    }

    [Fact]
    public void Names_of_a_kept_layouts_own_routes_count_while_it_is_shown()
    {
        var asked = false;
        Mount(Route("/set/*", () =>
        {
            RefreshIf(() => { asked = router.HasRoute("users"); return false; });
            return Div(Routes(Route("/users", () => P("users"), name: "users")));
        }).KeepAlive(), Other());
        Go("/set/users");
        Assert.Equal("/set/users", router.PathFor("users"));

        Go("/other");
        Assert.False(router.HasRoute("users"));

        // The question is asked before the page is back, so the names made there lack the page's own.
        Go("/set/users");
        Assert.False(asked);
        Assert.Equal("/set/users", router.PathFor("users"));
    }

    [Fact]
    public void Names_of_a_page_put_aside_go_also_when_they_were_asked_for_as_it_left()
    {
        // The stale page's question makes the names while the layout is still shown.
        Mount(Route("/inbox", () => { RefreshIf(() => router.HasRoute("users")); return P("inbox"); }).KeepAlive(),
            Route("/set/*", () => Div(Routes(Route("/users", () => P("users"), name: "users")))).KeepAlive());
        Go("/set/users", "/inbox");
        Assert.Contains("inbox", Dom.Html);
        Assert.False(router.HasRoute("users"));
    }

    [Fact]
    public void Routes_built_while_the_page_is_hidden_wait_for_it()
    {
        var ready = new Signal<bool>(false);
        Mount(Route("/set/*", () => Div(When(() => ready.Value, () => Div(new Portal { ChildContent = new Slot(() => P("toast")) }, Routes(Route("/users", () => Logged("users"), name: "users")))))).KeepAlive().RunWhileHidden(),
            Route("/other/*", () => P("other")));
        Go("/set/users", "/other/users");
        Assert.False(router.HasRoute("users"));

        ready.Value = true;
        Assert.Equal(["users built"], log);
        Assert.DoesNotContain("toast", Dom.Html);
        Assert.False(router.HasRoute("users"));
        Assert.Equal(["/other/*"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));

        Go("/set/users");
        Assert.Equal(["users built", "users on"], log);
        Assert.Contains("toast", Dom.Html);
        Assert.Equal("/set/users", router.PathFor("users"));
        Assert.Equal(["/set/*", "/users"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));

        Go("/other");
        ready.Value = false;
        Assert.Contains("users gone", log);
        Go("/set/users");
        Assert.False(router.HasRoute("users"));
    }

    [Fact]
    public void An_effect_waits_for_the_page_and_for_each_branch_around_it()
    {
        var on = new Signal<bool>(true);
        var runs = 0;
        Mount(Route("/inbox", () => Div(When(() => on.Value, () => Div(When(() => tick.Value < 5, () => P(Text(() => { runs++; return "t" + tick.Value; }))))))).KeepAlive(), Other());
        Go("/other");
        tick.Value = 1;
        tick.Value = 7;
        on.Value = false;
        Go("/inbox");
        Assert.Equal(1, runs);
        Assert.DoesNotContain("t7", Dom.Html);
        on.Value = true;
        tick.Value = 2;
        Assert.Contains("t2", Dom.Html);
        Assert.Equal(0, Scheduler.WaitingDrivers);
    }

    [Fact]
    public void A_page_shown_at_a_fragment_does_not_get_its_scroll_position_back()
    {
        Mount(Route("/inbox", () => P("inbox")).KeepAlive(), Other());
        Go("/other", "/inbox#end");
        Assert.Equal(["hide True", "show False"], Dom.KeptCalls);
    }

    [Fact]
    public async Task A_navigation_goes_on_when_the_page_whose_guard_waits_is_put_aside()
    {
        var never = new TaskCompletionSource<bool>();
        var admin = new Signal<bool>(false);
        var early = Route("/inbox", () => P("admin inbox"));
        var inbox = Route("/inbox", () => { router.BeforeLeave(_ => new ValueTask<bool>(never.Task)); return P("inbox"); }).KeepAlive();
        var other = Other();
        Mount(Routes(() => admin.Value ? [early, inbox, other] : [inbox, other]));

        var done = router.NavigateAsync("/other");
        Assert.False(done.IsCompleted);
        admin.Value = true;

        Assert.True(done.IsCompleted);
        Assert.True(await done);
        Assert.Contains("other", Dom.Html);
    }

    [Fact]
    public void Removing_many_kept_pages_removes_each_once()
    {
        Mount(Route("/u/{id}", p => Logged(p["id"]!)).KeepAlive(50), Other());
        for (var i = 0; i < 60; i++)
        {
            Go("/u/" + i);
        }

        Go("/other");
        Assert.Equal(10, log.Count(l => l.EndsWith("gone")));
        router.RemoveKeptPages();
        Assert.Equal(60, log.Count(l => l.EndsWith("gone")));
        Assert.Equal(60, log.Where(l => l.EndsWith("gone")).Distinct().Count());
    }

    [Fact]
    public async Task A_server_render_shows_a_kept_page_and_runs_no_callback()
    {
        var calls = 0;
        var inbox = Route("/inbox", () => { OnActivated(() => calls++); OnDeactivated(() => calls++); return P("inbox"); }).KeepAlive();
        var renders = Enumerable.Range(0, 2).Select(_ => ServerRenderer.RenderIsolatedAsync(() => new Lambda(() => Div(Routes(inbox))), new ServerRenderOptions { Path = "/inbox" }));
        foreach (var result in await Task.WhenAll(renders))
        {
            Assert.Contains("inbox", result.Html);
        }

        Assert.Equal(0, calls);
    }

    [Fact]
    public void Outside_any_component_it_works_too()
    {
        var seen = new List<bool>();
        OnActivated(seen.Add);
        OnDeactivated(() => seen.Add(true));
        RefreshIf(() => true);
        Scheduler.Flush();
        Assert.Equal([false], seen);

        // In an app without route titles nothing sets this.
        var titles = RouteOutlet.TitleChanged;
        RouteOutlet.TitleChanged = null;
        try
        {
            _ = Div(PageTitle(() => "free"), Routes(new Route("/inbox", _ => Logged("inbox")).KeepAlive(), Other()));
            Go("/other", "/inbox");
        }
        finally
        {
            RouteOutlet.TitleChanged = titles;
        }

        Assert.Single(log, "inbox built");
        Assert.Equal("free", history.Title);
    }

    [Fact]
    public void A_host_that_restores_nothing_still_shows_the_page_again()
    {
        Renderer.Initialize(new PlainHost(Dom));
        Mount(Route("/inbox", () => Logged("inbox")).KeepAlive(), Other());
        Go("/other", "/inbox");
        Assert.Contains("<p>inbox</p>", Dom.Html);
        Assert.Single(log, "inbox built");
        Assert.Empty(Dom.KeptCalls);
    }

    [Fact]
    public void A_page_is_told_that_it_is_shown_when_the_host_fails_to_restore_it()
    {
        Renderer.Initialize(new FailingHost(Dom));
        Mount(Route("/inbox", () => Logged("inbox")).KeepAlive(), Other());
        Go("/other");

        Assert.Equal("restore 2", Assert.Throws<InvalidOperationException>(() => Go("/inbox")).Message);
        Assert.Contains("<p>inbox</p>", Dom.Html);
        Assert.Equal(["inbox built", "inbox on", "inbox stopped", "inbox off", "inbox on"], log);

        Go("/other");
        Assert.Equal(["inbox stopped", "inbox off"], log[^2..]);
    }

    private sealed class FailingHost(IDomHost inner) : IDomHost, IKeepHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops) => inner.ApplyBatch(ops);

        public void Keep(int id, int step)
        {
            if (step > 0)
            {
                throw new InvalidOperationException("restore " + step);
            }
        }
    }

    private sealed class PlainHost(IDomHost inner) : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops) => inner.ApplyBatch(ops);
    }

    [Fact]
    public void A_page_that_leaves_again_as_it_comes_back_is_not_activated()
    {
        var reloads = 0;
        Mount(Route("/inbox", () =>
        {
            var node = Logged("inbox");
            return Div(node, Text(() =>
            {
                if (tick.Value == 1)
                {
                    router.Navigate("/other");
                }
                else if (tick.Value == 2 && reloads++ == 0)
                {
                    router.Reload();
                }

                return "";
            }));
        }).KeepAlive(), Other());

        Go("/other");
        log.Clear();
        tick.Value = 1;
        Go("/inbox");
        Assert.Contains("other", Dom.Html);
        Assert.Empty(log);

        tick.Value = 2;
        Go("/inbox");
        Assert.Contains("<p>inbox</p>", Dom.Html);
        Assert.Single(log, "inbox on");     // the new page
        Assert.Single(log, "inbox gone");
    }

    [Fact]
    public void Callbacks_of_branches_that_went_are_let_go()
    {
        Mount(Route("/inbox", () =>
        {
            OnActivated(() => OnDeactivated(() => log.Add("late")));
            for (var i = 0; i < 15; i++)
            {
                OnDeactivated(() => { });
            }

            return Div(When(() => tick.Value % 2 == 1, () => { OnDeactivated(() => log.Add("row")); return P("row"); }));
        }).KeepAlive(), Other());

        for (var i = 1; i <= 30; i++)
        {
            tick.Value = i;
        }

        Go("/other");
        Assert.Equal(["late"], log);
        Go("/inbox");     // one more is added while they run
        tick.Value = 31;
        Go("/other");
        Assert.Equal(["late", "late", "row"], log.Order());
    }

    [Fact]
    public void An_outlet_shown_again_in_a_hidden_page_joins_that_page()
    {
        var inner = Routes(Route("/inbox", () => P("inner")));
        Mount(Route("/inbox", () => Div(When(() => tick.Value % 2 == 1, () => Div(inner)))).KeepAlive().RunWhileHidden(), Other());
        Go("/other");
        for (var i = 1; i <= 3; i++)
        {
            tick.Value = i;
        }

        Assert.Equal(["/other"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
        Go("/inbox");
        Assert.Contains("inner", Dom.Html);
        Assert.Equal(["/inbox", "/inbox"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void A_route_made_with_the_render_of_a_kept_one_is_not_kept()
    {
        var inbox = Route("/inbox", () => Logged("inbox")).KeepAlive();
        Mount(inbox, new Route("/copy", inbox.Render), Other());
        Go("/other", "/copy", "/other");
        Assert.Equal(["inbox gone"], log.Where(l => l.EndsWith("gone")));
        Go("/inbox");
        Assert.Equal(2, log.Count(l => l == "inbox built"));
    }

    [Fact]
    public void A_custom_outlet_without_a_limit_keeps_one_page_of_each_route()
    {
        _ = Other().KeepAlive();
        var outlet = new Throwing([Route("/u/{id}", p => Logged(p["id"]!), meta: "keep"), Route("/inbox", () => Logged("inbox"), meta: "keep"), Other()]);
        Assert.Equal(0, outlet.MaxKeptPages);
        App.Mount(new Lambda(() => Div(outlet)), "#app");
        Assert.Equal(0, outlet.MaxKeptPages);
        Go("/u/1", "/u/2", "/other");
        Assert.Equal(["1 gone"], log.Where(l => l.EndsWith("gone")));
        outlet.Limit = 3;
        Assert.Equal(3, outlet.MaxKeptPages);
    }

    [Fact]
    public void Errors_of_pages_that_go_come_out_once_the_update_is_done()
    {
        App.OnError = e => { errors.Add(e); throw e; };
        var admin = new Signal<bool>(true);
        var inbox = Route("/inbox", () => { OnCleanup(() => throw new InvalidOperationException("inbox")); return P("inbox"); }).KeepAlive();
        var other = Route("/other", () => { OnCleanup(() => throw new InvalidOperationException("other")); return P("other"); });
        var plain = Route("/plain", () => Logged("plain"));
        Mount(Routes(() => admin.Value ? [inbox, other, plain] : [other, plain]));

        // The page that goes throws, and the kept one is back all the same.
        Go("/other");
        Assert.ThrowsAny<Exception>(() => Go("/inbox"));
        Renderer.Flush();
        Assert.Contains("inbox", Dom.Html);
        Assert.Equal("other", errors[^1].Message);

        // The kept page throws, and the shown one is built again all the same.
        Go("/plain");
        Assert.ThrowsAny<Exception>(() => router.Reload(RouteLevel.All));
        Renderer.Flush();
        Assert.Equal(2, log.Count(l => l == "plain built"));
        Assert.Equal("inbox", errors[^1].Message);

        Go("/inbox", "/plain");
        errors.Clear();
        Assert.ThrowsAny<Exception>(() => admin.Value = false);
        Assert.Equal("inbox", errors[^1].Message);
    }

    // As in an app that keeps no page: another test has turned the code on for good.
    private static void TurnOff() =>
        (KeptHooks.InUse, KeptHooks.Pages, KeptHooks.Tabs, KeptHooks.Limits, KeptHooks.RunsHidden, KeptHooks.Checks) = (null, null, null, null, null, null);

    [Fact]
    public void Kept_pages_can_be_turned_on_while_a_page_is_shown()
    {
        TurnOff();
        try
        {
            var asked = 0;
            var shown = new Signal<bool>(true);
            var routes = Routes(
                Route("/inbox", () => { router.BeforeLeave(_ => { asked++; return new ValueTask<bool>(true); }); return Logged("inbox"); }),
                Other());
            App.Mount(new Lambda(() => Div(When(() => shown.Value, () => Div(routes)))), "#app");
            shown.Value = false;
            shown.Value = true;

            _ = Other("/late").KeepAlive();
            router.RemoveKeptPages();
            router.Reload(RouteLevel.All);
            Assert.Equal(1, asked);
            Assert.Equal(3, log.Count(l => l == "inbox built"));
            router.Reload(RouteLevel.All);     // the outlet can keep pages now, and has none
            Assert.Equal(4, log.Count(l => l == "inbox built"));

            shown.Value = false;
            shown.Value = true;
            Go("/other");
            Assert.Equal(3, asked);
            Assert.Contains("other", Dom.Html);
        }
        finally
        {
            KeptPages.Enable();
        }
    }

    [Fact]
    public void Kept_pages_can_be_turned_on_while_a_page_goes()
    {
        TurnOff();
        try
        {
            Mount(Route("/inbox", () => { OnCleanup(() => Other("/late").KeepAlive()); return P("inbox"); }), Other());
            Go("/other");
            Assert.Contains("other", Dom.Html);
            Assert.NotNull(KeptHooks.Pages);
            Go("/inbox");
            Assert.Contains("inbox", Dom.Html);
        }
        finally
        {
            KeptPages.Enable();
        }
    }

    // Other tests in this process keep pages, which turns the code on for good; here it is off, as in an app that keeps none.
    [Fact]
    public async Task Without_kept_pages_everything_works_as_before()
    {
        TurnOff();
        try
        {
            var answer = new TaskCompletionSource<bool>();
            var dirty = new Signal<bool>(true);
            Mount(
                Route("/inbox/*", () =>
                {
                    router.BeforeLeave(_ => new ValueTask<bool>(answer.Task));
                    router.BeforeUnload(() => dirty.Value);
                    return Div(PageTitle(() => "t" + tick.Value), new Portal { ChildContent = new Slot(() => P("toast")) },
                        When(() => tick.Value < 5, () => P(Text(() => "n" + tick.Value))), Routes(Route("/", () => Logged("inner"))));
                }),
                Other());
            Assert.Equal("t0", history.Title);
            Assert.True(history.UnloadWarning);
            Assert.Contains("toast", Dom.Html);
            tick.Value = 7;
            Assert.DoesNotContain("n7", Dom.Html);

            router.Reload();
            router.Reload(RouteLevel.All);
            answer.SetResult(true);
            Assert.True(await router.NavigateAsync("/other"));

            Assert.Contains("other", Dom.Html);
            Assert.DoesNotContain("toast", Dom.Html);
            Assert.False(history.UnloadWarning);
            Assert.DoesNotContain("inner off", log);
            Assert.Empty(Dom.KeptCalls);
            Assert.Null(KeptHooks.Pages);
        }
        finally
        {
            KeptPages.Enable();
        }
    }
}
