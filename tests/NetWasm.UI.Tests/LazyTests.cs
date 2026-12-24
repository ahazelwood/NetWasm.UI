using System.Threading.Tasks;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// <see cref="Html.Lazy"/>, <see cref="Html.LazyPage"/> and the preload helpers. Off the browser the build never splits,
/// so most tests put a stand-in loader in place of the host's (<see cref="LazyLoading.Loader"/>): a piece loads when the
/// test says so, as it does in a split build.
/// </summary>
public class LazyTests : RendererTest
{
    private readonly Pieces pieces = new();

    public override void Dispose()
    {
        LazyLoading.Loader = null;
        App.OnError = null;
        Router.Reset();
        base.Dispose();
    }

    /// <summary>The stand-in loader: a load waits until the test resolves or fails it; a loaded piece stays loaded.</summary>
    private sealed class Pieces
    {
        private readonly HashSet<string> loaded = new();
        private readonly Dictionary<string, TaskCompletionSource> pending = new();

        public List<string> Requested { get; } = new();

        public void Install() => LazyLoading.Loader = Load;

        private Task Load(string piece)
        {
            Requested.Add(piece);
            if (loaded.Contains(piece))
            {
                return Task.CompletedTask;
            }

            if (!pending.TryGetValue(piece, out var tcs))
            {
                tcs = new TaskCompletionSource();
                pending[piece] = tcs;
            }

            return tcs.Task;
        }

        public void Resolve(string piece)
        {
            loaded.Add(piece);
            var tcs = pending[piece];
            pending.Remove(piece);
            tcs.SetResult();
        }

        public void Fail(string piece, string message)
        {
            var tcs = pending[piece];
            pending.Remove(piece);
            tcs.SetException(new InvalidOperationException(message));
        }
    }

    [Fact]
    public void Without_splitting_the_body_builds_at_once_and_the_fallback_never_does()
    {
        var fallbacks = 0;
        App.Mount(new Lambda(() => Div(Lazy("report", () => P("report")).Fallback(() =>
        {
            fallbacks++;
            return Span("wait");
        }))), "#app");

        Assert.Equal("<div><p>report</p><!----></div>", Dom.Html);
        Assert.Equal(0, fallbacks);
    }

    [Fact]
    public void Shows_the_fallback_until_the_piece_loads()
    {
        pieces.Install();
        var builds = 0;
        App.Mount(new Lambda(() => Div(Lazy("report", () =>
        {
            builds++;
            return P("report");
        }).Fallback(() => Span("wait")))), "#app");

        Assert.Equal("<div><span>wait</span><!----></div>", Dom.Html);
        Assert.Equal(0, builds);

        pieces.Resolve("report");

        Assert.Equal("<div><p>report</p><!----></div>", Dom.Html);
        Assert.Equal(1, builds);
    }

    [Fact]
    public void Without_a_fallback_nothing_shows_until_the_piece_loads()
    {
        pieces.Install();
        App.Mount(new Lambda(() => Div(Lazy("report", () => P("report")))), "#app");
        Assert.Equal("<div><!----></div>", Dom.Html);

        pieces.Resolve("report");

        Assert.Equal("<div><p>report</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_loaded_piece_builds_at_once_without_the_fallback()
    {
        pieces.Install();
        var show = new Signal<bool>(true);
        var fallbacks = 0;
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Section(Lazy("report", () => P("report")).Fallback(() =>
        {
            fallbacks++;
            return Span("wait");
        }))))), "#app");
        pieces.Resolve("report");
        Assert.Equal(1, fallbacks);

        show.Value = false;
        show.Value = true;

        Assert.Equal("<div><section><p>report</p><!----></section><!----></div>", Dom.Html);
        Assert.Equal(1, fallbacks);
    }

    [Fact]
    public void The_content_is_reactive_and_owned_by_the_lazy_view()
    {
        pieces.Install();
        var count = new Signal<int>(0);
        var show = new Signal<bool>(true);
        var disposed = 0;
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Section(Lazy("counter", () =>
        {
            Scope.Current!.Register(new Disposer(() => disposed++));
            return P(Text(() => "n=" + count.Value));
        }))))), "#app");
        pieces.Resolve("counter");

        count.Value = 2;
        Assert.Equal("<div><section><p>n=2</p><!----></section><!----></div>", Dom.Html);

        show.Value = false;
        Assert.Equal(1, disposed);
    }

    [Fact]
    public void Gone_before_the_piece_arrives_builds_nothing()
    {
        pieces.Install();
        var show = new Signal<bool>(true);
        var builds = 0;
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Section(Lazy("report", () =>
        {
            builds++;
            return P("report");
        }).Fallback(() => Span("wait")))))), "#app");

        show.Value = false;
        pieces.Resolve("report");

        Assert.Equal(0, builds);
        Assert.Equal("<div><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_failed_load_goes_to_the_error_boundary_and_reset_loads_again()
    {
        pieces.Install();
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Section(Lazy("report", () => P("report")).Fallback(() => Span("wait"))),
            e => Button("Failed: " + e.Message, OnClick(e.Reset))))), "#app");

        pieces.Fail("report", "offline");
        Assert.Equal("<div><button>Failed: offline</button><!----></div>", Dom.Html);

        Fire(Dom.Query("button")!, "click");
        Assert.Equal("<div><section><span>wait</span><!----></section><!----></div>", Dom.Html);
        Assert.Equal(["report", "report"], pieces.Requested);

        pieces.Resolve("report");
        Assert.Equal("<div><section><p>report</p><!----></section><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_body_that_throws_after_the_load_goes_to_the_error_boundary()
    {
        pieces.Install();
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Section(Lazy("report", () => throw new InvalidOperationException("broken"))),
            e => El("b", e.Message)))), "#app");

        pieces.Resolve("report");

        Assert.Equal("<div><b>broken</b><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_failed_load_without_a_boundary_goes_to_App_OnError()
    {
        pieces.Install();
        Exception? seen = null;
        App.OnError = ex => seen = ex;
        App.Mount(new Lambda(() => Div(Lazy("report", () => P("report")).Fallback(() => Span("wait")))), "#app");

        pieces.Fail("report", "offline");

        Assert.Equal("offline", seen?.Message);
        Assert.Equal("<div><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_failed_load_that_nothing_handles_is_written_to_standard_error()
    {
        pieces.Install();
        App.Mount(new Lambda(() => Div(Lazy("report", () => P("report")))), "#app");
        var error = new StringWriter();
        var old = Console.Error;
        Console.SetError(error);
        try
        {
            pieces.Fail("report", "offline");
        }
        finally
        {
            Console.SetError(old);
        }

        Assert.Contains("InvalidOperationException: offline", error.ToString());
    }

    private sealed class ThrowsOnDispose(string message) : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(message);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("load", false)]
    [InlineData("load", true)]
    [InlineData("build", false)]
    [InlineData("build", true)]
    public void An_error_of_the_fallbacks_disposables_is_written_also_when_the_piece_fails(string failure, bool rethrows)
    {
        pieces.Install();
        var seen = new List<string>();
        App.OnError = rethrows ? ex => { seen.Add(ex.Message); throw ex; } : null;
        App.Mount(new Lambda(() => Div(Lazy("report", () => failure == "build"
            ? throw new InvalidOperationException("piece error")
            : P("report")).Fallback(() =>
        {
            Scope.Current!.Register(new ThrowsOnDispose("waiting error"));
            return Span("wait");
        }))), "#app");
        var error = new StringWriter();
        var old = Console.Error;
        Console.SetError(error);
        try
        {
            if (failure == "load")
            {
                pieces.Fail("report", "piece error");
            }
            else
            {
                pieces.Resolve("report");
            }
        }
        finally
        {
            Console.SetError(old);
        }

        // The first line of each: a stack trace may follow.
        var written = error.ToString().Split('\n').Where(l => l.StartsWith("Unhandled exception: ")).Select(l => l.Trim().Split(": ")[^1]);
        Assert.Equal(failure == "" ? ["waiting error"] : ["piece error", "waiting error"], written);
        Assert.Equal(rethrows && failure != "" ? ["piece error"] : [], seen);

        // (An App.OnError that throws ends the update before its output is sent.)
        App.OnError = null;
        Renderer.Flush();
        Assert.Equal(failure == "" ? "<div><p>report</p><!----></div>" : "<div><!----></div>", Dom.Html);
    }

    [Fact]
    public void Two_views_of_one_piece_wait_for_the_same_load()
    {
        pieces.Install();
        App.Mount(new Lambda(() => Div(
            Section(Lazy("shared", () => P("a"))),
            Section(Lazy("shared", () => P("b"))))), "#app");

        pieces.Resolve("shared");

        Assert.Equal("<div><section><p>a</p><!----></section><section><p>b</p><!----></section></div>", Dom.Html);
    }

    [Fact]
    public void Arguments_are_checked()
    {
        Assert.Throws<ArgumentNullException>(() => Lazy(null!, () => P("x")));
        Assert.Throws<ArgumentNullException>(() => Lazy("x", null!));
        Assert.Throws<ArgumentNullException>(() => Lazy("x", () => P("x")).Fallback(null!));
        Assert.Throws<ArgumentNullException>(() => LazyPage(null!, _ => P("x")));
        Assert.Throws<ArgumentNullException>(() => LazyPage("x", null!));
        Assert.Throws<ArgumentNullException>(() => LazyPage("x", _ => P("x")).Fallback(null!));
        Assert.Throws<ArgumentNullException>(() => PreloadLazyOn(null!));
        Assert.Throws<ArgumentNullException>(() => { _ = PreloadLazy(null!); });
    }

    [Theory]
    [InlineData("")]
    [InlineData("-report")]
    [InlineData("Report")]
    [InlineData("../report")]
    [InlineData("report.lazy")]
    [InlineData("report/x")]
    [InlineData("r\u00e9port")]
    [InlineData("report ")]
    [InlineData("a1234567890123456789012345678901234567890123456789012345678901234")]   // 65
    public void A_name_no_build_could_split_throws(string piece)
    {
        pieces.Install();
        Assert.Throws<ArgumentException>(() => Lazy(piece, () => P("x")));
        Assert.Throws<ArgumentException>(() => LazyPage(piece, _ => P("x")));
        Assert.Throws<ArgumentException>(() => { _ = PreloadLazy(piece); });
        Assert.Throws<ArgumentException>(() => PreloadLazyOn(piece));
        Assert.Empty(pieces.Requested);                                // the loader never sees it
    }

    [Theory]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("report-2")]
    [InlineData("a-")]
    [InlineData("a123456789012345678901234567890123456789012345678901234567890123")]    // 64
    public void A_name_the_build_can_split_is_accepted(string piece)
    {
        Lazy(piece, () => P("x"));
        LazyPage(piece, _ => P("x"));
        PreloadLazyOn(piece);
        Assert.True(PreloadLazy(piece).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task PreloadLazy_of_a_name_the_build_has_no_piece_for_fails_the_load()
    {
        // As the host does: it loads only the pieces its verified manifest lists, and rejects any other name.
        LazyLoading.Loader = piece => Task.FromException(new InvalidOperationException("the deployment has no lazily loaded piece '" + piece + "'"));

        var load = PreloadLazy("missing");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => load);
        Assert.Contains("'missing'", error.Message);
    }

    [Fact]
    public void LazyPage_is_a_route_page_with_the_routes_parameters_and_title()
    {
        pieces.Install();
        var history = new MemoryHistory("/users/42");
        var router = Router.Install(history);
        App.Mount(new Lambda(() => Main(Routes(
            Route("/", () => H1("home")),
            Route("/users/{id}", LazyPage("user", p => H1("user " + p.Get("id"))).Fallback(() => Span("wait")), title: "User")))), "#app");

        Assert.Equal("<main><div><span>wait</span><!----></div><!----></main>", Dom.Html);
        Assert.Equal("User", history.Title);

        pieces.Resolve("user");
        Assert.Equal("<main><div><h1>user 42</h1><!----></div><!----></main>", Dom.Html);

        router.Navigate("/users/7");                                  // loaded: no fallback
        Assert.Equal("<main><div><h1>user 7</h1><!----></div><!----></main>", Dom.Html);
    }

    [Fact]
    public void A_lazy_layout_shows_its_nested_routes()
    {
        pieces.Install();
        var router = Router.Install(new MemoryHistory("/docs/intro"));
        App.Mount(new Lambda(() => Main(Routes(
            Route("/", () => H1("home")),
            Route("/docs/*", LazyPage("docs", _ => Section(Routes(
                Route("/intro", () => H1("intro")),
                Route("/api", () => H1("api"))))))))), "#app");

        pieces.Resolve("docs");
        Assert.Equal("<main><div><section><h1>intro</h1><!----></section><!----></div><!----></main>", Dom.Html);

        router.Navigate("/docs/api");
        Assert.Equal("<main><div><section><h1>api</h1><!----></section><!----></div><!----></main>", Dom.Html);
        Assert.Equal(["/docs/*", "/api"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void A_named_lazy_route_has_a_path_before_its_piece_loads()
    {
        pieces.Install();
        var router = Router.Install(new MemoryHistory("/"));
        App.Mount(new Lambda(() => Main(Routes(
            Route("/", () => H1("home"), name: "home"),
            Route("/users/{id}", LazyPage("user", p => H1("user " + p.Get("id"))), name: "user"),
            Route("/settings", LazyPage("settings", _ => Section(Routes())), name: "settings", children:
            [
                Route("/", () => P("overview")),
                Route("/profile", () => P("profile"), name: "profile"),
            ]),
            Route("/docs/*", LazyPage("docs", _ => Section(Routes(
                Route("/intro", () => H1("intro"), name: "docs-intro")))), name: "docs")))), "#app");

        // The table and its declared children are known before any piece is requested.
        Assert.Empty(pieces.Requested);
        Assert.True(router.HasRoute("user"));
        Assert.Equal("/users/42", router.PathFor("user", ("id", "42")));
        Assert.Equal("/settings/profile", router.PathFor("profile"));
        Assert.Equal("/docs", router.PathFor("docs"));

        // A table built inside the lazy page is known once the page is built, which waits for the piece.
        Assert.False(router.HasRoute("docs-intro"));
        router.Navigate(router.PathFor("docs") + "/intro");
        Assert.Equal(["docs"], pieces.Requested);
        Assert.False(router.HasRoute("docs-intro"));

        pieces.Resolve("docs");
        Assert.True(router.HasRoute("docs-intro"));
        Assert.Equal("/docs/intro", router.PathFor("docs-intro"));
        Assert.Equal("<main><div><section><h1>intro</h1><!----></section><!----></div><!----></main>", Dom.Html);

        // The children of a lazy layout render once its piece loads.
        router.Navigate(router.PathFor("profile"));
        pieces.Resolve("settings");
        Assert.Equal("<main><div><section><p>profile</p><!----></section><!----></div><!----></main>", Dom.Html);
        Assert.False(router.HasRoute("docs-intro"));                   // its page is gone
    }

    [Fact]
    public void Navigating_away_while_a_page_loads_builds_nothing()
    {
        pieces.Install();
        var router = Router.Install(new MemoryHistory("/report"));
        var builds = 0;
        App.Mount(new Lambda(() => Main(Routes(
            Route("/", () => H1("home")),
            Route("/report", LazyPage("report", _ =>
            {
                builds++;
                return H1("report");
            }))))), "#app");

        router.Navigate("/");
        pieces.Resolve("report");

        Assert.Equal(0, builds);
        Assert.Equal("<main><h1>home</h1><!----></main>", Dom.Html);
    }

    [Fact]
    public async Task PreloadLazy_completes_once_the_piece_loads()
    {
        Assert.True(PreloadLazy("anything").IsCompletedSuccessfully);     // not split: at once

        pieces.Install();
        var load = PreloadLazy("report");
        Assert.False(load.IsCompleted);

        pieces.Resolve("report");
        await load;
        Assert.True(PreloadLazy("report").IsCompletedSuccessfully);
    }

    [Fact]
    public void PreloadLazyOn_preloads_on_pointerenter_and_focusin_and_ignores_a_failure()
    {
        pieces.Install();
        App.Mount(new Lambda(() => Nav(
            Link("/report", PreloadLazyOn("report"), "Report"),
            Link("/settings", PreloadLazyOn("settings"), "Settings"))), "#app");
        Assert.Empty(pieces.Requested);

        Fire(Dom.Query("a")!, "pointerenter");
        Assert.Equal(["report"], pieces.Requested);
        pieces.Fail("report", "offline");                              // nothing to report: opening the page tries again

        Fire(Dom.QueryAll("a")[1], "focusin");
        Assert.Equal(["report", "settings"], pieces.Requested);
    }

    [Fact]
    public void PreloadLazyOn_tries_once_per_element_and_opening_the_page_still_loads_and_reports()
    {
        pieces.Install();
        var router = Router.Install(new MemoryHistory("/"));
        App.Mount(new Lambda(() => Div(
            Nav(Link("/report", PreloadLazyOn("report"), "Report")),
            ErrorBoundary(
                () => Main(Routes(
                    Route("/", () => H1("home")),
                    Route("/report", LazyPage("report", _ => H1("report"))))),
                e => El("b", "Failed: " + e.Message)))), "#app");

        Fire(Dom.Query("a")!, "pointerenter");
        pieces.Fail("report", "offline");
        for (var i = 0; i < 5; i++)
        {
            Fire(Dom.Query("a")!, "pointerenter");
            Fire(Dom.Query("a")!, "focusin");
        }

        Assert.Equal(["report"], pieces.Requested);                     // a failing piece isn't fetched on every hover

        router.Navigate("/report");
        Assert.Equal(["report", "report"], pieces.Requested);
        pieces.Fail("report", "still offline");
        Assert.Contains("<b>Failed: still offline</b>", Dom.Html);
    }

    [Fact]
    public void Lazy_in_a_template_with_a_fallback_and_inside_a_loop()
    {
        pieces.Install();
        var host = new LazyHost();
        App.Mount(host, "#app");
        Assert.Equal(
            "<main><p class=\"wait\">Loading…</p><!----><!----><ul><li><!----></li><li><!----></li><!----></ul></main>",
            Dom.Html);

        pieces.Resolve("details");
        pieces.Resolve("row");

        Assert.Equal(
            "<main><section class=\"details\">Details for Ada</section><!----><!----><ul><li><b>a</b><!----></li><li><b>b</b><!----></li><!----></ul></main>",
            Dom.Html);
    }

    private sealed class Disposer : IDisposable
    {
        private readonly Action action;

        public Disposer(Action action) => this.action = action;

        public void Dispose() => action();
    }
}
