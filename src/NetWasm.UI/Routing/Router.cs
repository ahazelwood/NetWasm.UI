using System;
using System.Collections.Generic;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// Client-side router: exposes the current path as a signal and drives the <see cref="IHistory"/>.
/// Create one per app with <see cref="Install"/>; <see cref="Routes"/> and <see cref="Html.Link"/> use <see cref="Current"/>.
/// </summary>
public sealed class Router
{
    private readonly IHistory history;
    private readonly Signal<string> path;
    private Computed<IReadOnlyList<RouteMatch>>? match;
    private Computed<RouteQuery>? query;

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
#if NWUI_ISOLATED
    public static Router? Current
    {
        get => RenderState.Current.Router;
        private set => RenderState.Current.Router = value;
    }
#else
    public static Router? Current { get; private set; }
#endif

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

    /// <summary>
    /// The first outermost <see cref="RouteOutlet"/>; follow its <c>Next</c> for the others, in build order, and
    /// its <c>FirstInner</c> for the levels nested in them. Several can be side by side (a main area and a
    /// sidebar, say). Check <c>IsLive</c> before use.
    /// </summary>
    internal RouteOutlet? FirstRoot;

    /// <summary>Set by <see cref="Match"/>; called when a level shows another route.</summary>
    internal Action? LevelChanged;

    /// <summary>
    /// The routes shown now, outermost first (a layout, then its child page), with their <see cref="Route.Meta"/>.
    /// With several <see cref="Routes"/> side by side, each one's routes follow in the order they were built. The
    /// not-found page has no entry. Reading it inside an effect tracks it.
    /// </summary>
    /// <remarks>
    /// <see cref="Match"/> changes as the outlets show their pages, after <see cref="Path"/> has changed. An effect
    /// created before the <see cref="Routes"/> that reads both can therefore run once with the new path and the old
    /// matches; it runs again with the new matches in the same update.
    /// </remarks>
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

    // The last title passed to the history (null: none yet, or the document's own), and whether an update is queued.
    private string? lastTitle;
    private bool titleQueued;

    /// <summary>The page title built last that is still shown; follow <see cref="PageTitle.Before"/> for the others.</summary>
    internal PageTitle? LastPageTitle;

    /// <summary>
    /// Sets the document title: the innermost shown route with a title wins; with several <see cref="Routes"/> side by
    /// side at the same depth, the one built first. A <see cref="Html.PageTitle(string)"/> wins over route titles at
    /// its page's depth and above. With none, null asks the history to restore the document's own title. During an
    /// update, runs once after the flush, so outlets that hide and show pages in between cause one call at most, and
    /// only when the title changed.
    /// </summary>
    internal static void UpdateTitle()
    {
        if (Current is not { } router || router.titleQueued)
        {
            return;
        }

        if (Scheduler.Updating)
        {
            router.titleQueued = true;
            Scheduler.AfterFlush(router.ApplyTitle);
        }
        else
        {
            router.ApplyTitle();
        }
    }

    private void ApplyTitle()
    {
        titleQueued = false;
        if (Current != this)
        {
            return;
        }

        string? title = null;
        var depth = -1;
        FindTitle(FirstRoot, 0, ref title, ref depth);

        // A page title wins over route titles at its depth and above; among page titles, the deepest, then the one
        // built last (the list starts with it).
        var pageDepth = -2;
        for (var p = LastPageTitle; p is not null; p = p.Before)
        {
            if (p.Value is { } value && p.Depth > pageDepth && p.Depth >= depth)
            {
                title = value;
                pageDepth = p.Depth;
            }
        }

        if (title != lastTitle)
        {
            lastTitle = title;
            history.SetTitle(title);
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

    /// <summary>Navigates to <paramref name="to"/>, pushing a history entry unless <paramref name="replace"/>.</summary>
    public void Navigate(string to, bool replace = false)
    {
        if (to == path.Value)
        {
            return;
        }

        history.Navigate(Href(to), replace);
        path.Value = to;
    }

    /// <summary>
    /// Navigates to <paramref name="to"/> with <paramref name="query"/> added to its query string. Pairs with a
    /// null value are skipped; a name given more than once gives the key several values. Names and values are
    /// encoded.
    /// </summary>
    public void Navigate(string to, (string Name, string? Value)[] query, bool replace = false) =>
        Navigate(QueryString.Append(to, query), replace);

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
    /// The app path of the route named <paramref name="name"/>, with its parameters filled in and encoded:
    /// <c>PathFor("user", ("id", "42"))</c> gives <c>/users/42</c>. Nested routes include their parents' patterns.
    /// Pass the result to <see cref="Navigate(string, bool)"/> or <c>Link</c>.
    /// </summary>
    /// <remarks>
    /// The route is looked up in the tables of the <see cref="Routes"/> built now and in the <c>children:</c> declared
    /// under them, so a table shared by many renders works in each of them. A route in a layout's own
    /// <see cref="Routes"/> is found once that layout is shown; declare it with <c>children:</c> to find it before.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// No route with that name is in a table built now, or the name leads to two different paths.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A parameter has no value, a value names no parameter, or a value is empty or a <c>.</c> or <c>..</c> segment.
    /// </exception>
    public string PathFor(string name, params (string Name, string Value)[] values)
    {
        if (!Names().TryGetValue(name, out var found))
        {
            throw new InvalidOperationException(
                $"No route named '{name}' is in a Routes built now or declared with children: under one. A route in a " +
                "layout's own Routes(...) is found once that layout is shown; declare it with children: to find it before.");
        }

        if (found.Other is { } other)
        {
            throw new InvalidOperationException(
                $"The route name '{name}' leads to two paths, {found.Describe()} and {other.Describe()}: a route declared " +
                "under two parents, or two routes with one name. Create a separate Route, with its own name, for each place.");
        }

        var chain = new List<Route> { found.Route };
        for (var up = found.Parents; up is not null; up = up.Up)
        {
            chain.Add(up.Route);
        }

        // Built once, so each parameter of each pattern in the chain is found without scanning the values.
        var byName = new Dictionary<string, int>(values.Length);
        for (var v = 0; v < values.Length; v++)
        {
            if (values[v].Name is { } valueName)
            {
                byName.TryAdd(valueName, v);
            }
        }

        var sb = new System.Text.StringBuilder();
        var used = new bool[values.Length];
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            chain[i].Pattern.AppendPath(sb, values, byName, used, name);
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
    /// True when a route named <paramref name="name"/> is in a table built now: in a <see cref="Routes"/>, or
    /// declared with <c>children:</c> under a route that is. A route in a layout's own <see cref="Routes"/> counts
    /// once that layout is shown.
    /// </summary>
    public bool HasRoute(string name) => Names().ContainsKey(name);

    // The named routes of the tables built now, made by the first PathFor or HasRoute after a table changes, so a page
    // of links walks the tables once. Dropped rather than updated when an outlet matches again or goes, so it never
    // keeps the routes of a page that is gone. Only PathFor and HasRoute reach the code that fills it.
    private Dictionary<string, NamedRoute>? names;

    // Outlets shown since names was made, folded in by the next PathFor or HasRoute. A new outlet only adds names, so
    // a list whose rows each show a Routes and ask for a path reads each table once, not every table once per row.
    // Linked through RouteOutlet.NextAdded, so it brings in no list code.
    private RouteOutlet? added;

    // Installed by the first PathFor or HasRoute. Outlets reach the names only through it, so an app that never asks
    // for a name keeps none of this code: its outlets only find it null.
    private Action<RouteOutlet>? outletChanged;

    /// <summary>
    /// Called by an outlet each time it matches, and when it goes or is shown somewhere else: its table, or the route
    /// shown in it, may have changed.
    /// </summary>
    internal void OutletChanged(RouteOutlet level) => outletChanged?.Invoke(level);

    private void OnOutletChanged(RouteOutlet level)
    {
        if (level.Counted)
        {
            // Matched again, went or moved: its routes, or the parents of the tables inside it, may differ.
            names = null;
            ClearAdded();
        }
        else if (names is not null)
        {
            // Its first match: it only adds names, so the next lookup adds its table rather than walk every table.
            level.Counted = true;
            level.NextAdded = added;
            added = level;
        }
    }

    // Unlinks each queued outlet, so a live one never holds on to one that is gone.
    private void ClearAdded()
    {
        for (var level = added; level is not null;)
        {
            var next = level.NextAdded;
            level.NextAdded = null;
            level = next;
        }

        added = null;
    }

    private Dictionary<string, NamedRoute> Names()
    {
        if (names is null)
        {
            outletChanged ??= OnOutletChanged;
            ClearAdded();
            names = Tracker.Untracked(() =>
            {
                var found = new Dictionary<string, NamedRoute>();
                AddTables(FirstRoot, null, found);
                return found;
            });
        }
        else if (added is not null)
        {
            // Each outlet's own table only: an outlet inside it was shown after it, so it is queued too.
            var found = names;
            Tracker.Untracked(() =>
            {
                for (var level = added; level is not null; level = level.NextAdded)
                {
                    if (level.IsLive)
                    {
                        AddTable(level, ParentsOf(level), found);
                    }
                }
            });
            ClearAdded();
        }

        return names;
    }

    private static void AddTables(RouteOutlet? first, ParentLink? parents, Dictionary<string, NamedRoute> found)
    {
        for (var level = first; level is not null; level = level.Next)
        {
            if (!level.IsLive)
            {
                continue;
            }

            level.Counted = true;
            AddTable(level, parents, found);
            AddTables(level.FirstInner, InnerParents(level, parents), found);
        }
    }

    private static void AddTable(RouteOutlet level, ParentLink? parents, Dictionary<string, NamedRoute> found)
    {
        // Routes() in a route's page shows that route's declared children, which were walked with it.
        var table = level.GetRoutes();
        if (level.Outer?.ShownRoute is not { } around || table != around.Children)
        {
            for (var i = 0; i < table.Count; i++)
            {
                AddRoute(table[i], parents, found);
            }
        }
    }

    // Outlets in the shown page of a prefix route match the rest of its path; in another page, the same path.
    private static ParentLink? InnerParents(RouteOutlet level, ParentLink? parents) =>
        level.ShownRoute is { Pattern.IsPrefix: true } shown ? new ParentLink(shown, parents) : parents;

    /// <summary>The parents AddTables would give <paramref name="level"/>: one step per outlet around it.</summary>
    private static ParentLink? ParentsOf(RouteOutlet level) =>
        level.Outer is { } outer ? InnerParents(outer, ParentsOf(outer)) : null;

    private static void AddRoute(Route route, ParentLink? parents, Dictionary<string, NamedRoute> found)
    {
        if (route.Name is { } name)
        {
            if (!found.TryGetValue(name, out var known))
            {
                found.Add(name, new NamedRoute(route, parents));
            }
            else if (known.Other is null && !known.SamePath(route, parents))
            {
                // Kept for PathFor to report: matching doesn't need one path per route, so an app that never asks for
                // this name's path can share the route under two parents.
                known.Other = new NamedRoute(route, parents);
            }
        }

        if (route.Children is { } children)
        {
            var under = new ParentLink(route, parents);
            for (var i = 0; i < children.Count; i++)
            {
                AddRoute(children[i], under, found);
            }
        }
    }

    /// <summary>A route's parent, and the parents above it, as one walk of the tables met them.</summary>
    private sealed class ParentLink
    {
        public readonly Route Route;
        public readonly ParentLink? Up;

        public ParentLink(Route route, ParentLink? up)
        {
            Route = route;
            Up = up;
        }
    }

    /// <summary>A named route with the parents it was found under, and another place the name leads to, if any.</summary>
    private sealed class NamedRoute
    {
        public readonly Route Route;
        public readonly ParentLink? Parents;
        public NamedRoute? Other;

        public NamedRoute(Route route, ParentLink? parents)
        {
            Route = route;
            Parents = parents;
        }

        /// <summary>
        /// True when <paramref name="route"/> under <paramref name="parents"/> gives the same path: the same route in
        /// two tables of one shape, or a route built again with the same patterns.
        /// </summary>
        public bool SamePath(Route route, ParentLink? parents)
        {
            if (route.Pattern.Pattern != Route.Pattern.Pattern)
            {
                return false;
            }

            var a = Parents;
            var b = parents;
            while (a is not null && b is not null)
            {
                if (a == b)
                {
                    return true;
                }

                if (a.Route.Pattern.Pattern != b.Route.Pattern.Pattern)
                {
                    return false;
                }

                a = a.Up;
                b = b.Up;
            }

            return a is null && b is null;
        }

        /// <summary>The patterns from the outermost parent down, for an error message: <c>'/a/*' &gt; '/x/*' &gt; '/p'</c>.</summary>
        public string Describe()
        {
            var patterns = new List<string> { "'" + Route.Pattern.Pattern + "'" };
            for (var up = Parents; up is not null; up = up.Up)
            {
                patterns.Add("'" + up.Route.Pattern.Pattern + "'");
            }

            patterns.Reverse();
            return string.Join(" > ", patterns);
        }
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

    private void OnHistoryChanged(string newPath) => path.Value = ToApp(newPath);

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
