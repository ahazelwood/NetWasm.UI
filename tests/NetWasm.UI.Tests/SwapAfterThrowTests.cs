using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// What replaces content whose cleanup throws (an <see cref="App.OnError"/> that rethrows): the new content is shown all
/// the same, the old one is let go of, and the error is thrown after that.
/// </summary>
public class SwapAfterThrowTests : RendererTest
{
    public SwapAfterThrowTests() => App.OnError = ex => throw ex;

    public override void Dispose()
    {
        App.OnError = null;
        LazyLoading.Loader = null;
        NetWasmApplication.ForgetRunning();
        Router.Reset();
        base.Dispose();
    }

    private static Node Leaving(string text)
    {
        OnCleanup(() => throw new InvalidOperationException("cleanup of " + text));
        return P(text);
    }

    // The error ends the update before its ops are sent; the next update would send them.
    private static void Throws(string message, Action action)
    {
        Assert.Equal(message, Assert.Throws<InvalidOperationException>(action).Message);
        Renderer.Flush();
    }

    [Fact]
    public void When_shows_the_other_branch_and_keeps_toggling()
    {
        var on = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => on.Value, () => Leaving("yes"), () => P("no")))), "#app");

        Throws("cleanup of yes", () => on.Value = false);
        Assert.Equal("<div><p>no</p><!----></div>", Dom.Html);

        on.Value = true;
        Assert.Equal("<div><p>yes</p><!----></div>", Dom.Html);

        Throws("cleanup of yes", () => on.Value = false);
        Assert.Equal("<div><p>no</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void When_without_a_fallback_still_throws_the_error()
    {
        var on = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => on.Value, () => Leaving("yes")))), "#app");

        Throws("cleanup of yes", () => on.Value = false);
        Assert.Equal("<div><!----></div>", Dom.Html);

        on.Value = true;
        Assert.Equal("<div><p>yes</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void When_disposes_a_branch_that_failed_to_build_at_the_next_change()
    {
        var on = new Signal<bool>(false);
        var count = new Signal<int>(0);
        var runs = 0;
        App.Mount(
            new Lambda(() => Div(When(() => on.Value, () =>
            {
                _ = new Effect(() => { _ = count.Value; runs++; });
                throw new InvalidOperationException("build");
            }, () => P("no")))),
            "#app");

        Throws("build", () => on.Value = true);
        on.Value = false;

        Assert.Equal("<div><p>no</p><!----></div>", Dom.Html);
        count.Value = 1;
        Assert.Equal(1, runs);
    }

    [Fact]
    public void A_dynamic_component_is_replaced()
    {
        Func<Component> a = () => new Lambda(() => Leaving("a"));
        Func<Component> b = () => new Lambda(() => P("b"));
        var shown = new Signal<Func<Component>?>(a);
        App.Mount(new Lambda(() => Div(DynamicComponent(() => shown.Value))), "#app");

        Throws("cleanup of a", () => shown.Value = b);
        Assert.Equal("<div><p>b</p><!----></div>", Dom.Html);

        shown.Value = a;
        Throws("cleanup of a", () => shown.Value = null);
        Assert.Equal("<div><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_dynamic_component_that_fails_to_build_reports_that_error_not_its_cleanups()
    {
        var shown = new Signal<Func<Component>?>(null);
        App.Mount(new Lambda(() => Div(DynamicComponent(() => shown.Value))), "#app");

        Throws("build", () => shown.Value = () => new Lambda(() =>
        {
            Leaving("half");
            throw new InvalidOperationException("build");
        }));
    }

    [Fact]
    public void An_error_boundary_shows_its_fallback()
    {
        var fail = new Signal<bool>(false);
        BoundaryError? caught = null;
        App.Mount(
            new Lambda(() => Div(ErrorBoundary(
                () => { Leaving("content"); return P(Text(() => fail.Value ? throw new InvalidOperationException("bad") : "ok")); },
                e => { caught = e; return P("fallback: " + e.Message); }))),
            "#app");

        Throws("cleanup of content", () => fail.Value = true);
        Assert.Equal("<div><p>fallback: bad</p><!----></div>", Dom.Html);

        fail.Value = false;
        caught!.Reset();
        Assert.Equal("<div><p>ok</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void An_error_boundary_whose_content_fails_to_build_again_shows_its_fallback()
    {
        var fail = new Signal<bool>(false);
        BoundaryError? caught = null;
        App.Mount(
            new Lambda(() => Div(ErrorBoundary(
                () =>
                {
                    if (fail.Peek())
                    {
                        Leaving("half");
                        throw new InvalidOperationException("build");
                    }

                    return P(Text(() => fail.Value ? throw new InvalidOperationException("bad") : "ok"));
                },
                e => { caught = e; return P("fallback: " + e.Message); }))),
            "#app");
        fail.Value = true;
        Assert.Equal("<div><p>fallback: bad</p><!----></div>", Dom.Html);

        Throws("cleanup of half", () => caught!.Reset());
        Assert.Equal("<div><p>fallback: build</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_cleanup_that_resets_the_boundary_while_its_content_fails_to_build_changes_nothing()
    {
        var fail = new Signal<bool>(false);
        var builds = 0;
        BoundaryError? caught = null;
        App.Mount(
            new Lambda(() => Div(ErrorBoundary(
                () =>
                {
                    builds++;
                    if (fail.Peek())
                    {
                        OnCleanup(() => caught!.Reset());
                        throw new InvalidOperationException("build");
                    }

                    return P(Text(() => fail.Value ? throw new InvalidOperationException("bad") : "ok"));
                },
                e => { caught = e; return P("fallback: " + e.Message); }))),
            "#app");
        fail.Value = true;

        caught!.Reset();

        Assert.Equal("<div><p>fallback: build</p><!----></div>", Dom.Html);
        Assert.Equal(2, builds);
    }

    [Fact]
    public void Content_that_reports_an_error_while_building_is_let_go_of_before_the_fallback_is_built()
    {
        var fail = new Signal<bool>(false);
        var report = false;
        var failFallback = false;
        BoundaryError? caught = null;
        App.Mount(
            new Lambda(() => Div(ErrorBoundary(
                () =>
                {
                    if (report)
                    {
                        // Goes to the boundary as a report; the content itself builds.
                        new Effect(() => OnCleanup(() => throw new InvalidOperationException("reported"))).Dispose();
                    }

                    return P(Text(() => fail.Value ? throw new InvalidOperationException("bad") : "ok"));
                },
                e =>
                {
                    caught = e;
                    if (failFallback)
                    {
                        failFallback = false;
                        throw new InvalidOperationException("fallback");
                    }

                    return P("fallback: " + e.Message);
                }))),
            "#app");
        fail.Value = true;
        fail.Value = false;
        report = true;
        failFallback = true;

        Throws("fallback", () => caught!.Reset());
        // The report queued another run, which the error above left waiting.
        Scheduler.Flush();

        Assert.Equal("<div><p>fallback: reported</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void The_next_route_is_shown()
    {
        var router = Router.Install(new MemoryHistory("/"));
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => Leaving("home")), Route("/b", () => P("b"))))), "#app");

        Throws("cleanup of home", () => router.Navigate("/b"));
        Assert.Contains("<p>b</p>", Dom.Html);
        Assert.DoesNotContain("home", Dom.Html);

        router.Navigate("/");
        Assert.Contains("<p>home</p>", Dom.Html);
        Assert.DoesNotContain("<p>b</p>", Dom.Html);
    }

    [Fact]
    public void A_route_that_failed_to_build_is_disposed_when_the_next_one_is_shown()
    {
        var router = Router.Install(new MemoryHistory("/"));
        var count = new Signal<int>(0);
        var runs = 0;
        Node Bad()
        {
            _ = new Effect(() => { _ = count.Value; runs++; });
            throw new InvalidOperationException("build");
        }

        App.Mount(new Lambda(() => Div(Routes(Route("/", () => P("home")), Route("/bad", Bad)))), "#app");
        Throws("build", () => router.Navigate("/bad"));

        router.Navigate("/");
        Assert.Contains("<p>home</p>", Dom.Html);
        count.Value = 1;
        Assert.Equal(1, runs);
    }

    [Fact]
    public void Suspense_shows_its_content()
    {
        var load = new TaskCompletionSource<string>();
        App.Mount(
            new Lambda(() => Div(Suspense(
                () => { var r = Resource.Create(_ => load.Task); return P(Text(() => r.Latest ?? "")); },
                () => Leaving("wait")))),
            "#app");
        var seen = new List<string>();
        App.OnError = ex => { seen.Add(ex.Message); throw ex; };

        try { load.SetResult("data"); } catch (InvalidOperationException) { }
        Renderer.Flush();

        Assert.Contains("cleanup of wait", seen);
        Assert.Equal("<div><p>data</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_lazy_view_shows_its_content()
    {
        var load = new TaskCompletionSource();
        LazyLoading.Loader = _ => load.Task;
        App.Mount(new Lambda(() => Div(Lazy("swap", () => P("piece")).Fallback(() => Leaving("wait")))), "#app");
        Assert.Equal("<div><p>wait</p><!----></div>", Dom.Html);

        load.SetResult();
        Renderer.Flush();

        Assert.Equal("<div><p>piece</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void Slot_fallback_content_that_unmounts_the_app_and_throws_reports_its_own_error()
    {
        var filled = new Signal<bool>(true);
        App.Mount(
            new Lambda(() => Div(TemplateRuntime.RenderOr(new Slot(() => When(() => filled.Value, () => P("given"))), () =>
            {
                App.Unmount();
                throw new InvalidOperationException("fallback");
            }))),
            "#app");

        Throws("fallback", () => filled.Value = false);
    }

    [Fact]
    public void Suspense_stops_waiting_for_a_resource_the_app_disposes_whose_source_cleanup_throws()
    {
        var token = CancellationToken.None;
        Resource<string>? resource = null;
        App.Mount(
            new Lambda(() => Div(Suspense(
                () =>
                {
                    resource = Resource.Create(
                        () =>
                        {
                            OnCleanup(() => throw new InvalidOperationException("source"));
                            return "key";
                        },
                        (string _, CancellationToken ct) =>
                        {
                            token = ct;
                            return new TaskCompletionSource<string>().Task;
                        });
                    return P("content");
                },
                () => Span("wait")))),
            "#app");
        Assert.Contains("wait", Dom.Html);

        Throws("source", () => resource!.Dispose());

        Assert.True(token.IsCancellationRequested);
        Assert.Equal("<div><p>content</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void Slot_fallback_content_can_be_shown_again()
    {
        var filled = new Signal<bool>(false);
        App.Mount(
            new Lambda(() => Div(TemplateRuntime.RenderOr(new Slot(() => When(() => filled.Value, () => P("given"))), () => Leaving("default")))),
            "#app");
        Assert.Contains("default", Dom.Html);

        Throws("cleanup of default", () => filled.Value = true);
        Assert.Contains("given", Dom.Html);
        Assert.DoesNotContain("default", Dom.Html);

        filled.Value = false;
        Assert.Contains("default", Dom.Html);
        Assert.DoesNotContain("given", Dom.Html);
    }

    [Fact]
    public void A_component_whose_cleanup_threw_builds_again()
    {
        var builds = 0;
        var component = new Lambda(() => { builds++; return Leaving("x"); });
        component.Render();

        Assert.Throws<InvalidOperationException>(component.Dispose);
        component.Render();

        Assert.Equal(2, builds);
    }

    [Fact]
    public void A_cleanup_can_still_read_the_root_of_its_component()
    {
        Node? seen = null;
        Lambda component = null!;
        component = new Lambda(() =>
        {
            OnCleanup(() => seen = component.Root);
            return P("x");
        });
        var root = component.Render();

        component.Dispose();

        Assert.Same(root, seen);
    }

    [Fact]
    public void Unmounting_goes_on_to_the_other_roots_and_throws_the_first_error()
    {
        var on = new Signal<int>(0);
        var runs = 0;
        App.Mount(new Lambda(() =>
        {
            _ = new Effect(() => { _ = on.Value; runs++; });
            return P("a");
        }), "#app");
        App.Mount(new Lambda(() => Leaving("b")), "#app");
        App.Mount(new Lambda(() => Leaving("c")), "#app");

        // Roots go in reverse order.
        Throws("cleanup of c", App.Unmount);
        Assert.Equal("", Dom.Html);

        on.Value = 1;
        Assert.Equal(1, runs);
    }

    [Fact]
    public void An_app_whose_stop_callback_throws_runs_the_others_and_frees_the_instance()
    {
        var log = new List<string>();
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStop(() => log.Add("one"))
            .OnStop(() => { log.Add("two"); throw new InvalidOperationException("two"); })
            .OnStop(() => { log.Add("three"); throw new InvalidOperationException("three"); })
            .OnStart(() => OnCleanup(() => { log.Add("scope"); throw new InvalidOperationException("scope"); }))
            .Build();
        app.Mount(new Lambda(() => P("a")));

        var error = Assert.Throws<InvalidOperationException>(app.Stop);

        Assert.Equal(4, log.Count);
        Assert.Equal("scope", log[^1]);
        Assert.Equal(log.First(l => l is "two" or "three"), error.Message);
        Assert.False(app.IsRunning);
        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]     // no OnError: the error comes out of the unmount's own update
    public void Stopping_throws_the_error_of_a_root_before_one_of_a_stop_callback(bool handler)
    {
        var seen = new List<string>();
        App.OnError = handler ? ex => { seen.Add(ex.Message); throw ex; } : null;
        var stopped = false;
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStop(() => { stopped = true; throw new InvalidOperationException("stop"); })
            .Build();
        app.Mount(new Lambda(() => Leaving("root")));

        Throws("cleanup of root", app.Stop);

        Assert.True(stopped);
        Assert.False(app.IsRunning);
        Assert.Equal(handler, seen.Contains("cleanup of root"));
        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    private sealed class ThrowsOnDispose(string message) : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(message);
    }

    [Theory]
    [InlineData("singleton", false)]
    [InlineData("start cleanup", false)]
    [InlineData("singleton", true)]
    [InlineData("start cleanup", true)]
    public void Stopping_throws_the_error_of_an_app_service_or_start_cleanup_and_not_the_next_app(string message, bool handler)
    {
        var seen = new List<string>();
        App.OnError = handler ? ex => seen.Add(ex.Message) : null;
        var builder = new NetWasmAppBuilder("http://localhost/");
        if (message == "singleton")
        {
            builder.Services.AddSingleton(() => new ThrowsOnDispose(message));
            builder.OnStart(() => Inject<ThrowsOnDispose>());
        }
        else
        {
            builder.OnStart(() => OnCleanup(() => throw new InvalidOperationException(message)));
        }

        var app = builder.Build().Mount(new Lambda(() => P("a")));

        // A handler that returns has dealt with it.
        Assert.Equal(handler ? null : message, Record.Exception(app.Stop)?.Message);

        Assert.Equal(handler ? [message] : [], seen);
        Assert.False(app.IsRunning);
        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    [Fact]
    public void Stopping_throws_the_error_of_a_stop_callback_before_one_of_a_start_cleanup()
    {
        App.OnError = null;
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStart(() => OnCleanup(() => throw new InvalidOperationException("start cleanup")))
            .OnStop(() => throw new InvalidOperationException("stop"))
            .Build()
            .Mount(new Lambda(() => P("a")));

        Throws("stop", app.Stop);

        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    [Fact]
    public void An_app_stopped_inside_an_update_leaves_the_error_to_that_update()
    {
        App.OnError = null;
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStart(() => OnCleanup(() => throw new InvalidOperationException("start cleanup")))
            .Build()
            .Mount(new Lambda(() => P("a")));
        Exception? stop = null;

        Throws("start cleanup", () => Scheduler.Batch(() => stop = Record.Exception(app.Stop)));

        Assert.Null(stop);
        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    [Fact]
    public void A_failed_start_does_not_leave_a_cleanup_error_to_the_next_app()
    {
        App.OnError = null;
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStart(() =>
            {
                OnCleanup(() => throw new InvalidOperationException("start cleanup"));
                throw new InvalidOperationException("start");
            })
            .Build();

        Throws("start", () => app.Mount(new Lambda(() => P("a"))));

        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    [Fact]
    public void A_start_that_fails_inside_an_update_keeps_an_error_that_update_has_to_throw()
    {
        App.OnError = null;
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStart(() => throw new InvalidOperationException("start"))
            .Build();

        Throws("earlier", () => Scheduler.Batch(() =>
        {
            ErrorHandling.Report(new InvalidOperationException("earlier"), null);
            Assert.Equal("start", Record.Exception(() => app.Mount(new Lambda(() => P("a"))))?.Message);
        }));
    }

    [Fact]
    public void A_failed_start_throws_its_own_error_when_stopping_throws_too()
    {
        var app = new NetWasmAppBuilder("http://localhost/")
            .OnStart(() => throw new InvalidOperationException("start"))
            .OnStop(() => throw new InvalidOperationException("stop"))
            .Build();

        Assert.Equal("start", Assert.Throws<InvalidOperationException>(() => app.Mount(new Lambda(() => P("a")))).Message);
        new NetWasmAppBuilder("http://localhost/").Build().Mount(new Lambda(() => P("b"))).Stop();
    }

    [Fact]
    public void Suspense_stops_waiting_for_a_resource_whose_cancellation_throws()
    {
        var on = new Signal<bool>(true);
        App.Mount(
            new Lambda(() => Div(Suspense(
                () => Section(When(() => on.Value, () =>
                {
                    var r = Resource.Create(ct =>
                    {
                        ct.Register(() => throw new InvalidOperationException("cancel"));
                        return new TaskCompletionSource<string>().Task;
                    });
                    return P(Text(() => r.Latest ?? ""));
                }, () => P("without"))),
                () => Span("wait")))),
            "#app");
        Assert.Contains("wait", Dom.Html);
        App.OnError = _ => { };

        on.Value = false;

        Assert.DoesNotContain("wait", Dom.Html);
        Assert.Contains("<p>without</p>", Dom.Html);
    }
}
