using System.Runtime.CompilerServices;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route tables that change: Routes(() => …) and children: () => ….</summary>
public class RouterTableTests : RendererTest
{
    private readonly MemoryHistory history = new("/a");
    private readonly Router router;
    private readonly Signal<bool> isAdmin = new(false);
    private int builds;

    public RouterTableTests() => router = Router.Install(history);

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    // Calls the new overloads could make ambiguous: they have to compile, and bind as before.
    private static Routes[] Calls(Route home, Func<Node> notFound) =>
    [
        Routes(() => P("404")), Routes(() => throw new InvalidOperationException()),
        Routes(notFound, home), Routes(home), Routes([home]), Routes(() => P("404"), home),
        new([home]), new([home], () => P("404")),
    ];

    private static Route[] RouteCalls() =>
    [
        Route("/a", () => P("A"), null), Route("/a", () => P("A"), "a"), Route("/a", () => P("A"), children: null),
        Route("/a", () => P("A"), children: []), Route("/a", _ => P("A"), null, "Title"), new("/a", _ => P("A"), null),
    ];

    [Fact]
    public void Old_calls_bind_to_the_old_overloads()
    {
        Assert.Equal(8, Calls(Route("/", () => P("x")), () => P("404")).Length);
        Assert.All(RouteCalls().Take(3), r => Assert.Null(r.Children));
    }

    private Route Page(string path, string? name = null) => Route(path, () => { builds++; return P("page " + path); }, name: name);

    private void Mount(Func<IReadOnlyList<Route>> table) => App.Mount(new Lambda(() => Div(Routes(table, () => P("404")))), "#app");

    [Fact]
    public void A_page_whose_route_stays_is_kept()
    {
        var a = Page("/a");
        var admin = Page("/admin");
        Mount(() => isAdmin.Value ? [a, admin] : [a]);

        isAdmin.Value = true;
        Assert.Equal(1, builds);

        router.Navigate("/admin");
        isAdmin.Value = false;
        Assert.Contains("404", Dom.Html);
        Assert.Equal("/admin", router.Path.Value);

        isAdmin.Value = true;
        Assert.Contains("page /admin", Dom.Html);
    }

    [Fact]
    public void An_earlier_route_that_now_matches_is_shown()
    {
        var a = Page("/a");
        var special = Route("/a", () => P("special"));
        Mount(() => isAdmin.Value ? [special, a] : [a]);

        isAdmin.Value = true;
        Assert.Contains("special", Dom.Html);
    }

    [Fact]
    public void A_changed_children_table_keeps_the_layout()
    {
        var layouts = 0;
        var users = Page("/users", "users");
        var profile = Page("/");
        var settings = Route("/settings", () => { layouts++; return Section(Routes(() => P("none"))); }, children: () => isAdmin.Value ? [profile, users] : [profile]);
        App.Mount(new Lambda(() => Div(Routes(settings))), "#app");
        router.Navigate("/settings/users");
        Assert.Contains("none", Dom.Html);

        isAdmin.Value = true;
        Assert.Contains("page /users", Dom.Html);
        Assert.Equal(1, layouts);
        Assert.Equal("/settings/users", router.PathFor("users"));   // one path, though its layout is shown as well
    }

    [Fact]
    public void Names_follow_the_children_of_a_layout_that_is_not_shown()
    {
        var users = Page("/users", "users");
        var settings = Route("/settings", () => Div(Routes()), children: () => isAdmin.Value ? [users] : []);
        App.Mount(new Lambda(() => Div(Routes(Page("/a"), settings))), "#app");
        var seen = new List<bool>();
        using var effect = new Effect(() => seen.Add(router.HasRoute("users")));

        isAdmin.Value = true;
        Assert.Equal("/settings/users", router.PathFor("users"));
        isAdmin.Value = false;
        Assert.Equal([false, true, false], seen);
        Assert.Throws<InvalidOperationException>(() => router.PathFor("users"));
    }

    [Fact]
    public void Names_are_up_to_date_inside_the_batch_that_changes_the_table()
    {
        var a = Page("/a");
        var admin = Page("/admin", "admin");
        Mount(() => isAdmin.Value ? [a, admin] : [a]);
        Assert.False(router.HasRoute("admin"));

        Scheduler.Batch(() =>
        {
            isAdmin.Value = true;
            Assert.Equal("/admin", router.PathFor("admin"));
        });
    }

    [Fact]
    public void Names_of_rows_that_each_have_a_table_function_stay_right()
    {
        var rows = new Signal<int>(0);
        App.Mount(new Lambda(() => Div(Each(
            () => (IReadOnlyList<int>)Enumerable.Range(0, rows.Value).ToList(),
            i => i,
            i =>
            {
                var own = Route("/a", () => P("row"), name: "row" + i);
                var admin = Route("/admin", () => P("admin"), name: "admin" + i);
                var list = Div(Routes(() => isAdmin.Value ? [own, admin] : [own]));
                Assert.Equal("/a", router.PathFor("row" + i));
                return list;
            }))), "#app");
        for (var n = 1; n <= 20; n++)
        {
            rows.Value = n;
        }

        Assert.False(router.HasRoute("admin3"));
        isAdmin.Value = true;
        Assert.All(Enumerable.Range(0, 20), i => Assert.True(router.HasRoute("admin" + i)));
    }

    [Fact]
    public void A_table_that_throws_keeps_the_last_page_and_the_names_recover()
    {
        var broken = new Signal<bool>(false);
        var a = Page("/a", "a");
        var admin = Page("/admin", "admin");
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        Mount(() => broken.Value ? throw new InvalidOperationException("table") : isAdmin.Value ? [a, admin] : [a]);
        Assert.True(router.HasRoute("a"));

        broken.Value = true;
        Assert.Contains("page /a", Dom.Html);
        Assert.Equal("table", Assert.Single(errors).Message);
        Assert.Throws<InvalidOperationException>(() => router.HasRoute("a"));

        Scheduler.Batch(() => { isAdmin.Value = true; broken.Value = false; });
        Assert.True(router.HasRoute("admin"));
    }

    [Fact]
    public void A_table_change_is_not_a_navigation()
    {
        var a = Page("/a");
        var asked = 0;
        Mount(() => isAdmin.Value ? [] : [a]);
        router.BeforeNavigate(_ => { asked++; return new ValueTask<bool>(true); });
        var scrolls = history.ScrollsToTop;

        isAdmin.Value = true;

        Assert.Equal(0, asked);
        Assert.Equal(scrolls, history.ScrollsToTop);
        Assert.Equal("/a", router.Path.Value);
        Assert.Contains("404", Dom.Html);
    }

    [Fact]
    public async Task A_guard_that_waited_sees_the_table_of_the_commit()
    {
        var a = Page("/a");
        var admin = Route("/admin", () => P("admin"), meta: "admin");
        Mount(() => isAdmin.Value ? [a, admin] : [a]);
        var answer = new TaskCompletionSource<bool>();
        var before = -1;
        var after = -1;
        router.BeforeNavigate(nav => { before = nav.ToMatch.Count; return new ValueTask<bool>(answer.Task); });
        router.BeforeNavigate(nav => { after = nav.ToMatch.Count; return new ValueTask<bool>(true); });

        var done = router.NavigateAsync("/admin");
        isAdmin.Value = true;
        answer.SetResult(true);

        Assert.True(await done);
        Assert.Equal((0, 1), (before, after));
        Assert.Contains("admin", Dom.Html);
    }

    [Fact]
    public async Task A_navigation_goes_on_when_the_page_whose_guard_waits_leaves_the_table()
    {
        var never = new TaskCompletionSource<bool>();
        var a = Route("/a", () => { router.BeforeLeave(_ => new ValueTask<bool>(never.Task)); return P("A"); });
        var b = Page("/b");
        Mount(() => isAdmin.Value ? [b] : [a, b]);

        var done = router.NavigateAsync("/b");
        Assert.False(done.IsCompleted);
        isAdmin.Value = true;

        Assert.True(done.IsCompleted);
        Assert.True(await done);
        Assert.Contains("page /b", Dom.Html);
        never.SetResult(false);
        Assert.Equal("/b", router.Path.Value);
    }

    [Fact]
    public void A_reload_in_the_batch_that_removes_the_route_does_not_build_it_again()
    {
        var a = Page("/a");
        Mount(() => isAdmin.Value ? [] : [a]);

        Scheduler.Batch(() => { isAdmin.Value = true; router.Reload(); });

        Assert.Equal(1, builds);
        Assert.Contains("404", Dom.Html);
    }

    [Fact]
    public void A_reload_in_the_batch_that_adds_a_route_rebuilds_once()
    {
        var a = Page("/a");
        var b = Page("/b");
        Mount(() => isAdmin.Value ? [a, b] : [a]);

        Scheduler.Batch(() => { isAdmin.Value = true; router.Reload(); });

        Assert.Equal(2, builds);
    }

    [Fact]
    public void An_effect_whose_lookup_threw_runs_again_once_the_table_works()
    {
        var step = new Signal<int>(0);
        var profile = Page("/profile", "profile");
        var settings = Route("/settings", () => Div(Routes()), children: () => step.Value is 1 or 2 ? throw new InvalidOperationException("table") : step.Value == 0 ? [] : [profile]);
        App.Mount(new Lambda(() => Div(Routes(Page("/a", "a"), settings))), "#app");
        var seen = new List<string>();
        using var effect = new Effect(() =>
        {
            try
            {
                seen.Add(router.HasRoute("profile").ToString());
            }
            catch (InvalidOperationException ex)
            {
                seen.Add(ex.Message);
            }
        });

        for (var i = 1; i <= 3; i++)
        {
            step.Value = i;
        }

        Assert.Equal(["False", "table", "table", "True"], seen);
        Assert.True(router.HasRoute("a"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_function_that_throws_once_loses_no_names(int failing)
    {
        var show = new Signal<bool>(false);
        var fails = 0;
        Routes Table(int at)
        {
            var own = Route("/a", () => P("x"), name: "t-" + at);
            return Routes(() => at == failing && fails-- > 0 ? throw new InvalidOperationException("table") : [own]);
        }

        App.Mount(new Lambda(() => Div(
            Routes(Page("/a", "home")),
            When(() => show.Value, () => Div(Table(0), Table(1), Table(2))))), "#app");
        Assert.True(router.HasRoute("home"));

        show.Value = true;
        fails = 1;
        Assert.Throws<InvalidOperationException>(() => router.HasRoute("home"));

        foreach (var name in new[] { "home", "t-0", "t-1", "t-2" })
        {
            Assert.Equal("/a", router.PathFor(name));
        }
    }

    [Fact]
    public void A_table_function_that_looks_a_name_up_gets_a_clear_error()
    {
        var a = Page("/a", "home");

        var error = Assert.Throws<InvalidOperationException>(() => Mount(() => router.HasRoute("home") ? [a] : []));

        Assert.Contains("names come from the table", error.Message);
    }

    [Fact]
    public async Task A_leave_guard_that_answers_later_still_decides()
    {
        var answers = new Queue<TaskCompletionSource<bool>>();
        var a = Route("/a", () =>
        {
            router.BeforeLeave(_ =>
            {
                answers.Enqueue(new TaskCompletionSource<bool>());
                return new ValueTask<bool>(answers.Last().Task);
            });
            return P("page /a");
        });
        var b = Page("/b");
        Mount(() => [a, b]);

        var refused = router.NavigateAsync("/b");
        answers.Dequeue().SetResult(false);
        Assert.False(await refused);
        Assert.Contains("page /a", Dom.Html);

        var cancelled = router.NavigateAsync("/b");
        answers.Dequeue().SetCanceled();
        Assert.False(await cancelled);

        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var faulted = router.NavigateAsync("/b");
        answers.Dequeue().SetException(new InvalidOperationException("guard"));
        Assert.False(await faulted);
        Assert.Equal("guard", Assert.Single(errors).Message);

        var allowed = router.NavigateAsync("/b");
        answers.Dequeue().SetResult(true);
        Assert.True(await allowed);
        Assert.Contains("page /b", Dom.Html);
    }

    [Fact]
    public async Task A_guard_in_a_part_of_the_page_that_goes_still_decides()
    {
        var part = new Signal<bool>(true);
        var answer = new TaskCompletionSource<bool>();
        var a = Route("/a", () => Div(When(() => part.Value, () =>
        {
            router.BeforeLeave(_ => new ValueTask<bool>(answer.Task));
            return P("part");
        })));
        var b = Page("/b");
        Mount(() => [a, b]);

        var done = router.NavigateAsync("/b");
        part.Value = false;
        Assert.False(done.IsCompleted);

        answer.SetResult(false);
        Assert.False(await done);
        Assert.Equal("/a", router.Path.Value);
    }

    [Fact]
    public async Task A_guard_that_redirects_does_not_wait_for_its_answer()
    {
        var never = new TaskCompletionSource<bool>();
        var a = Route("/a", () =>
        {
            router.BeforeLeave(nav =>
            {
                if (nav.To == "/b")
                {
                    nav.Redirect("/c");
                    return new ValueTask<bool>(never.Task);
                }

                return new ValueTask<bool>(true);
            });
            return P("A");
        });
        var b = Page("/b");
        var c = Page("/c");
        Mount(() => [a, b, c]);

        Assert.False(await router.NavigateAsync("/b"));

        Assert.Contains("page /c", Dom.Html);
    }

    [Fact]
    public void Names_follow_a_route_that_takes_the_place_of_another()
    {
        var step = new Signal<int>(0);
        var a = Page("/a");
        var b = Page("/b", "b");
        var c = Page("/c", "c");
        Mount(() => step.Value == 0 ? [a, b] : [a, c]);
        Assert.True(router.HasRoute("b"));

        for (var i = 1; i <= 2; i++)
        {
            step.Value = i;                             // the second time it returns the same routes
            Assert.False(router.HasRoute("b"));
            Assert.True(router.HasRoute("c"));
        }
    }

    [Fact]
    public void Children_can_be_read_without_a_router()
    {
        var page = Page("/x");
        var settings = Route("/settings/{id}", p => P(p.Get("id")), children: () => [page]);
        Router.Reset();

        Assert.Same(page, Assert.Single(settings.Children!));
    }

    // Other tests in this process use table functions, which turns their code on for good; here it is off, as in an app
    // that has none.
    [Fact]
    public async Task Without_table_functions_names_guards_and_reloads_work_as_before()
    {
        RouteTables.InUse = null;
        try
        {
            var answer = new TaskCompletionSource<bool>();
            var a = Route("/a", () => { builds++; router.BeforeLeave(_ => new ValueTask<bool>(answer.Task)); return P("A"); }, name: "a");
            App.Mount(new Lambda(() => Div(Routes(a, Page("/b", "b")))), "#app");
            Assert.Equal("/b", router.PathFor("b"));

            var done = router.NavigateAsync("/b");
            Assert.False(done.IsCompleted);
            answer.SetResult(true);
            Assert.True(await done);
            Assert.Contains("page /b", Dom.Html);

            router.Reload();
            Assert.Equal(3, builds);
            Assert.Null(RouteTables.InUse);
        }
        finally
        {
            RouteTables.Enable();
        }
    }

    [Fact]
    public void The_target_is_matched_once_while_no_guard_waits()
    {
        var a = Page("/a");
        var b = Page("/b");
        Mount(() => [a, b]);
        IReadOnlyList<RouteMatch>? first = null;
        router.BeforeNavigate(nav => { first = nav.ToMatch; return new ValueTask<bool>(true); });
        router.BeforeNavigate(nav => { Assert.Same(first, nav.ToMatch); return new ValueTask<bool>(true); });

        router.Navigate("/b");

        Assert.Same(b, Assert.Single(first!).Route);
    }

    [Fact]
    public void Names_follow_a_route_swapped_in_a_layout_that_is_not_shown()
    {
        var x = Page("/x", "x");
        var y = Page("/y", "y");
        var settings = Route("/settings", () => Div(Routes()), children: () => isAdmin.Value ? [y] : [x]);
        App.Mount(new Lambda(() => Div(Routes(Page("/a"), settings))), "#app");
        Assert.True(router.HasRoute("x"));

        isAdmin.Value = true;               // as many routes as before
        Assert.False(router.HasRoute("x"));
        Assert.True(router.HasRoute("y"));
    }

    [Fact]
    public void Names_follow_a_selector_read_before_the_update()
    {
        var id = new Signal<int>(1);
        var selected = new Selector<int>(id);
        var a = Page("/a");
        var admin = Page("/admin", "admin");
        Mount(() => selected.Is(2) ? [a, admin] : [a]);
        Assert.False(router.HasRoute("admin"));

        Scheduler.Batch(() =>
        {
            id.Value = 2;
            Assert.True(router.HasRoute("admin"));
        });
    }

    [Fact]
    public void A_computed_that_turns_out_the_same_changes_no_names()
    {
        var count = new Signal<int>(0);
        var many = new Computed<bool>(() => count.Value > 1);
        var calls = 0;
        var users = Page("/users", "users");
        var settings = Route("/settings", () => Div(Routes()), children: () => { calls++; return many.Value ? [users] : []; });
        App.Mount(new Lambda(() => Div(Routes(Page("/a"), settings))), "#app");
        var seen = new List<bool>();
        using var effect = new Effect(() => seen.Add(router.HasRoute("users")));

        var before = calls;
        count.Value = 1;
        Assert.Equal(before, calls);
        count.Value = 2;
        Assert.Equal([false, true], seen);
    }

    [Fact]
    public void A_follower_from_before_a_second_table_still_follows_the_first()
    {
        var first = new Signal<bool>(false);
        var second = new Signal<bool>(false);
        var rows = new Signal<int>(0);
        var x = Page("/x", "x");
        var y = Page("/y", "y");
        var a = Page("/a");

        // Two functions in the first walk, so the second walk's link isn't merged with it.
        App.Mount(new Lambda(() => Div(
            Routes(() => first.Value ? [a, x] : [a]),
            Routes(() => [a]),
            Each(() => Enumerable.Range(0, rows.Value).ToArray(), i => i, _ => Div(Routes(() => second.Value ? [a, y] : [a]))))), "#app");
        var seen = new List<bool>();
        using var effect = new Effect(() => seen.Add(router.HasRoute("x")));
        rows.Value = 1;
        router.HasRoute("y");
        second.Value = true;
        Assert.True(router.HasRoute("y"));

        first.Value = true;
        Assert.True(seen[^1]);
    }

    [Fact]
    public void A_follower_from_before_its_link_was_merged_still_follows_it()
    {
        var first = new Signal<bool>(false);
        var rows = new Signal<int>(0);
        var x = Page("/x", "x");
        var a = Page("/a");
        App.Mount(new Lambda(() => Div(
            Routes(() => first.Value ? [a, x] : [a]),
            Each(() => Enumerable.Range(0, rows.Value).ToArray(), i => i, _ => Div(Routes(() => [a]))))), "#app");
        var seen = new List<bool>();
        using var effect = new Effect(() => seen.Add(router.HasRoute("x")));
        rows.Value = 1;
        router.HasRoute("x");               // merges the row's function into a new link

        first.Value = true;
        Assert.Equal([false, true], seen);
    }

    [Fact]
    public void A_follower_and_a_lookup_still_see_a_change_after_the_router_is_reset()
    {
        var a = Page("/a");
        var admin = Page("/admin", "admin");
        Mount(() => isAdmin.Value ? [a, admin] : [a]);
        var runs = 0;
        using var effect = new Effect(() => { runs++; router.HasRoute("admin"); });
        Router.Reset();
        isAdmin.Value = true;
        Assert.Equal(2, runs);
        App.Unmount();

        var other = Router.Install(new MemoryHistory("/a"));
        Mount(() => isAdmin.Value ? [a, admin] : [a]);
        Assert.True(other.HasRoute("admin"));
        Router.Reset();
        isAdmin.Value = false;
        Assert.False(other.HasRoute("admin"));
    }

    // ---- links between the names and the functions that are no longer used are let go ----

    private const int Changes = 200;

    private readonly List<WeakReference> links = new();

    // In a frame of its own, so no local keeps a link alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Note() => links.Add(new WeakReference(router.Tables));

    private static int Alive(List<WeakReference> all)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return all.Count(r => r.IsAlive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Old_links_are_let_go_after_each_change(bool followed)
    {
        var users = Page("/users", "users");
        var settings = Route("/settings", () => Div(Routes()), children: () => isAdmin.Value ? [users] : []);
        App.Mount(new Lambda(() => Div(Routes(Page("/a"), settings))), "#app");
        var seen = false;
        using var effect = followed ? new Effect(() => seen = router.HasRoute("users")) : null;
        for (var i = 1; i <= Changes; i++)
        {
            isAdmin.Value = i % 2 == 1;
            Assert.Equal(isAdmin.Value, router.HasRoute("users"));
            Assert.True(!followed || seen == isAdmin.Value);
            Note();
        }

        // The one in use, and the one that told the follower of the last change.
        Assert.InRange(Alive(links), 1, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merged_links_are_let_go(bool followed)
    {
        var rows = new Signal<int>(0);
        var a = Page("/a", "a");
        App.Mount(new Lambda(() => Div(Each(() => Enumerable.Range(0, rows.Value).ToArray(), i => i, _ =>
        {
            if (followed)
            {
                _ = new Effect(() => router.HasRoute("a"));
            }

            return Div(Routes(() => isAdmin.Value ? [] : [a]));
        }))), "#app");
        for (var i = 1; i <= Changes; i++)
        {
            rows.Value = i;
            router.HasRoute("a");
            Note();
        }

        rows.Value = 1;                     // the followers in the other rows go
        router.HasRoute("a");
        Assert.InRange(Alive(links), 0, 2);
    }

    // As in a server render, whose router goes after each request while the signal belongs to the app.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UseRouter(List<WeakReference> routers, Route a, Route admin)
    {
        var one = Router.Install(new MemoryHistory("/a"));
        Mount(() => isAdmin.Value ? [a, admin] : [a]);
        Assert.False(one.HasRoute("admin"));
        routers.Add(new WeakReference(one));
        App.Unmount();
        Router.Reset();
    }

    [Fact]
    public void Routers_that_shared_a_signal_are_let_go()
    {
        var routers = new List<WeakReference>();
        var a = Page("/a");
        var admin = Page("/admin", "admin");
        for (var i = 0; i < 50; i++)
        {
            UseRouter(routers, a, admin);
        }

        // The last one may still be held by what the next mount replaces.
        Assert.InRange(Alive(routers), 0, 1);
        isAdmin.Value = true;
    }

    [Fact]
    public async Task A_navigation_whose_page_left_the_table_goes_on_after_the_update()
    {
        var during = "";
        var never = new TaskCompletionSource<bool>();
        var a = Route("/a", () =>
        {
            Lifecycle.OnCleanup(() => during = router.Path.Peek());    // runs after the guard is let go
            router.BeforeLeave(_ => new ValueTask<bool>(never.Task));
            return P("A");
        });
        var b = Page("/b");
        Mount(() => isAdmin.Value ? [b] : [a, b]);

        var done = router.NavigateAsync("/b");
        isAdmin.Value = true;

        Assert.Equal("/a", during);
        Assert.True(await done);
        Assert.Equal("/b", router.Path.Value);
    }
}
