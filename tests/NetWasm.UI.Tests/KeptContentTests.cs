using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Content kept outside the router (Html.KeepAlive and the KeepAlive tag): tabs, the steps of a wizard.</summary>
public class KeptContentTests : RendererTest
{
    private readonly MemoryHistory history = new("/inbox");
    private readonly Router router;
    private readonly List<string> log = new();
    private readonly Signal<int> tick = new(0);

    public KeptContentTests() => router = Router.Install(history);

    public override void Dispose()
    {
        App.OnError = null;
        Router.Reset();
        base.Dispose();
    }

    private void Mount(params Route[] routes) => App.Mount(new Lambda(() => Div(Routes(() => P("404"), routes))), "#app");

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
    public void KeepAlive_keeps_the_content_of_each_key()
    {
        var tab = new Signal<string>("a");
        App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => { Logged(name); return P(Text(() => name + tick.Value)); }, max: 1))), "#app");
        tab.Value = "b";
        tick.Value = 1;
        Assert.Contains("b1", Dom.Html);
        Assert.DoesNotContain("a0", Dom.Html);
        tab.Value = "a";
        Assert.Contains("a1", Dom.Html);
        Assert.Single(log, "a built");
        Assert.DoesNotContain("a gone", log);

        tab.Value = "c";
        tab.Value = "d";
        Assert.Contains("a gone", log);
        Assert.Equal(["hide True", "hide True", "show False"], Dom.KeptCalls.Take(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeepAlive(() => 1, _ => P("x"), max: 0));
    }

    [Fact]
    public void KeepAlive_content_in_a_kept_page_follows_the_page()
    {
        var tab = new Signal<int>(1);
        Mount(Route("/inbox", () => Div(KeepAlive(() => tab.Value, n => Logged("t" + n)))).KeepAlive(), Other());
        tab.Value = 2;
        log.Clear();
        Go("/other");
        tab.Value = 1;
        Assert.Equal(["t2 stopped", "t2 off"], log);
        Go("/inbox");
        Assert.Contains("<p>t1</p>", Dom.Html);
        Assert.Equal("t1 on", log[^1]);
    }

    [Fact]
    public void RefreshIf_builds_the_content_of_a_key_again()
    {
        var tab = new Signal<string>("one");
        var stale = false;
        var builds = 0;
        App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => { builds++; RefreshIf(() => stale); return P(name + builds); }))), "#app");
        tab.Value = "two";
        tab.Value = "one";
        Assert.Contains("one1", Dom.Html);
        tab.Value = "two";
        stale = true;
        tab.Value = "one";
        Assert.Contains("one3", Dom.Html);
    }

    [Fact]
    public void A_key_whose_content_failed_to_build_is_built_again()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var tab = new Signal<string>("a");
        var fail = true;
        App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => name == "b" && fail ? throw new InvalidOperationException("build") : Logged(name)))), "#app");

        tab.Value = "b";
        Assert.Equal("build", Assert.Single(errors).Message);
        tab.Value = "a";
        Assert.Contains("<p>a</p>", Dom.Html);
        Assert.Single(log, "a built");

        fail = false;
        tab.Value = "b";
        Assert.Contains("<p>b</p>", Dom.Html);
    }

    [Fact]
    public void A_key_that_stays_the_same_changes_nothing()
    {
        App.Mount(new Lambda(() => Div(KeepAlive(() => tick.Value / 2, n => Logged("t" + n)))), "#app");
        tick.Value = 1;
        Assert.Equal(["t0 built", "t0 on"], log);
        tick.Value = 2;
        Assert.Contains("<p>t1</p>", Dom.Html);
    }

    [Fact]
    public void Content_that_failed_while_hidden_is_built_again_also_in_the_same_update()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var tab = new Signal<string>("a");
        Scope? first = null;
        App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => { first ??= Scope.Current; return Logged(name); }))), "#app");
        tab.Value = "b";
        Scheduler.Batch(() =>
        {
            Lifecycle.Invoke(() => throw new InvalidOperationException("timer"), first);
            tab.Value = "a";
        });

        Assert.Equal("timer", Assert.Single(errors).Message);
        Assert.Equal(2, log.Count(l => l == "a built"));
        Assert.Single(log, "a gone");
        Assert.Contains("<p>a</p>", Dom.Html);
    }

    [Fact]
    public void KeepAlive_can_be_nested()
    {
        var step = new Signal<int>(1);
        var tab = new Signal<int>(1);

        // Both parameters have the same name, as in a template whose tags give no context.
        App.Mount(new Lambda(() => Div(KeepAlive(() => step.Value, __key => Div(KeepAlive(() => tab.Value, __key => Logged("t" + __key)))))), "#app");
        step.Value = 2;
        step.Value = 1;
        tab.Value = 2;
        Assert.Equal(["t1 built", "t1 on", "t1 stopped", "t1 off", "t1 built", "t1 on", "t1 stopped", "t1 off", "t1 on", "t1 stopped", "t1 off", "t2 built", "t2 on"], log);
    }

    [Fact]
    public void Routes_in_a_tab_of_a_kept_page_count_while_both_are_shown()
    {
        var tab = new Signal<string>("one");
        Mount(Route("/set/*", () => Div(KeepAlive(() => tab.Value, name => Div(Routes(Route("/x", () => P(name), name: name)))))).KeepAlive(), Other());
        Go("/set/x");
        Assert.Equal("/set/x", router.PathFor("one"));
        tab.Value = "two";
        Assert.False(router.HasRoute("one"));
        Go("/other");
        Assert.False(router.HasRoute("two"));
        Go("/set/x");
        Assert.False(router.HasRoute("one"));
        Assert.Equal("/set/x", router.PathFor("two"));
        tab.Value = "one";
        Assert.Equal("/set/x", router.PathFor("one"));
        Assert.Contains("<p>one</p>", Dom.Html);
    }

    [Fact]
    public void RefreshIf_that_throws_builds_the_content_again_and_the_error_comes_out()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var tab = new Signal<string>("one");
        var builds = 0;
        App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => { builds++; RefreshIf(() => throw new InvalidOperationException("check")); return P(name + builds); }))), "#app");
        tab.Value = "two";
        tab.Value = "one";
        Assert.Contains("one3", Dom.Html);
        Assert.Equal("check", Assert.Single(errors).Message);
    }

    [Fact]
    public void Routes_count_outside_any_component_and_not_once_their_place_goes()
    {
        _ = KeepAlive(() => 1, _ => P("x"));     // from here on the router asks whether an outlet is shown
        _ = Div(Routes(Route("/free", () => P("free"), name: "free")));
        Assert.True(router.HasRoute("free"));

        var shown = new Signal<bool>(true);
        var whileGoing = -1;
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () =>
        {
            var node = Div(Routes(Other()));
            OnCleanup(() => whileGoing = router.ReloadTargets(RouteLevel.All).Count);
            return node;
        }))), "#app");
        Assert.Equal(2, router.ReloadTargets(RouteLevel.All).Count);
        shown.Value = false;
        Assert.Equal(1, whileGoing);
    }

    [Fact]
    public void Routes_in_a_tab_work_in_an_app_without_route_titles()
    {
        // The first route with a title sets this, and another test may have had one.
        var titles = RouteOutlet.TitleChanged;
        RouteOutlet.TitleChanged = null;
        try
        {
            var tab = new Signal<string>("one");
            App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => Div(Routes(Route("/inbox", () => P(name), name: name)))))), "#app");
            tab.Value = "two";
            tab.Value = "one";
            Assert.Contains("<p>one</p>", Dom.Html);
            Assert.True(router.HasRoute("one"));
            Assert.False(router.HasRoute("two"));
        }
        finally
        {
            RouteOutlet.TitleChanged = titles;
        }
    }

    [Fact]
    public void Routes_in_a_tab_count_only_while_the_tab_is_shown()
    {
        var tab = new Signal<string>("one");
        App.Mount(new Lambda(() => Div(KeepAlive(() => tab.Value, name => Div(Routes(Route("/inbox", () => Logged(name), name: name, title: "title " + name)))))), "#app");
        Assert.True(router.HasRoute("one"));
        Assert.Equal("title one", history.Title);
        Assert.Equal(["one"], router.Match.Value.Select(m => m.Route.Name));

        tab.Value = "two";
        Assert.False(router.HasRoute("one"));
        Assert.True(router.HasRoute("two"));
        Assert.Equal("title two", history.Title);
        Assert.Equal(["two"], router.Match.Value.Select(m => m.Route.Name));

        Go("/gone");
        Assert.DoesNotContain("one gone", log);     // its Routes waits, so it still has the page
        Go("/inbox");
        tab.Value = "one";
        Assert.Equal("title one", history.Title);
        Assert.Equal(["one"], router.Match.Value.Select(m => m.Route.Name));
        Assert.False(router.HasRoute("two"));
        Assert.Single(log, "one built");
    }

    [Fact]
    public async Task A_leave_guard_in_a_tab_asks_also_while_the_tab_is_hidden_and_keeps_waiting()
    {
        var answer = new TaskCompletionSource<bool>();
        var asked = 0;
        var tab = new Signal<string>("one");
        Mount(Route("/inbox", () => Div(KeepAlive(() => tab.Value, name =>
        {
            if (name == "one")
            {
                router.BeforeLeave(_ => { asked++; return new ValueTask<bool>(answer.Task); });
            }

            return P(name);
        }))), Other());
        var done = router.NavigateAsync("/other");
        tab.Value = "two";

        // The page is still there, and so is what the user typed in the first tab.
        Assert.False(done.IsCompleted);
        answer.SetResult(false);
        Assert.False(await done);
        Assert.Contains("two", Dom.Html);

        answer = new TaskCompletionSource<bool>();
        answer.SetResult(true);
        Assert.True(await router.NavigateAsync("/other"));
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task A_leave_guard_of_a_page_in_a_hidden_tab_asks_when_the_page_around_the_tab_is_left()
    {
        var asked = 0;
        var tab = new Signal<string>("one");
        Mount(Route("/set/*", () => Div(KeepAlive(() => tab.Value, name => Div(Routes(Route("/x", () =>
        {
            if (name == "one")
            {
                router.BeforeLeave(_ => { asked++; return new ValueTask<bool>(false); });
            }

            return P(name);
        })))))).KeepAlive(), Other());
        Go("/set/x");
        tab.Value = "two";

        Assert.False(await router.NavigateAsync("/other"));
        Assert.Equal(1, asked);
        Assert.Contains("two", Dom.Html);
    }

    private enum Step
    {
        First,
        Last,
    }

    [Fact]
    public void A_key_can_be_an_enum_or_null()
    {
        var step = new Signal<Step>(Step.First);
        var name = new Signal<string?>(null);
        App.Mount(new Lambda(() => Div(
            KeepAlive(() => step.Value, s => Logged(s == Step.First ? "first" : "last")),
            KeepAlive(() => name.Value, n => Logged(n ?? "none")))), "#app");
        step.Value = Step.Last;
        step.Value = Step.First;
        name.Value = "one";
        name.Value = null;
        Assert.Single(log, "first built");
        Assert.Single(log, "none built");
        Assert.Contains("<p>first</p>", Dom.Html);
        Assert.Contains("<p>none</p>", Dom.Html);
    }

    [Fact]
    public void RemoveKeptPages_leaves_hidden_tabs_alone()
    {
        var tab = new Signal<string>("one");
        Mount(Route("/inbox", () => Div(KeepAlive(() => tab.Value, Logged))).KeepAlive(), Other());
        tab.Value = "two";
        router.RemoveKeptPages();
        tab.Value = "one";
        Assert.Single(log, "one built");
        Assert.DoesNotContain("one gone", log);
    }

    [Fact]
    public void The_tag_keeps_the_content_of_each_key()
    {
        var host = new KeepAliveHost();
        App.Mount(host, "#app");
        var first = Dom.Query("input");
        Assert.Contains("tab one", Dom.Html);

        host.Tab.Value = "two";
        Assert.Contains("tab two", Dom.Html);
        Assert.NotSame(first, Dom.Query("input"));
        host.Tab.Value = "one";
        Assert.Same(first, Dom.Query("input"));
        Assert.Equal(3, host.Built);     // two tabs, and the content without a context

        host.Tab.Value = "two";
        host.Tab.Value = "three";
        host.Tab.Value = "one";          // max: one tab put aside
        Assert.NotSame(first, Dom.Query("input"));
    }

    [Fact]
    public void A_component_of_that_name_is_used_when_the_tag_has_no_key()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Host.nwui", "<div><KeepAlive Title=\"a\" /></div>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("KeepAlive", result.Source);
        Assert.DoesNotContain("Html.KeepAlive", result.Source);
    }
}
