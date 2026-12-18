using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class RouterGuardTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterGuardTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private static ValueTask<bool> Allow(bool allowed) => new(allowed);

    private Node Shell() =>
        Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home")),
            Route("/todos", () => H1("Todos")),
            Route("/todos/{id}", p => H1("Todo " + p.Get("id")))));

    private int Position => ((IBrowserHistory)history).Position;

    [Fact]
    public void Refused_navigation_keeps_the_page_and_the_history()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.BeforeNavigate(_ => Allow(false));

        router.Navigate("/todos");

        Assert.Equal("/", history.Path);
        Assert.Equal("/", router.Path.Value);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public void Guard_sees_from_to_and_kind_and_allowing_navigates()
    {
        App.Mount(new Lambda(Shell), "#app");
        var seen = new List<string>();
        router.BeforeNavigate(nav =>
        {
            seen.Add($"{nav.Kind} {nav.From} -> {nav.To}");
            return Allow(true);
        });

        router.Navigate("/todos");
        router.Navigate("/todos/3?x=1", replace: true);

        Assert.Equal(["Push / -> /todos", "Replace /todos -> /todos/3?x=1"], seen);
        Assert.Equal("/todos/3?x=1", history.Path);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Todo 3</h1>", Dom.Html);
    }

    [Fact]
    public void Guards_run_in_order_and_the_first_refusal_stops_the_rest()
    {
        App.Mount(new Lambda(Shell), "#app");
        var ran = new List<int>();
        router.BeforeNavigate(_ => { ran.Add(1); return Allow(true); });
        router.BeforeNavigate(_ => { ran.Add(2); return Allow(false); });
        router.BeforeNavigate(_ => { ran.Add(3); return Allow(true); });

        router.Navigate("/todos");

        Assert.Equal([1, 2], ran);
        Assert.Equal("/", router.Path.Value);
    }

    [Fact]
    public void A_link_click_goes_through_the_guards()
    {
        App.Mount(new Lambda(() => Div(Link("/todos", "Todos"), Shell())), "#app");
        var refuse = true;
        router.BeforeNavigate(_ => Allow(!refuse));

        Fire(Dom.Query("a")!, new DomEvent("click"));
        Assert.Equal("/", history.Path);

        refuse = false;
        Fire(Dom.Query("a")!, new DomEvent("click"));
        Assert.Equal("/todos", history.Path);
        Assert.Contains("<h1>Todos</h1>", Dom.Html);
    }

    [Fact]
    public void Async_guard_delays_the_navigation_until_it_answers()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(_ => new ValueTask<bool>(answer.Task));

        router.Navigate("/todos");
        Assert.Equal("/", history.Path);
        Assert.Contains("<h1>Home</h1>", Dom.Html);

        var before = Dom.BatchCount;
        answer.SetResult(true);

        Assert.Equal("/todos", history.Path);
        Assert.Contains("<h1>Todos</h1>", Dom.Html);
        Assert.Equal(before + 1, Dom.BatchCount);
    }

    [Fact]
    public void Async_refusal_stays()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(_ => new ValueTask<bool>(answer.Task));

        router.Navigate("/todos");
        answer.SetResult(false);

        Assert.Equal("/", history.Path);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public void A_newer_navigation_cancels_a_waiting_one()
    {
        App.Mount(new Lambda(Shell), "#app");
        var calls = new List<(string To, TaskCompletionSource<bool> Answer, CancellationToken Token)>();
        router.BeforeNavigate(nav =>
        {
            var answer = new TaskCompletionSource<bool>();
            calls.Add((nav.To, answer, nav.CancellationToken));
            return new ValueTask<bool>(answer.Task);
        });

        router.Navigate("/todos");
        router.Navigate("/todos/2");

        Assert.True(calls[0].Token.IsCancellationRequested);
        calls[0].Answer.SetResult(true);
        Assert.Equal("/", history.Path);

        calls[1].Answer.SetResult(true);
        Assert.Equal("/todos/2", history.Path);
        Assert.Contains("<h1>Todo 2</h1>", Dom.Html);
    }

    [Fact]
    public void Navigating_to_the_current_page_cancels_a_waiting_navigation()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        CancellationToken token = default;
        router.BeforeNavigate(nav =>
        {
            token = nav.CancellationToken;
            return new ValueTask<bool>(answer.Task);
        });

        router.Navigate("/todos");
        router.Navigate("/");
        answer.SetResult(true);

        Assert.True(token.IsCancellationRequested);
        Assert.Equal("/", history.Path);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public void Refused_back_steps_forward_again_and_keeps_the_history()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        router.Navigate("/todos/1");
        var refuse = true;
        var kinds = new List<NavigationKind>();
        router.BeforeNavigate(nav =>
        {
            kinds.Add(nav.Kind);
            return Allow(!refuse);
        });

        history.Back();

        Assert.Equal([NavigationKind.Traverse], kinds);   // putting the URL back doesn't run the guards again
        Assert.Equal("/todos/1", history.Path);
        Assert.Equal(2, Position);
        Assert.Contains("<h1>Todo 1</h1>", Dom.Html);

        refuse = false;
        history.Back();
        Assert.Equal("/todos", router.Path.Value);
        Assert.Contains("<h1>Todos</h1>", Dom.Html);

        history.Back();
        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, Position);
    }

    [Fact]
    public void Refused_forward_steps_back_again()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        history.Back();
        router.BeforeNavigate(_ => Allow(false));

        history.Forward();

        Assert.Equal("/", history.Path);
        Assert.Equal(0, Position);
        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public void Async_refusal_of_back_steps_forward_again()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(_ => new ValueTask<bool>(answer.Task));

        history.Back();
        Assert.Equal("/", history.Path);                       // the browser has moved...
        Assert.Contains("<h1>Todos</h1>", Dom.Html);           // ...but the page waits for the guard

        answer.SetResult(false);

        Assert.Equal("/todos", history.Path);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Todos</h1>", Dom.Html);
    }

    [Fact]
    public void A_history_without_positions_gets_the_old_url_back_by_replacing()
    {
        Router.Reset();
        var plain = new PlainHistory("/todos");
        var r = Router.Install(plain);
        App.Mount(new Lambda(Shell), "#app");
        r.BeforeNavigate(_ => Allow(false));

        plain.Pop("/");

        Assert.Equal(["replace /todos"], plain.Calls);
        Assert.Equal("/todos", r.Path.Value);
        Assert.Contains("<h1>Todos</h1>", Dom.Html);
    }

    [Fact]
    public void Leave_guard_runs_only_when_the_page_is_disposed()
    {
        var asked = new List<string>();
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/todos/{id}", p =>
            {
                router.BeforeLeave(nav =>
                {
                    asked.Add(p.Get("id") + " -> " + nav.To);
                    return Allow(true);
                });
                return H1("Todo " + p.Get("id"));
            })))), "#app");

        router.Navigate("/todos/1");
        router.Navigate("/todos/1#notes");      // same match: the page stays
        router.Navigate("/todos/2");            // new parameter: the page is rebuilt
        router.Navigate("/");

        Assert.Equal(["1 -> /todos/2", "2 -> /"], asked);
    }

    [Fact]
    public void Leave_guard_can_refuse()
    {
        var dirty = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () =>
            {
                router.BeforeLeave(_ => Allow(!dirty.Peek()));
                return H1("Editor");
            }),
            Route("/todos", () => H1("Todos"))))), "#app");

        router.Navigate("/todos");
        Assert.Contains("<h1>Editor</h1>", Dom.Html);

        dirty.Value = false;
        router.Navigate("/todos");
        Assert.Contains("<h1>Todos</h1>", Dom.Html);
    }

    [Fact]
    public void Layout_guard_skips_child_navigation_and_child_guard_runs_first()
    {
        var asked = new List<string>();
        Node Settings()
        {
            router.BeforeLeave(_ => { asked.Add("layout"); return Allow(true); });
            return Section(Routes(
                Route("/", () => P("Overview")),
                Route("/profile", () =>
                {
                    router.BeforeLeave(_ => { asked.Add("profile"); return Allow(true); });
                    return P("Profile");
                })));
        }

        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/settings/*", Settings)))), "#app");

        router.Navigate("/settings");
        router.Navigate("/settings/profile");
        Assert.Empty(asked);

        router.Navigate("/settings/profile?tab=2");   // a query change keeps the page
        Assert.Empty(asked);

        router.Navigate("/settings");
        Assert.Equal(["profile"], asked);

        router.Navigate("/settings/profile");
        asked.Clear();
        router.Navigate("/");
        Assert.Equal(["profile", "layout"], asked);
    }

    [Fact]
    public void Leave_guards_run_before_app_wide_guards()
    {
        var order = new List<string>();
        router.BeforeNavigate(_ => { order.Add("app"); return Allow(true); });
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () =>
            {
                router.BeforeLeave(_ => { order.Add("page"); return Allow(true); });
                return H1("Home");
            }),
            Route("/todos", () => H1("Todos"))))), "#app");

        router.Navigate("/todos");

        Assert.Equal(["page", "app"], order);
    }

    [Fact]
    public void Leave_guard_goes_with_its_page()
    {
        var asked = 0;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () =>
            {
                router.BeforeLeave(_ => { asked++; return Allow(true); });
                return H1("Home");
            }),
            Route("/todos", () => H1("Todos")),
            Route("/todos/{id}", p => H1("Todo " + p.Get("id")))))), "#app");

        router.Navigate("/todos");
        router.Navigate("/todos/1");

        Assert.Equal(1, asked);
    }

    [Fact]
    public void Guards_are_removed_with_their_component_or_when_disposed()
    {
        var show = new Signal<bool>(true);
        var asked = new List<string>();
        App.Mount(new Lambda(() => Div(
            new Show(() => show.Value, () => new Lambda(() =>
            {
                router.BeforeNavigate(_ => { asked.Add("component"); return Allow(true); });
                return P("guarded");
            }).Render()),
            Shell())), "#app");
        var registration = router.BeforeNavigate(_ => { asked.Add("disposable"); return Allow(true); });

        router.Navigate("/todos");
        show.Value = false;
        registration.Dispose();
        router.Navigate("/");

        Assert.Equal(["component", "disposable"], asked);
    }

    [Fact]
    public void BeforeLeave_outside_a_page_throws()
    {
        Assert.Throws<InvalidOperationException>(() => router.BeforeLeave(_ => Allow(true)));
    }

    [Fact]
    public void A_throwing_guard_cancels_the_navigation_and_the_next_one_works()
    {
        App.Mount(new Lambda(Shell), "#app");
        var fail = true;
        router.BeforeNavigate(_ => fail ? throw new InvalidOperationException("boom") : Allow(true));

        Assert.Throws<InvalidOperationException>(() => router.Navigate("/todos"));
        Assert.Equal("/", history.Path);

        fail = false;
        router.Navigate("/todos");
        Assert.Equal("/todos", history.Path);
    }

    [Fact]
    public void Without_guards_navigation_is_unchanged()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        router.Navigate("/todos");
        history.Back();

        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, Position);
    }

    [Fact]
    public void Redirect_drops_the_navigation_and_goes_elsewhere()
    {
        App.Mount(new Lambda(Shell), "#app");
        var ran = new List<string>();
        router.BeforeNavigate(nav =>
        {
            ran.Add("first " + nav.To);
            if (nav.To == "/todos/9")
            {
                nav.Redirect("/todos");
            }

            return Allow(true);
        });
        router.BeforeNavigate(nav => { ran.Add("second " + nav.To); return Allow(true); });

        router.Navigate("/todos/9");

        Assert.Equal(["first /todos/9", "first /todos", "second /todos"], ran);
        Assert.Equal("/todos", history.Path);
        Assert.Equal(1, Position);   // a push redirects with a push
        Assert.Contains("<h1>Todos</h1>", Dom.Html);
    }

    [Fact]
    public void Redirect_after_an_async_guard()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answer = new TaskCompletionSource<bool>();
        NavigationRequest? waiting = null;
        router.BeforeNavigate(nav =>
        {
            if (nav.To != "/todos/1")
            {
                return Allow(true);
            }

            waiting = nav;
            return new ValueTask<bool>(answer.Task);
        });

        router.Navigate("/todos/1", replace: true);
        waiting!.Redirect("/todos");
        answer.SetResult(true);

        Assert.Equal("/todos", history.Path);
        Assert.Equal(0, Position);   // a replace redirects with a replace
    }

    [Fact]
    public void Redirect_of_a_traverse_replaces_the_entry_it_went_to()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        router.Navigate("/todos/1");
        router.BeforeNavigate(nav =>
        {
            if (nav.Kind == NavigationKind.Traverse)
            {
                nav.Redirect("/todos/2");
            }

            return Allow(true);
        });

        history.Back();

        Assert.Equal("/todos/2", history.Path);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Todo 2</h1>", Dom.Html);
        history.Forward();
        Assert.Equal("/todos/2", router.Path.Value);   // forward still leads to /todos/1, which redirects again
    }

    [Fact]
    public void Redirect_of_a_traverse_to_where_it_came_from_steps_back()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        router.BeforeNavigate(nav =>
        {
            nav.Redirect(nav.From);
            return Allow(true);
        });

        history.Back();

        Assert.Equal("/todos", history.Path);
        Assert.Equal(1, Position);
    }

    [Fact]
    public async Task NavigateAsync_reports_the_outcome()
    {
        App.Mount(new Lambda(Shell), "#app");
        Assert.True(await router.NavigateAsync("/todos"));       // no guards
        Assert.True(await router.NavigateAsync("/todos"));       // already there

        var refuse = true;
        router.BeforeNavigate(nav =>
        {
            if (nav.To == "/redirected")
            {
                nav.Redirect("/");
            }

            return Allow(!refuse);
        });
        Assert.False(await router.NavigateAsync("/todos/1"));
        refuse = false;
        Assert.True(await router.NavigateAsync("/todos/1", replace: true));
        Assert.False(await router.NavigateAsync("/redirected"));
        Assert.Equal("/", router.Path.Value);
    }

    [Fact]
    public async Task NavigateAsync_waits_for_async_guards_and_is_false_when_superseded()
    {
        App.Mount(new Lambda(Shell), "#app");
        var answers = new List<TaskCompletionSource<bool>>();
        router.BeforeNavigate(_ =>
        {
            var answer = new TaskCompletionSource<bool>();
            answers.Add(answer);
            return new ValueTask<bool>(answer.Task);
        });

        var first = router.NavigateAsync("/todos");
        var second = router.NavigateAsync("/todos/2");
        Assert.True(first.IsCompleted);
        Assert.False(await first);
        Assert.False(second.IsCompleted);

        answers[1].SetResult(true);
        Assert.True(second.IsCompleted);
        Assert.True(await second);

        var third = router.NavigateAsync("/");
        answers[2].SetException(new InvalidOperationException("boom"));
        Assert.True(third.IsCompleted);
        Assert.False(await third);
        Assert.Equal("/todos/2", router.Path.Value);
    }

    internal sealed class PlainHistory : IHistory
    {
        private readonly List<Action<string>> changed = new();

        public PlainHistory(string path) => Path = path;

        public string Path { get; private set; }

        public List<string> Calls { get; } = new();

        /// <summary>Makes <see cref="Navigate"/> throw, as a broken custom history might.</summary>
        public bool ThrowOnNavigate { get; init; }

        public event Action<string>? Changed
        {
            add => changed.Add(value!);
            remove => changed.Remove(value!);
        }

        public void Navigate(string path, bool replace)
        {
            if (ThrowOnNavigate)
            {
                throw new InvalidOperationException("history failed");
            }

            Calls.Add((replace ? "replace " : "push ") + path);
            Path = path;
        }

        public void Pop(string path)
        {
            Path = path;
            foreach (var handler in changed.ToArray())
            {
                handler(path);
            }
        }
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
