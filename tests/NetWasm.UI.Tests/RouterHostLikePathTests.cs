using System.Security;
using System.Threading.Tasks;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A visit to <c>https://site//example.com/x</c> gives the app path <c>//example.com/x</c>, which a browser reads as
/// another host. Every app path the router turns into a URL must stay on this site, and the URL a refused back step
/// puts back must not throw over the guard's own error.
/// </summary>
public class RouterHostLikePathTests : RendererTest
{
    private readonly List<string> errors = new();

    public RouterHostLikePathTests() => App.OnError = e => errors.Add(e.Message);

    public override void Dispose()
    {
        App.OnError = null;
        Router.Reset();
        base.Dispose();
    }

    [Theory]
    [InlineData("//example.com/x", "/.//example.com/x")]
    [InlineData("//example.com/x?q=1#top", "/.//example.com/x?q=1#top")]
    [InlineData("///example.com", "/.///example.com")]
    [InlineData("/\\example.com", "/./\\example.com")]
    [InlineData("\\\\example.com", "/.\\\\example.com")]
    [InlineData("/\t/example.com", "/./\t/example.com")]
    [InlineData(" //example.com", "/. //example.com")]
    public void A_path_the_browser_reads_as_a_host_stays_on_this_site(string appPath, string href)
    {
        var router = Router.Install(new MemoryHistory("/"));

        Assert.Equal(href, router.Href(appPath));
        Assert.Throws<SecurityException>(() => BrowserLikeHistory.Resolve(appPath));   // as it was: another host
        Assert.StartsWith("/", BrowserLikeHistory.Resolve(href));                        // now: a path on this site
    }

    [Fact]
    public void The_browser_shows_the_same_path()
    {
        var router = Router.Install(new MemoryHistory("/"));

        Assert.Equal("//example.com/x?q=1", BrowserLikeHistory.Resolve(router.Href("//example.com/x?q=1")));
    }

    [Theory]
    [InlineData("//example.com/x", "/app//example.com/x")]
    [InlineData("/\\example.com", "/app/\\example.com")]
    [InlineData("\\\\example.com", "/.\\\\example.com")]
    public void With_a_base_path_it_stays_under_the_base(string appPath, string href)
    {
        var router = Router.Install(new MemoryHistory("/app/"), "/app");

        Assert.Equal(href, router.Href(appPath));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/x")]
    [InlineData("/x//y")]
    [InlineData("/x/\\y")]
    [InlineData("/%2F%2Fexample.com")]
    [InlineData("/%5C%5Cexample.com")]
    [InlineData("/./x")]
    [InlineData("/../x")]
    [InlineData("/ /x")]
    [InlineData("?q=1")]
    [InlineData("#top")]
    [InlineData("x/y")]
    [InlineData("https://example.com/")]
    [InlineData("")]
    public void Other_paths_are_unchanged(string appPath)
    {
        var router = Router.Install(new MemoryHistory("/"));

        Assert.Equal(appPath, router.Href(appPath));
    }

    [Fact]
    public void A_router_started_at_such_a_url_navigates_on_it()
    {
        var history = new BrowserLikeHistory("//example.com/x");
        var router = Router.Install(history);
        Assert.Equal("//example.com/x", router.Path.Value);

        router.Navigate("//example.com/x?n=1");                 // a query change on the page, as a pager would make

        Assert.Equal("//example.com/x?n=1", history.Path);       // the browser shows https://site//example.com/x?n=1
        Assert.Equal("//example.com/x?n=1", router.Path.Value);
    }

    [Fact]
    public void A_link_to_such_a_path_points_at_this_site()
    {
        Router.Install(new MemoryHistory("/"));

        App.Mount(new Lambda(() => Div(Link("//example.com/x", "x"))), "#app");

        Assert.Contains("href=\"/.//example.com/x\"", Dom.Html);
    }

    [Fact]
    public void A_refused_back_step_puts_such_a_url_back()
    {
        var history = new BrowserLikeHistory("//example.com/x");
        var router = Router.Install(history);
        router.BeforeNavigate(nav => new ValueTask<bool>(nav.Kind != NavigationKind.Traverse));

        history.Pop("/a");                                      // back, to a page the guard refuses

        Assert.Equal("//example.com/x", history.Path);
        Assert.Equal("//example.com/x", router.Path.Value);
        Assert.Empty(errors);
    }

    [Fact]
    public void A_guard_that_throws_keeps_its_error_when_the_url_cannot_be_put_back()
    {
        var history = new BrowserLikeHistory("/edit") { Refuse = true };
        var router = Router.Install(history);
        router.BeforeNavigate(nav => nav.Kind == NavigationKind.Traverse ? throw new InvalidOperationException("guard") : new ValueTask<bool>(true));

        var ex = Assert.Throws<InvalidOperationException>(() => history.Pop("/a"));

        Assert.Equal("guard", ex.Message);                      // not the history's error
        Assert.Equal(["history refused '/edit'"], errors);      // which goes to App.OnError
        Assert.Equal("/edit", router.Path.Value);
    }

    [Fact]
    public void An_async_guard_that_faults_reports_its_error_and_the_history_error()
    {
        var history = new BrowserLikeHistory("/edit") { Refuse = true };
        var router = Router.Install(history);
        var answer = new TaskCompletionSource<bool>();
        router.BeforeNavigate(nav => nav.Kind == NavigationKind.Traverse ? new ValueTask<bool>(answer.Task) : new ValueTask<bool>(true));
        history.Pop("/a");

        answer.SetException(new InvalidOperationException("async guard"));

        Assert.Equal(["history refused '/edit'", "async guard"], errors);
        Assert.Equal("/edit", router.Path.Value);
    }

    [Fact]
    public void A_refused_back_step_whose_url_cannot_be_put_back_reports_it()
    {
        var history = new BrowserLikeHistory("/edit") { Refuse = true };
        var router = Router.Install(history);
        router.BeforeNavigate(nav => new ValueTask<bool>(nav.Kind != NavigationKind.Traverse));

        history.Pop("/a");                                      // does not throw

        Assert.Equal(["history refused '/edit'"], errors);
        Assert.Equal("/edit", router.Path.Value);
    }

    /// <summary>
    /// A custom history (no <c>IBrowserHistory</c>, so a refused step replaces the URL) that resolves paths as a
    /// browser at <see cref="Origin"/> does and, like <c>history.replaceState</c>, throws for a URL on another host.
    /// </summary>
    private sealed class BrowserLikeHistory : IHistory
    {
        public const string Origin = "https://site";

        public BrowserLikeHistory(string path) => Path = path;

        public string Path { get; private set; }

        /// <summary>Throws for every URL, as a history that can't be written to would.</summary>
        public bool Refuse { get; init; }

        public event Action<string>? Changed;

        public void Navigate(string path, bool replace)
        {
            if (Refuse)
            {
                throw new SecurityException("history refused '" + path + "'");
            }

            Path = Resolve(path);
        }

        /// <summary>The browser moved to <paramref name="path"/> (back or forward).</summary>
        public void Pop(string path)
        {
            Path = path;
            Changed?.Invoke(path);
        }

        /// <summary>
        /// The path, query and hash a browser shows for <paramref name="url"/>, after the WHATWG URL parser's steps
        /// that matter here; throws when it names another host or scheme.
        /// </summary>
        public static string Resolve(string url)
        {
            url = url.Replace("\t", "").Replace("\n", "").Replace("\r", "").Trim(' ').Replace('\\', '/');
            if (url.StartsWith("//", StringComparison.Ordinal) || url.Contains("://", StringComparison.Ordinal))
            {
                throw new SecurityException("'" + url + "' is not on " + Origin);
            }

            var end = url.IndexOfAny(['?', '#']);
            var path = end < 0 ? url : url.Substring(0, end);
            var rest = end < 0 ? "" : url.Substring(end);
            var segments = new List<string>();
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                if (parts[i] == "..")
                {
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }
                }
                else if (parts[i] != ".")
                {
                    segments.Add(parts[i].Replace(" ", "%20"));
                }
            }

            return "/" + string.Join("/", segments) + rest;
        }
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
