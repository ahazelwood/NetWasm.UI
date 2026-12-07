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
    /// The first outermost <see cref="RouteOutlet"/>; follow its <c>Next</c> for the others, in build order, and
    /// its <c>FirstInner</c> for the levels nested in them. Several can be side by side (a main area and a
    /// sidebar, say). Check <c>IsLive</c> before use.
    /// </summary>
    internal RouteOutlet? FirstRoot;

    /// <summary>Set by <see cref="Match"/>; called when a level shows another route.</summary>
    internal Action? LevelChanged;

    /// <summary>Set by the first kept route; records the scroll position before the URL changes, for the page being left.</summary>
    internal static Action<Router>? CaptureScroll;

    /// <summary>The scroll position before the current navigation, kept with a page that is put aside.</summary>
    internal double ScrollBefore;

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

        CaptureScroll?.Invoke(this);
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
    public void Reload(RouteLevel level = RouteLevel.Page)
    {
        if (start is not null)
        {
            _ = start(path.Peek(), NavigationKind.Reload, level);
            return;
        }

        // Without guards there's nothing to ask: rebuild at once, without the guard code.
        var current = path.Peek();
        Commit(new NavigationRequest(current, current, NavigationKind.Reload), ReloadTargets(level));
    }

    /// <summary>
    /// Adds an app-wide guard that runs before every navigation, including back and forward and reloads.
    /// Return false to stay on the current page, or call <see cref="NavigationRequest.Redirect"/> to go
    /// somewhere else. An async guard can watch <see cref="NavigationRequest.CancellationToken"/>, cancelled when a newer navigation starts. Guards run in the order they
    /// were added, after the leave guards of the pages being left; the first refusal stops the rest.
    /// </summary>
    /// <returns>Disposing it removes the guard. Added while building, it is also removed with the component.</returns>
    public IDisposable BeforeNavigate(Func<NavigationRequest, ValueTask<bool>> guard) =>
        Pipeline().Add(guard, null);

    /// <summary>
    /// Adds a guard for leaving the current page: it runs before a navigation or reload that would dispose the
    /// page rendered by the nearest <see cref="Routes"/>, for example to ask before discarding unsaved changes.
    /// A navigation that only changes a nested part of the page (a child route under a layout) or the query
    /// doesn't run it. Must be called while building inside a page.
    /// </summary>
    /// <returns>Disposing it removes the guard. It is also removed with the component that added it.</returns>
    public IDisposable BeforeLeave(Func<NavigationRequest, ValueTask<bool>> guard)
    {
        var scope = Scope.Current;
        if (scope is null || !scope.TryGetContext(RouteOutlet.PageKey, out var page))
        {
            throw new InvalidOperationException("BeforeLeave must be called while building a page rendered by Routes.");
        }

        return Pipeline().Add(guard, (RouteOutlet)page!);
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

    /// <summary>
    /// The routes shown now, outermost first (a layout, then its child page). With several <see cref="Routes"/> side by
    /// side, each one's routes follow in the order they were built. The not-found page has no entry.
    /// </summary>
    public IReadOnlySignal<IReadOnlyList<RouteMatch>> Match => match ??= Unowned(() =>
    {
        var version = new Signal<int>(0);
        LevelChanged = () => version.Value = version.Peek() + 1;
        return new Computed<IReadOnlyList<RouteMatch>>(() =>
        {
            _ = version.Value;
            var list = new List<RouteMatch>();
            AddShown(FirstRoot, list);
            return list;
        });
    });

    /// <summary>
    /// The app path of the route named <paramref name="name"/>, with its parameters filled in and encoded:
    /// <c>PathFor("user", ("id", "42"))</c> gives <c>/users/42</c>. Nested routes include their parents' patterns.
    /// Pass the result to <see cref="Navigate(string, bool)"/> or <c>Link</c>.
    /// </summary>
    /// <remarks>
    /// Routes declared with <c>children:</c> know their parents from the start; in a reactive children list, from
    /// when they are first in the list. A route in a layout's own
    /// <see cref="Routes"/> learns its parent only when that layout is first shown; until then its pattern is taken as
    /// a top-level one. Declare nested routes with <c>children:</c> to name them.
    /// </remarks>
    /// <exception cref="InvalidOperationException">No route has that name.</exception>
    /// <exception cref="ArgumentException">A parameter has no value, or a value names no parameter.</exception>
    public string PathFor(string name, params (string Name, string Value)[] values)
    {
        var route = RouteNames.Find(name) ?? throw new InvalidOperationException($"No route is named '{name}'.");
        var chain = new List<Route>();
        for (var r = route; r is not null; r = r.Parent)
        {
            chain.Add(r);
        }

        if (DevWarnings.Handler is { } warn && !InSomeRoot(chain[chain.Count - 1]))
        {
            warn($"PathFor(\"{name}\"): the route isn't in any outermost Routes, so its parents aren't known yet and its " +
                "pattern was taken as a top-level one. It's probably in a layout's own Routes(...) that hasn't been shown. " +
                "Declare it with children: on its parent route so PathFor knows its full path from the start.");
        }

        var sb = new System.Text.StringBuilder();
        var used = new bool[values.Length];
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            chain[i].Pattern.AppendPath(sb, values, used, name);
        }

        for (var v = 0; v < values.Length; v++)
        {
            if (!used[v])
            {
                throw new ArgumentException($"Route '{name}' has no parameter '{values[v].Name}'.", nameof(values));
            }
        }

        return sb.Length == 0 ? "/" : sb.ToString();
    }

    /// <summary>
    /// True when a route named <paramref name="name"/> exists and is in its table now. A route in a layout's own
    /// <see cref="Routes"/> counts only once that layout has been shown; declare it with <c>children:</c> instead.
    /// Reactive: with tables that
    /// change (<see cref="Routes(Func{IReadOnlyList{Route}}, Func{Node}?)"/> or reactive <c>children:</c>), reading it
    /// in an effect or template tracks those tables, so a menu can show a link only while its route exists.
    /// </summary>
    public bool HasRoute(string name)
    {
        var route = RouteNames.Find(name);
        if (route is null)
        {
            return false;
        }

        for (var r = route; r is not null; r = r.Parent)
        {
            IReadOnlyList<Route>? table = null;
            if (r.Parent is { Children: { } children })
            {
                table = children();
            }
            else if (r.Parent is null)
            {
                // Without a known parent the route must be in an outermost table. One that isn't is in a reactive
                // children list it's not in now, or in a layout's own Routes not shown yet.
                var anyRoot = false;
                for (var root = FirstRoot; root is not null; root = root.Next)
                {
                    if (root.IsLive)
                    {
                        if (Contains(root.Table(), r))
                        {
                            return true;
                        }

                        anyRoot = true;
                    }
                }

                return !anyRoot;
            }

            if (table is not null && !Contains(table, r))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The routes <paramref name="target"/> matches, outermost first, as far as they are known: through the shown
    /// tables and declared <c>children:</c>, and through a layout's own <see cref="Routes"/> while it's shown. With
    /// several <see cref="Routes"/> side by side, each one's matches follow in the order they were built.
    /// </summary>
    internal IReadOnlyList<RouteMatch> MatchOf(string target)
    {
        var list = new List<RouteMatch>();
        for (var root = FirstRoot; root is not null; root = root.Next)
        {
            if (root.IsLive)
            {
                AddMatches(root, root.Table(), target, list);
            }
        }

        return list;
    }

    private static void AddMatches(RouteOutlet? level, IReadOnlyList<Route> table, string input, List<RouteMatch> list)
    {
        // The outlet's own matching when it's built; children of a page not shown yet match the default way.
        RouteParams parameters;
        string rest;
        var route = level is not null
            ? level.Match(table, input, out parameters, out rest)
            : RouteOutlet.FirstMatch(table, input, out parameters, out rest);
        if (route is null)
        {
            return;
        }

        list.Add(new RouteMatch(route, parameters));
        if (!route.Pattern.IsPrefix)
        {
            return;
        }

        // The levels shown in this route's page, if it's the page shown now.
        var inners = level is not null && level.ShownRoute == route ? level.FirstInner : null;
        if (route.Children is { } children)
        {
            while (inners is { IsLive: false })
            {
                inners = inners.Next;
            }

            AddMatches(inners, children(), rest, list);
            return;
        }

        for (var inner = inners; inner is not null; inner = inner.Next)
        {
            if (inner.IsLive)
            {
                AddMatches(inner, inner.Table(), rest, list);
            }
        }
    }

    private static void AddShown(RouteOutlet? first, List<RouteMatch> list)
    {
        for (var level = first; level is not null; level = level.Next)
        {
            if (level.IsLive)
            {
                if (level.ShownRoute is { } route)
                {
                    list.Add(new RouteMatch(route, level.ShownParams!));
                }

                AddShown(level.FirstInner, list);
            }
        }
    }

    /// <summary>True when <paramref name="route"/> is in an outermost table, or when none is built yet (nothing to check).</summary>
    private bool InSomeRoot(Route route)
    {
        var any = false;
        for (var root = FirstRoot; root is not null; root = root.Next)
        {
            if (root.IsLive)
            {
                any = true;
                if (Contains(Tracker.Untracked(root.Table), route))
                {
                    return true;
                }
            }
        }

        return !any;
    }

    private static bool Contains(IReadOnlyList<Route> table, Route route)
    {
        for (var i = 0; i < table.Count; i++)
        {
            if (table[i] == route)
            {
                return true;
            }
        }

        return false;
    }

    internal string PeekPath() => path.Peek();

    internal IHistory History => history;

    internal void Commit(NavigationRequest request, List<RouteOutlet>? rebuild)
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
            CaptureScroll?.Invoke(this);
            history.Navigate(Href(request.To), request.Kind == NavigationKind.Replace);
        }

        path.Value = request.To;
    }

    /// <summary>
    /// The levels a reload rebuilds: for <see cref="RouteLevel.Page"/> the innermost shown <see cref="Routes"/> of
    /// each branch (a main area and a sidebar each rebuild their own page), for <see cref="RouteLevel.All"/> every
    /// outermost one.
    /// </summary>
    internal List<RouteOutlet> ReloadTargets(RouteLevel level)
    {
        var list = new List<RouteOutlet>();
        AddTargets(FirstRoot, level == RouteLevel.All, list);
        return list;
    }

    private static void AddTargets(RouteOutlet? first, bool outermost, List<RouteOutlet> list)
    {
        for (var level = first; level is not null; level = level.Next)
        {
            if (!level.IsLive)
            {
                continue;
            }

            if (outermost || !level.HasLiveInner())
            {
                list.Add(level);
            }
            else
            {
                AddTargets(level.FirstInner, false, list);
            }
        }
    }

    internal static void ReloadIfSameLink(Router router)
    {
        foreach (var level in router.ReloadTargets(RouteLevel.Page))
        {
            if (level.ShownRoute is { SameLink: SameLink.Reload })
            {
                router.Reload();
                return;
            }
        }
    }

    /// <summary>
    /// Sets the document title from the shown routes: the innermost route with a title wins; with several
    /// <see cref="Routes"/> side by side at the same depth, the one built first.
    /// </summary>
    internal static void UpdateTitle(RouteOutlet changed)
    {
        if (Current is not { history: IBrowserHistory browser } router)
        {
            return;
        }

        string? title = null;
        var depth = -1;
        FindTitle(router.FirstRoot, 0, ref title, ref depth);
        if (title is not null)
        {
            browser.SetTitle(title);
        }
    }

    private static void FindTitle(RouteOutlet? first, int depth, ref string? title, ref int found)
    {
        for (var level = first; level is not null; level = level.Next)
        {
            if (level.IsLive)
            {
                if (depth > found && level.ShownRoute?.Title is { } t)
                {
                    title = t;
                    found = depth;
                }

                FindTitle(level.FirstInner, depth + 1, ref title, ref found);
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
        // The browser keeps the scroll position until the page changes, so the page being left can keep it.
        CaptureScroll?.Invoke(this);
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
