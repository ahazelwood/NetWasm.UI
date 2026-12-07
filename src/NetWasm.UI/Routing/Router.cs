using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// Client-side router: exposes the current path as a signal and drives the <see cref="IHistory"/>.
/// Create one per app with <see cref="Install"/>; <see cref="Routes"/> and <see cref="Html.Link(string, Content[])"/> use <see cref="Current"/>.
/// </summary>
public sealed class Router
{
    private readonly IHistory history;
    private readonly Signal<string> path;
    private NavigationPipeline? pipeline;
    private Computed<RouteQuery>? query;
    private Computed<IReadOnlyList<RouteMatch>>? match;
    private int warnings;

    // Set by the first guard, reload or similar call. Navigations go through the pipeline only then, so apps
    // that use none of them don't include that code.
    private Func<string, NavigationKind, RouteLevel, ValueTask<bool>>? start;

    private Router(IHistory history, string basePath)
    {
        this.history = history;
        BasePath = NormalizeBase(basePath);
        path = new Signal<string>(ToApp(history.Path));
        history.Changed += OnHistoryChanged;
    }

    /// <summary>
    /// The path prefix the app is served under, without a trailing slash (<c>/my-app</c>), or empty when it
    /// is served from the root. <see cref="Path"/> and route patterns never include it.
    /// </summary>
    public string BasePath { get; }

    /// <summary>The router installed for this app, or null before <see cref="Install"/>.</summary>
    public static Router? Current { get; private set; }

    /// <summary>Installs a router on top of <paramref name="history"/> and makes it <see cref="Current"/>.</summary>
    /// <param name="history">The history to read and drive.</param>
    /// <param name="basePath">
    /// The path prefix the app is served under (<c>/my-app/</c>); <c>/</c> or empty for the root. Browser
    /// paths outside it are passed through unchanged (they usually end up on the not-found page).
    /// </param>
    public static Router Install(IHistory history, string? basePath = null)
    {
        Current?.Dispose();
        Current = new Router(history, basePath ?? string.Empty);
        return Current;
    }

    /// <summary>Removes the current router. Intended for tests.</summary>
    public static void Reset()
    {
        Current?.Dispose();
        Current = null;
    }

    /// <summary>The current app path (without <see cref="BasePath"/>) including query and hash. Reading it inside an effect tracks it.</summary>
    public IReadOnlySignal<string> Path => path;

    /// <summary>Path without query and hash.</summary>
    public string PathName
    {
        get
        {
            var p = path.Value;
            var end = p.Length;
            var q = p.IndexOf('?');
            var h = p.IndexOf('#');
            if (q >= 0 && q < end) end = q;
            if (h >= 0 && h < end) end = h;
            return p.Substring(0, end);
        }
    }

    /// <summary>
    /// The outermost <see cref="Routes"/> built last; follow <see cref="Routes.Inner"/> for the levels nested in it.
    /// With several Routes side by side in one page, the last one built counts.
    /// </summary>
    internal Routes? Root;

    /// <summary>Set by <see cref="Match"/>; called when a level shows another route.</summary>
    internal Action? LevelChanged;

    /// <summary>Set by the first <see cref="Route"/> with <see cref="SameLink.Reload"/>; called for a navigation to the current path.</summary>
    internal static Action<Router>? SameLinkNavigated;

    /// <summary>
    /// Navigates to <paramref name="to"/>, pushing a history entry unless <paramref name="replace"/>. With guards
    /// (<see cref="BeforeNavigate"/>, <see cref="BeforeLeave"/>) the navigation happens once they all allow it,
    /// at once when every guard answers synchronously; a newer navigation cancels one that is waiting.
    /// A navigation to the current path does nothing, unless the deepest shown route has <see cref="SameLink.Reload"/>.
    /// </summary>
    public void Navigate(string to, bool replace = false)
    {
        if (start is not null)
        {
            _ = start(to, replace ? NavigationKind.Replace : NavigationKind.Push, RouteLevel.Page);
            return;
        }

        if (to == path.Value)
        {
            SameLinkNavigated?.Invoke(this);
            return;
        }

        history.Navigate(Href(to), replace);
        path.Value = to;
    }

    /// <summary>
    /// Navigates to <paramref name="to"/> with <paramref name="query"/> added to its query string. Pairs with a
    /// null value are skipped; a name given more than once gives the key several values.
    /// </summary>
    public void Navigate(string to, (string Name, string? Value)[] query, bool replace = false) =>
        Navigate(QueryString.Append(to, query), replace);

    /// <summary>
    /// Like <see cref="Navigate(string, bool)"/>, and tells whether the navigation happened: true once it is
    /// done (or the app is already there), false when a guard refused or redirected it, a newer navigation
    /// replaced it, or a guard threw.
    /// </summary>
    public ValueTask<bool> NavigateAsync(string to, bool replace = false)
    {
        if (start is not null)
        {
            return start(to, replace ? NavigationKind.Replace : NavigationKind.Push, RouteLevel.Page);
        }

        Navigate(to, replace);
        return new ValueTask<bool>(true);
    }

    /// <summary>Like <c>Navigate(to, query, replace)</c>, and tells whether the navigation happened.</summary>
    public ValueTask<bool> NavigateAsync(string to, (string Name, string? Value)[] query, bool replace = false) =>
        NavigateAsync(QueryString.Append(to, query), replace);

    /// <summary>
    /// Throws away the shown page and builds it again, so its state starts fresh and its data loads again.
    /// It is a navigation of kind <see cref="NavigationKind.Reload"/>: guards run first and can cancel it.
    /// No history entry is added. The page scrolls to the top unless the path has a <c>#fragment</c>.
    /// </summary>
    /// <param name="level">
    /// <see cref="RouteLevel.Page"/> rebuilds the deepest shown page and keeps the layouts around it;
    /// <see cref="RouteLevel.All"/> rebuilds from the outermost <see cref="Routes"/>.
    /// </param>
    public void Reload(RouteLevel level = RouteLevel.Page) =>
        _ = Pipeline().Start(path.Peek(), NavigationKind.Reload, level);

    /// <summary>
    /// Adds an app-wide guard that runs before every navigation, including back and forward and reloads.
    /// Return false to stay on the current page, or call <see cref="NavigationRequest.Redirect"/> to go
    /// somewhere else. The token is cancelled when a newer navigation starts. Guards run in the order they
    /// were added, after the leave guards of the pages being left; the first refusal stops the rest.
    /// </summary>
    /// <returns>Disposing it removes the guard. Added while building, it is also removed with the component.</returns>
    public IDisposable BeforeNavigate(Func<NavigationRequest, CancellationToken, ValueTask<bool>> guard) =>
        Pipeline().Add(guard, null);

    /// <summary>
    /// Adds a guard for leaving the current page: it runs before a navigation or reload that would dispose the
    /// page rendered by the nearest <see cref="Routes"/>, for example to ask before discarding unsaved changes.
    /// A navigation that only changes a nested part of the page (a child route under a layout) or the query
    /// doesn't run it. Must be called while building inside a page.
    /// </summary>
    /// <returns>Disposing it removes the guard. It is also removed with the component that added it.</returns>
    public IDisposable BeforeLeave(Func<NavigationRequest, CancellationToken, ValueTask<bool>> guard)
    {
        var scope = Scope.Current;
        if (scope is null || !scope.TryGetContext(Routes.PageKey, out var page))
        {
            throw new InvalidOperationException("BeforeLeave must be called while building a page rendered by Routes.");
        }

        return Pipeline().Add(guard, (Routes)page!);
    }

    /// <summary>
    /// Asks the browser to warn before the tab is closed or reloaded while <paramref name="shouldWarn"/> returns
    /// true. It is reactive: reading signals in it updates the warning when they change. In-app navigations use
    /// <see cref="BeforeLeave"/> instead; the browser shows its own text.
    /// </summary>
    /// <returns>Disposing it removes the warning. Added while building, it is also removed with the component.</returns>
    public IDisposable BeforeUnload(Func<bool> shouldWarn)
    {
        var warning = new UnloadWarning(this);
        return new Effect(() =>
        {
            warning.Set(shouldWarn());
            Lifecycle.OnCleanup(warning.Clear);
        });
    }

    /// <summary>
    /// The current query, parsed: keys ignore case, and a key given more than once has several values. Reading
    /// it inside an effect tracks it; it changes only when the query does.
    /// </summary>
    public IReadOnlySignal<RouteQuery> Query => query ??= Unowned(() =>
    {
        string? last = null;
        var parsed = RouteQuery.Empty;
        return new Computed<RouteQuery>(() =>
        {
            var q = QueryString.Of(path.Value);
            if (q != last)
            {
                last = q;
                parsed = RouteQuery.Parse(q);
            }

            return parsed;
        });
    });

    /// <summary>The routes shown now, outermost first (a layout, then its child page). The not-found page has no entry.</summary>
    public IReadOnlySignal<IReadOnlyList<RouteMatch>> Match => match ??= Unowned(() =>
    {
        var version = new Signal<int>(0);
        LevelChanged = () => version.Value = version.Peek() + 1;
        return new Computed<IReadOnlyList<RouteMatch>>(() =>
        {
            _ = version.Value;
            var list = new List<RouteMatch>();
            for (var level = Root; level is not null && level.IsLive; level = level.Inner)
            {
                if (level.ShownRoute is { } route)
                {
                    list.Add(new RouteMatch(route, level.ShownParams!));
                }
            }

            return list;
        });
    });

    internal string PeekPath() => path.Peek();

    internal IHistory History => history;

    internal void Commit(NavigationRequest request, List<Routes>? rebuild)
    {
        if (request.Kind == NavigationKind.Reload)
        {
            Scheduler.Batch(() =>
            {
                foreach (var level in rebuild!)
                {
                    if (level.IsLive)
                    {
                        level.Rebuild();
                    }
                }
            });

            if (request.To.IndexOf('#') < 0 && history is IBrowserHistory browser)
            {
                browser.ScrollToTop();
            }

            return;
        }

        if (request.Kind != NavigationKind.Traverse)
        {
            history.Navigate(Href(request.To), request.Kind == NavigationKind.Replace);
        }

        path.Value = request.To;
    }

    /// <summary>The innermost shown <see cref="Routes"/>, or null when none is built.</summary>
    internal Routes? Deepest()
    {
        var level = Root;
        if (level is null || !level.IsLive)
        {
            return null;
        }

        while (level.Inner is { IsLive: true } inner)
        {
            level = inner;
        }

        return level;
    }

    internal static void ReloadIfSameLink(Router router)
    {
        if (router.Deepest()?.ShownRoute is { SameLink: SameLink.Reload })
        {
            router.Reload();
        }
    }

    internal static void UpdateTitle(Routes level)
    {
        for (var l = level; l is not null; l = l.Outer)
        {
            if (l.ShownRoute?.Title is { } title)
            {
                if (Current?.history is IBrowserHistory browser)
                {
                    browser.SetTitle(title);
                }

                return;
            }
        }
    }

    private NavigationPipeline Pipeline()
    {
        if (pipeline is null)
        {
            pipeline = new NavigationPipeline(this, history);
            start = pipeline.Start;
        }

        return pipeline;
    }

    private static T Unowned<T>(Func<T> create)
    {
        // Created on first read, possibly while a page builds: it must not be disposed with that page.
        var owner = Tracker.CurrentOwner;
        Tracker.CurrentOwner = null;
        try
        {
            return Tracker.Untracked(create);
        }
        finally
        {
            Tracker.CurrentOwner = owner;
        }
    }

    private sealed class UnloadWarning
    {
        private readonly Router router;
        private bool on;

        public UnloadWarning(Router router) => this.router = router;

        public void Set(bool warn)
        {
            if (warn == on)
            {
                return;
            }

            on = warn;
            router.warnings += warn ? 1 : -1;
            if ((router.warnings == 0 || (warn && router.warnings == 1)) && router.history is IBrowserHistory browser)
            {
                browser.SetUnloadWarning(router.warnings > 0);
            }
        }

        public void Clear() => Set(false);
    }

    /// <summary>The browser URL for an app path: <see cref="BasePath"/> + <paramref name="appPath"/>. Other URLs are returned unchanged.</summary>
    public string Href(string appPath)
    {
        if (BasePath.Length == 0 || appPath.Length == 0 || appPath[0] != '/' || (appPath.Length > 1 && appPath[1] == '/'))
        {
            return appPath;
        }

        return appPath == "/" ? BasePath + "/" : BasePath + appPath;
    }

    /// <summary>True when the current path is exactly <paramref name="href"/> or (unless <paramref name="exact"/>) starts with it.</summary>
    public bool IsActive(string href, bool exact = false)
    {
        var current = PathName;
        if (string.Equals(current, href, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (exact || href == "/")
        {
            return false;
        }

        return current.StartsWith(href, StringComparison.OrdinalIgnoreCase) && current.Length > href.Length && current[href.Length] == '/';
    }

    private void OnHistoryChanged(string newPath)
    {
        if (start is not null)
        {
            _ = start(ToApp(newPath), NavigationKind.Traverse, RouteLevel.Page);
            return;
        }

        path.Value = ToApp(newPath);
    }

    private string ToApp(string browserPath)
    {
        var b = BasePath;
        if (b.Length == 0 || !browserPath.StartsWith(b, StringComparison.Ordinal))
        {
            return browserPath;
        }

        if (browserPath.Length == b.Length)
        {
            return "/";
        }

        var next = browserPath[b.Length];
        if (next == '/')
        {
            return browserPath.Substring(b.Length);
        }

        return next == '?' || next == '#' ? "/" + browserPath.Substring(b.Length) : browserPath;
    }

    private static string NormalizeBase(string basePath)
    {
        var start = 0;
        var end = basePath.Length;
        while (start < end && basePath[start] == '/')
        {
            start++;
        }

        while (end > start && basePath[end - 1] == '/')
        {
            end--;
        }

        return end == start ? string.Empty : "/" + basePath.Substring(start, end - start);
    }

    private void Dispose() => history.Changed -= OnHistoryChanged;
}
