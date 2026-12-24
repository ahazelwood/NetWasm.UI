using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>How a navigation started. The names follow the browser's Navigation API.</summary>
public enum NavigationKind
{
    /// <summary><see cref="Router.Navigate(string, bool)"/> or a <c>Link</c> click: adds a history entry.</summary>
    Push,

    /// <summary><see cref="Router.Navigate(string, bool)"/> with <c>replace: true</c>: replaces the current history entry.</summary>
    Replace,

    /// <summary><see cref="Router.Reload"/>: rebuilds the current page. <see cref="NavigationRequest.From"/> and <see cref="NavigationRequest.To"/> are the same.</summary>
    Reload = 2,

    /// <summary>The browser's back or forward button. The URL has already changed; a refusal puts it back.</summary>
    Traverse = 3,
}

/// <summary>Which pages <see cref="Router.Reload"/> rebuilds.</summary>
public enum RouteLevel
{
    /// <summary>The deepest shown page; the layouts around it stay.</summary>
    Page,

    /// <summary>Everything, from the outermost <see cref="Routes"/>.</summary>
    All,
}

/// <summary>A navigation that guards can allow, refuse or redirect. Paths are app paths, with query and hash.</summary>
public sealed class NavigationRequest
{
    private IReadOnlyList<RouteMatch>? toMatch;
    private CancellationTokenSource? cts;
    private Action? cancel;
    private bool cancelled;

    internal NavigationRequest(string from, string to, NavigationKind kind)
    {
        From = from;
        To = to;
        Kind = kind;
    }

    /// <summary>
    /// Cancelled when a newer navigation replaces this one, for an async guard to stop waiting (to close its
    /// dialog, say). Created on first read, so apps whose guards never read it don't include the code behind it.
    /// </summary>
    public CancellationToken CancellationToken
    {
        get
        {
            if (cts is null)
            {
                cts = new CancellationTokenSource();
                cancel = cts.Cancel;
                if (cancelled)
                {
                    cts.Cancel();
                }
            }

            return cts.Token;
        }
    }

    internal void Cancel()
    {
        cancelled = true;
        cancel?.Invoke();
    }

    /// <summary>
    /// The routes <see cref="To"/> matches, outermost first, with their <see cref="Route.Meta"/>, so a guard can check
    /// an access rule before the page is built. Complete for routes declared with <c>children:</c>; a layout's own
    /// <see cref="Routes"/> is followed only while that layout is shown. Empty when nothing matches.
    /// </summary>
    public IReadOnlyList<RouteMatch> ToMatch => toMatch ??= Router.Current?.MatchOf(To) ?? Array.Empty<RouteMatch>();

    /// <summary>The current path.</summary>
    public string From { get; }

    /// <summary>The path the navigation goes to.</summary>
    public string To { get; }

    public NavigationKind Kind { get; }

    /// <summary>Forgets <see cref="ToMatch"/>, so the next read matches again.</summary>
    internal void MatchAgain() => toMatch = null;

    internal string? RedirectTo { get; private set; }

    /// <summary>
    /// Drops this navigation and goes to <paramref name="to"/> instead, once the guard returns. The remaining
    /// guards don't run, and the guard's return value is ignored. The new navigation runs the guards again.
    /// It adds a history entry if this one would have (<see cref="NavigationKind.Push"/>), and replaces the
    /// current entry otherwise. After 20 redirects in a row, the navigation is dropped and reported to <see cref="App.OnError"/>.
    /// </summary>
    public void Redirect(string to) => RedirectTo = to;
}

/// <summary>
/// Runs navigations through guards, reloads and redirects for one <see cref="Router"/>. Created by the first guard,
/// so an app that uses none doesn't include this code.
/// </summary>
internal sealed class NavigationPipeline
{
    private readonly Router router;
    private readonly IHistory history;
    /// <summary>The most redirects in a row before a navigation is dropped as a loop.</summary>
    internal const int MaxRedirects = 20;

    private readonly List<Entry> entries = new();

    // Disposed entries still in the list. A page's guards are disposed together; removing each one with
    // List.Remove would scan the list once per guard, so they are dropped in one pass instead (see Compact).
    private int disposed;
    private Run? pending;
    private int position;

    public NavigationPipeline(Router router, IHistory history)
    {
        this.router = router;
        this.history = history;
        position = ReadPosition();
    }

    public IDisposable Add(Func<NavigationRequest, ValueTask<bool>> guard, RouteOutlet? page)
    {
        var entry = new Entry(this, guard, page);
        if (disposed > entries.Count / 2)
        {
            Compact(); // Pages can add and drop guards without any navigation running.
        }

        entries.Add(entry);
        Scope.Current?.Register(entry);
        if (page is not null && (RouteTables.InUse is not null || KeptHooks.Swap is not null))
        {
            LeaveGuard.Add(entry, page);
        }

        return entry;
    }

    /// <summary>
    /// Starts a navigation: runs the guards that apply, then commits it unless one refuses or redirects, or a
    /// newer one starts. The result says whether it was committed.
    /// </summary>
    /// <param name="to">The address to go to.</param>
    /// <param name="kind">What started the navigation.</param>
    /// <param name="rebuild">For a reload, the pages it rebuilds (from <see cref="Router.ReloadTargets"/>); otherwise null.</param>
    public ValueTask<bool> Start(string to, NavigationKind kind, List<RouteOutlet>? rebuild) => StartChain(to, kind, rebuild, 0, false);

    private ValueTask<bool> StartChain(string to, NavigationKind kind, List<RouteOutlet>? rebuild, int hops, bool traversed)
    {
        // One pass per redirect that guards make synchronously. Redirect ends the chain once Hops reaches
        // MaxRedirects, and each pass adds one hop, so this runs at most MaxRedirects + 1 times.
        var redirected = false;
        while (true)
        {
            var run = Begin(to, kind, rebuild, hops, traversed);
            if (run is null)
            {
                return new ValueTask<bool>(!redirected);
            }

            var done = Continue(run, 0);
            if (run.Next is { } next)
            {
                // A redirected navigation's own result is not this call's: it reports false, as a refusal does.
                redirected = true;
                (to, kind, hops, traversed) = next;
                rebuild = null; // A redirect is a navigation of its own, never a reload.
                continue;
            }

            return redirected ? new ValueTask<bool>(false)
                : done is { } committed ? new ValueTask<bool>(committed) : new ValueTask<bool>(run.Done!.Task);
        }
    }

    /// <summary>Sets up a navigation's guards and makes it the pending one; null when it goes to the current path.</summary>
    private Run? Begin(string to, NavigationKind kind, List<RouteOutlet>? rebuild, int hops, bool traversed)
    {
        var from = router.PeekPath();

        // A back or forward step that was waiting on a guard has already moved the URL away from the app's path.
        // A newer back or forward step moves it again, but any other navigation takes that over: if it goes nowhere
        // or is refused, the URL must be put back just as a refusal of the step would have.
        var moved = Cancel() && kind != NavigationKind.Traverse;
        if (to == from && kind != NavigationKind.Reload)
        {
            if (moved)
            {
                Restore(from); // "Stay" while a back step waits: the app stays, so the URL comes back.
            }
            else
            {
                // A link to the current page, or the browser putting back the URL after a refusal.
                position = ReadPosition();
            }

            // Only a link or call by the app asks for the same-link behaviour. A redirect hop that lands here is a
            // guard saying "stay", which must stay a no-op; it must not reload either, since a reload runs the
            // guards again from hop 0 and a guard that redirects to From would never end.
            if (hops == 0 && kind != NavigationKind.Traverse)
            {
                Router.SameLinkNavigated?.Invoke(router);
            }

            return null;
        }

        var run = new Run(new NavigationRequest(from, to, kind))
        {
            Hops = hops,
            Traversed = traversed || moved || kind == NavigationKind.Traverse,
            Rebuild = rebuild,
        };

        Compact();

        // Leave guards of the pages this navigation disposes, newest (innermost) first, then the app-wide guards.
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Page is { } page && entries[i].Shown && Leaves(page, run))
            {
                run.Guards.Add(entries[i].Guard);
            }
        }

        foreach (var entry in entries)
        {
            if (entry.Page is null)
            {
                run.Guards.Add(entry.Guard);
            }
        }

        pending = run;
        return run;
    }

    private void Compact()
    {
        if (disposed > 0)
        {
            entries.RemoveAll(e => e.Disposed);
            disposed = 0;
        }
    }

    /// <summary>Drops the pending navigation; returns whether it was a back or forward step that had moved the URL.</summary>
    private bool Cancel()
    {
        var run = pending;
        pending = null;
        if (run is null)
        {
            return false;
        }

        run.Request.Cancel();
        run.Done?.TrySetResult(false);
        return run.Traversed;
    }

    /// <summary>Runs the guards from <paramref name="index"/>. Returns whether it committed, or null while a guard is pending.</summary>
    private bool? Continue(Run run, int index)
    {
        var request = run.Request;
        for (var i = index; i < run.Guards.Count; i++)
        {
            ValueTask<bool> result;
            bool allowed;
            try
            {
                result = run.Guards[i](request);
                if (pending != run)
                {
                    return false; // The guard started a navigation of its own, which replaced this one.
                }

                if (!result.IsCompleted && request.RedirectTo is null)
                {
                    run.Done ??= new TaskCompletionSource<bool>();
                    _ = Wait(result, run, i);
                    return null;
                }

                allowed = request.RedirectTo is not null || result.Result;
            }
            catch
            {
                // A guard that throws drops the navigation as a refusal does, so a back or forward step's URL comes
                // back too. If the guard started a navigation of its own first, that one owns the URL now.
                if (pending == run)
                {
                    Refuse(run);
                }
                else
                {
                    Finish(run, false);
                }

                throw;
            }

            if (request.RedirectTo is not null)
            {
                run.Next = Redirect(run); // StartChain's loop runs the next hop.
                return false;
            }

            if (!allowed)
            {
                Refuse(run);
                return false;
            }
        }

        if (Router.Current != router)
        {
            // Another router was installed while a guard waited: this navigation can't commit any more.
            Finish(run, false);
            return false;
        }

        pending = null;
        router.Commit(request, run.Rebuild);
        if (run.Traversed && request.Kind == NavigationKind.Reload)
        {
            // A reload keeps the app's path, so the URL a dropped back or forward step moved comes back. Restoring
            // only now, not when the reload starts, keeps the browser's popstate from cancelling a reload that waits.
            Restore(request.From);
        }
        else
        {
            position = ReadPosition();
        }

        run.Done?.TrySetResult(true);
        return true;
    }

    private async Task Wait(ValueTask<bool> result, Run run, int index)
    {
        bool allowed;
        try
        {
            allowed = await result;
        }
        catch (Exception ex)
        {
            if (pending == run)
            {
                Refuse(run); // A fault or a guard cancelling itself ends the run as a refusal: the URL comes back.
                if (!(ex is OperationCanceledException))
                {
                    ErrorHandling.Report(ex, null);
                }
            }

            return;
        }

        if (pending != run)
        {
            return; // A newer navigation started, or the browser moved on.
        }

        run.Request.MatchAgain(); // A route table may have changed while the guard waited.

        // Nobody awaits this method's task, so an exception from here on (a later guard, the commit, a redirect's
        // next hop) would vanish with it. On the synchronous path the same exception reaches the caller; here it
        // goes to the error boundaries and App.OnError instead.
        try
        {
            Scheduler.Batch(() =>
            {
                if (run.Request.RedirectTo is not null)
                {
                    if (Redirect(run) is { } next)
                    {
                        _ = StartChain(next.To, next.Kind, null, next.Hops, next.Traversed);
                    }
                }
                else if (!allowed)
                {
                    Refuse(run);
                }
                else
                {
                    Continue(run, index + 1);
                    if (run.Next is { } next)
                    {
                        _ = StartChain(next.To, next.Kind, null, next.Hops, next.Traversed);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Finish(run, false);
            ErrorHandling.Report(ex, null);
        }
    }

    private void Finish(Run run, bool committed)
    {
        if (pending == run)
        {
            pending = null;
        }

        run.Done?.TrySetResult(committed);
    }

    // Refuse and Redirect run only for the pending run: Continue and Wait check that right before.
    private void Refuse(Run run)
    {
        Finish(run, false);
        if (run.Traversed)
        {
            Restore(run.Request.From);
        }
    }

    /// <summary>Ends <paramref name="run"/> for its redirect; returns the navigation to start next, or null when the chain stops.</summary>
    private (string To, NavigationKind Kind, int Hops, bool Traversed)? Redirect(Run run)
    {
        Finish(run, false);
        var request = run.Request;
        var to = request.RedirectTo!;
        if (run.Traversed && to == request.From)
        {
            Restore(request.From); // Redirected to where we were: same as a refusal.
            return null;
        }

        if (run.Hops >= MaxRedirects)
        {
            // Guards that keep redirecting (A to B to A…) would never end. Stop, stay where the app is, and report it.
            if (run.Traversed)
            {
                Restore(request.From);
            }

            // Plain concatenation: formatting the count would pull number formatting into every app with guards.
            ErrorHandling.Report(new InvalidOperationException(
                "Navigation guards kept redirecting (20 times in a row, last to '" + to + "'); the navigation was dropped."), null);
            return null;
        }

        return (to, request.Kind == NavigationKind.Push ? NavigationKind.Push : NavigationKind.Replace, run.Hops + 1, run.Traversed);
    }

    /// <summary>
    /// The browser already shows the URL a refused back or forward step went to: step back to the entry we came
    /// from, or replace the URL if the history can't tell where that is. The popstate this causes lands on the
    /// current path and is ignored.
    /// </summary>
    private void Restore(string from)
    {
        try
        {
            var now = ReadPosition();
            if (position >= 0 && now >= 0 && now != position && history is IBrowserHistory h)
            {
                h.Go(position - now);
            }
            else
            {
                history.Navigate(router.Href(from), replace: true);
            }
        }
        catch (Exception ex)
        {
            // The app already stays where it is; only the address bar is off. Callers run this while a guard's own
            // exception is on its way out, or from an unawaited task, so throwing here would replace that error or
            // lose this one. Report it instead, like any other error the navigation can't hand to a caller.
            ErrorHandling.Report(ex, null);
        }
    }

    private int ReadPosition() => history is IBrowserHistory h ? h.Position : -1;

    /// <summary>True when <paramref name="run"/> disposes the page shown by <paramref name="level"/>.</summary>
    private static bool Leaves(RouteOutlet level, Run run)
    {
        if (run.Rebuild is { } rebuild)
        {
            // A reload disposes the pages it rebuilds and every page nested in them.
            for (var l = level; l is not null; l = l.Outer)
            {
                if (rebuild.Contains(l))
                {
                    return true;
                }
            }

            return false;
        }

        return NestedInput(level, run.Request.To) is null;
    }

    /// <summary>
    /// The path the Routes nested in the page shown by <paramref name="level"/> would match if the app were at
    /// <paramref name="target"/>, or null when that navigation would replace the page.
    /// </summary>
    private static string? NestedInput(RouteOutlet level, string target)
    {
        var input = level.Outer is null ? target : NestedInput(level.Outer, target);
        if (input is null)
        {
            return null;
        }

        var route = level.MatchPath(input, out var parameters, out var rest);
        if (route != level.ShownRoute || (route is not null && !parameters.SameAs(level.ShownParams!)))
        {
            return null;
        }

        return level.ShowsPrefix ? rest : input;
    }

    private sealed class Run
    {
        public Run(NavigationRequest request) => Request = request;

        public NavigationRequest Request { get; }

        public List<Func<NavigationRequest, ValueTask<bool>>> Guards { get; } = new();

        /// <summary>For a reload, the levels whose pages it rebuilds.</summary>
        public List<RouteOutlet>? Rebuild { get; init; }

        /// <summary>How many redirects led to this navigation.</summary>
        public int Hops { get; init; }

        /// <summary>
        /// True when the browser's URL has already moved: the chain started with back or forward, or replaced one
        /// that did while it waited on a guard.
        /// </summary>
        public bool Traversed { get; init; }

        /// <summary>The navigation a synchronous redirect starts next, for <see cref="StartChain"/>'s loop.</summary>
        public (string To, NavigationKind Kind, int Hops, bool Traversed)? Next { get; set; }

        /// <summary>Created when a guard answers later, for <see cref="Start"/>'s result.</summary>
        public TaskCompletionSource<bool>? Done { get; set; }
    }

    internal sealed class Entry : IDisposable
    {
        private NavigationPipeline? owner;

        public Entry(NavigationPipeline owner, Func<NavigationRequest, ValueTask<bool>> guard, RouteOutlet? page)
        {
            this.owner = owner;
            Guard = guard;
            Page = page;
            PageScope = page?.pageScope;
        }

        /// <summary>The page the guard was added in; once that page is replaced, the guard doesn't ask.</summary>
        public Scope? PageScope { get; set; }

        /// <summary>The same page, in an app that keeps pages; else null.</summary>
        public RoutePage? In;

        public bool Shown => Page!.pageScope == PageScope && (KeptHooks.Attach is null || In is null || In.IsShown);

        public Func<NavigationRequest, ValueTask<bool>> Guard { get; set; }

        public RouteOutlet? Page { get; }

        public bool Disposed => owner is null;

        public void Dispose()
        {
            if (owner is not null)
            {
                owner.disposed++;
                owner = null;
            }
        }
    }
}
