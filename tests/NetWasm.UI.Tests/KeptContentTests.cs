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
        Assert.Equal(["t2 off", "t2 stopped"], log);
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
