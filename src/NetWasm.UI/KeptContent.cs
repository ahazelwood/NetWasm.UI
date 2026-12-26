using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;

namespace NetWasm.UI;

/// <summary>
/// What of the kept content an app uses. Objects and not bools: the compiler drops the code behind a reference that
/// nothing sets, so an app carries only the parts it asks for.
/// </summary>
internal static class KeptHooks
{
    /// <summary>Not null once something is kept.</summary>
    internal static object? InUse;

    /// <summary>Not null once a page is kept, by <see cref="Route.KeepAlive"/> or <see cref="RouteOutlet.MaxKeptPages"/>.</summary>
    internal static object? Pages;

    /// <summary>Not null once <see cref="RouteOutlet.MaxKeptPages"/> is set.</summary>
    internal static object? Limits;

    /// <summary>Not null once <see cref="Route.RunWhileHidden"/> is called.</summary>
    internal static object? RunsHidden;

    /// <summary>Not null once <see cref="Html.RefreshIf"/> is called.</summary>
    internal static object? Checks;
}

/// <summary>Implemented by a DOM host that restores scroll positions and focus: the browser host, through its <c>nwui.keep</c> module.</summary>
internal interface IKeepHost
{
    /// <summary>
    /// With <paramref name="step"/> 0, notes what the browser forgets when the element leaves the document: called while
    /// it's still there. With 1, restores it, and with 2 also the scroll position of the page and of the boxes around it.
    /// </summary>
    void Keep(int id, int step);
}

/// <summary>Something kept content turns off when it's put aside and on again when it's shown.</summary>
internal abstract class KeptHook
{
    public readonly Scope Scope;
    public bool On;

    // Its neighbours in the content's list. Not a generic list, whose code the app would carry for this alone.
    public KeptHook? Before;
    public KeptHook? After;

    protected KeptHook(Scope scope) => Scope = scope;

    public void Turn(bool on)
    {
        if (On != on && !Scope.IsDisposed)
        {
            On = on;
            Run(on);
        }
    }

    protected abstract void Run(bool on);
}

/// <summary>
/// The content of a page that can be put aside, out of the DOM, and shown again with its state (see
/// <see cref="Route.KeepAlive"/>). While put aside, its effects wait (see <see cref="Hold"/>) and what
/// <see cref="Html.OnActivated"/> started is stopped. A hook of the kept content around it: active only while both are
/// shown.
/// </summary>
internal sealed class KeptContent : KeptHook
{
    private static readonly object Key = new();

#if NWUI_ISOLATED
    // Per server render (see RenderState).
    private static ref KeptContent? First => ref RenderState.Current.KeptFirst;

    private static Queue<Effect> Held => RenderState.Current.KeptEffects;
#else
    // All content put aside, last shown first, whichever outlet it belongs to: one list needs no code to find the lists.
    private static KeptContent? First;

    // The effects that wait for content put aside. One queue for all of it: see Sweep.
    private static readonly Queue<Effect> Held = new();
#endif

    private KeptHook? firstHook;
    private KeptHook? lastHook;
    private int hooks;
    private int sweepAt = 16;
    private bool turning;

    /// <summary>The kept content around this one.</summary>
    public readonly KeptContent? Outer;

    /// <summary>The outlet it belongs to.</summary>
    public readonly object Place;

    /// <summary>The route it's a page of, whose <see cref="Limit"/> it counts for, and that route's parameters.</summary>
    public readonly Route Route;
    public readonly RouteParams Params;

    /// <summary>The most contents of its route put aside.</summary>
    public int Limit;

    /// <summary>For the page of a prefix route: the rest of the path, which the outlets in it match.</summary>
    public Signal<string>? Remainder;

    public Node? Node;

    private bool goes;
    private bool wholePage;
    private KeptContent? next;

    public KeptContent(Scope scope, object place, Route route, RouteParams parameters)
        : base(scope)
    {
        Place = place;
        Route = route;
        Params = parameters;
        On = true;
        Outer = Around(scope);
        Outer?.Add(this);
        scope.SetContext(Key, this);
    }

    /// <summary>
    /// It goes, rather than be put aside or shown again: it failed, is being reloaded, is past a limit, or the place it
    /// belongs to went. Disposed by the next <see cref="Sweep"/>.
    /// </summary>
    public bool Goes
    {
        get => goes || Scope.IsDisposed;
        set => goes = value;
    }

    /// <summary>The kept content whose scope <paramref name="scope"/> is, or null.</summary>
    public static KeptContent? Of(Scope? scope) =>
        scope is not null && scope.TryGetLocalContext(Key, out var found) ? (KeptContent)found! : null;

    /// <summary>The kept content of <paramref name="place"/> that <paramref name="scope"/> is in, or null.</summary>
    public static KeptContent? In(object? place, Scope? scope)
    {
        var content = Around(scope);
        while (content is not null && content.Place != place)
        {
            content = content.Outer;
        }

        return content;
    }

    /// <summary>The innermost kept content <paramref name="scope"/> is in, or null.</summary>
    public static KeptContent? Around(Scope? scope) =>
        scope is not null && scope.TryGetContext(Key, out var found) ? (KeptContent)found! : null;

    /// <summary>True while neither it nor any kept content around it is put aside.</summary>
    private bool Active
    {
        get
        {
            for (var content = this; content is not null; content = content.Outer)
            {
                if (content.Scope.Paused)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>False when <paramref name="scope"/> is in kept content that is put aside.</summary>
    public static bool IsShown(Scope? scope) => Around(scope) is null or { Active: true };

    // ---- what the content asks for ----

    public static void OnActivated(Action<bool> callback)
    {
        if (Scope.Current is not { } scope)
        {
            Lifecycle.OnMount(() => callback(false));
            return;
        }

        // Outside kept content it's shown once, but in a scope of its own all the same: OnCleanup in the callback has
        // to work in both places.
        var content = Around(scope);
        var hook = new Activation(scope, callback);
        scope.Register(hook);
        content?.Add(hook);

        // The first time: once the content is in the DOM.
        Lifecycle.OnMount(() =>
        {
            if (content is null || content.Active)
            {
                hook.Turn(true);
            }
        });
    }

    public static void OnDeactivated(Action callback)
    {
        if (Around(Scope.Current) is { } content)
        {
            content.Add(new Callback(Scope.Current!, null, callback) { On = true });
        }
    }

    public static void RefreshIf(Func<bool> stale)
    {
        if (Around(Scope.Current) is { } content)
        {
            KeptHooks.Checks ??= new object();
            content.Add(new Check(Scope.Current!, stale));
        }
    }

    /// <summary>Asked before the content is shown again: whether it has to be built afresh instead.</summary>
    private bool IsStale(ref ExceptionDispatchInfo? error)
    {
        for (var hook = firstHook; hook is not null; hook = hook.After)
        {
            if (hook is Check { Scope: { IsDisposed: false } } check)
            {
                try
                {
                    if (check.Stale())
                    {
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    // It can't tell, so the content isn't trusted; the error comes out once the new one is shown.
                    error ??= ExceptionDispatchInfo.Capture(ex);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// For a portal, a page title and a leave guard: runs <paramref name="off"/> when the content being built is put aside
    /// and <paramref name="on"/> when it's shown again. Nothing happens outside kept content.
    /// </summary>
    public static void Attach(Action? on, Action off)
    {
        if (Around(Scope.Current) is { } content)
        {
            var hook = new Callback(Scope.Current!, on, off) { On = true };
            content.Add(hook);
            if (!content.Active)
            {
                hook.Turn(false);     // built while put aside (a lazy page whose code arrived)
            }
        }
    }

    // ---- showing and putting aside ----

    /// <summary>Called with content about to leave the DOM, before it does.</summary>
    public static void Leaving(Scope? scope, Node node)
    {
        if (Of(scope) is { Goes: false })
        {
            (Renderer.Host as IKeepHost)?.Keep(node.Id, 0);
        }
    }

    /// <summary>
    /// Takes the content kept for a set of parameters out of the list; null when there is none, or when it's stale and
    /// goes with the next <see cref="Sweep"/>.
    /// </summary>
    public static KeptContent? Take(object place, Route route, RouteParams parameters, ref ExceptionDispatchInfo? error)
    {
        for (var c = First; c is not null; c = c.next)
        {
            if (c.Place == place && c.Route == route && !c.Goes && c.Params.SameAs(parameters))
            {
                // Asked while it's in the list: the question is the app's code and can have kept pages removed.
                if (KeptHooks.Checks is not null && c.IsStale(ref error))
                {
                    c.goes = true;
                }

                if (c.Goes)
                {
                    return null;
                }

                ref var at = ref First;
                while (at != c)
                {
                    at = ref at!.next;
                }

                at = c.next;
                c.Scope.Paused = false;
                return c;
            }
        }

        return null;
    }

    /// <summary>
    /// Puts the content of <paramref name="scope"/> aside, or disposes it when it isn't kept or goes, then disposes what
    /// is past a limit. Its node is out of the DOM; null when it failed to build.
    /// </summary>
    public static ExceptionDispatchInfo? Leave(Scope? scope, Node? node, int limit, ExceptionDispatchInfo? error)
    {
        if (node is not null && Of(scope) is { Goes: false } content)
        {
            content.Node = node;

            // From here its effects wait, and an error in it must not take the place of the content shown now.
            var active = content.Active;
            content.Scope.Paused = true;
            if (active)
            {
                content.TurnHooks(false);
            }

            content.next = First;
            First = content;
            var ofRoute = content.Limit;
            for (var c = content; c is not null; c = c.next)
            {
                if (c.Place == content.Place && !c.Goes && ((c.Route == content.Route && --ofRoute < 0) || --limit < 0))
                {
                    c.goes = true;
                }
            }
        }
        else if (scope is not null)
        {
            error = scope.DisposeAll(error);
        }

        return Sweep(error);
    }

    /// <summary>Has the contents of <paramref name="place"/>, or of any, go: those of <paramref name="route"/>, or all.</summary>
    public static void Mark(object? place, Route? route)
    {
        for (var c = First; c is not null; c = c.next)
        {
            c.goes |= (place is null || c.Place == place) && (route is null || c.Route == route);
        }
    }

    /// <summary>Has the contents of <paramref name="place"/> go whose route isn't in <paramref name="table"/>, <paramref name="shown"/> too.</summary>
    public static void MarkMissing(object place, IReadOnlyList<Route> table, KeptContent? shown)
    {
        if (First is null && shown is null)
        {
            return;
        }

        // Not a HashSet: every app has this Dictionary already (a scope's contexts), and a HashSet is code of its own.
        var known = new Dictionary<object, object?>();
        for (var i = 0; i < table.Count; i++)
        {
            known[table[i]] = null;
        }

        for (var c = First; c is not null; c = c.next)
        {
            c.goes |= c.Place == place && !known.TryGetValue(c.Route, out _);
        }

        if (shown is not null)
        {
            shown.goes |= !known.TryGetValue(shown.Route, out _);
        }
    }

    /// <summary>Disposes the contents put aside that go, then lets the effects held for any of them try again.</summary>
    public static ExceptionDispatchInfo? Sweep(ExceptionDispatchInfo? error)
    {
        // All of them are out of the list before the first is disposed: a cleanup can change it.
        KeptContent? gone = null;
        ref var at = ref First;
        while (at is { } c)
        {
            if (c.Goes)
            {
                at = c.next;
                c.next = gone;
                gone = c;
            }
            else
            {
                at = ref c.next;
            }
        }

        for (; gone is not null; gone = gone.next)
        {
            error = gone.Scope.DisposeAll(error);
        }

        // One in content that is shown again now runs, and the scheduler holds the others again: a short look at each,
        // once for a page change. A queue for each content would be more code than that is worth.
        while (Held.Count > 0)
        {
            Scheduler.Enqueue(Held.Dequeue());
        }

        return error;
    }

    /// <summary>Has the content turned on once the DOM shows it. The caller has put its node back.</summary>
    /// <param name="wholePage">Whether the page's scroll position is restored too.</param>
    public void Show(bool wholePage)
    {
        this.wholePage = wholePage;
        Scheduler.QueueAfterFlush(Shown);
    }

    private void Shown()
    {
        // Unless it was put aside again, or went, before the DOM caught up.
        if (Active && !Scope.IsDisposed)
        {
            (Renderer.Host as IKeepHost)?.Keep(Node!.Id, wholePage ? 2 : 1);
            TurnHooks(true);
        }
    }

    // Kept content inside this one, turned as the one around it is.
    protected override void Run(bool on)
    {
        if (!Scope.Paused)
        {
            TurnHooks(on);
        }
    }

    // Off in reverse order, as a scope disposes.
    private void TurnHooks(bool on)
    {
        turning = true;
        for (var hook = on ? firstHook : lastHook; hook is not null; hook = on ? hook.After : hook.Before)
        {
            hook.Turn(on);
        }

        turning = false;
    }

    private void Add(KeptHook hook)
    {
        // A list row or a branch in the content can add hooks and go, again and again. Not while TurnHooks walks the list.
        if (hooks >= sweepAt && !turning)
        {
            for (var h = firstHook; h is not null; h = h.After)
            {
                if (h.Scope.IsDisposed)
                {
                    hooks--;
                    if (h.Before is null)
                    {
                        firstHook = h.After;
                    }
                    else
                    {
                        h.Before.After = h.After;
                    }

                    if (h.After is null)
                    {
                        lastHook = h.Before;
                    }
                    else
                    {
                        h.After.Before = h.Before;
                    }
                }
            }

            // At least as many again have to be added before the next walk.
            sweepAt = Math.Max(16, hooks * 2);
        }

        hooks++;
        hook.Before = lastHook;
        if (lastHook is null)
        {
            firstHook = hook;
        }
        else
        {
            lastHook.After = hook;
        }

        lastHook = hook;
    }

    /// <summary>Clears all state. Intended for tests.</summary>
    internal static void Reset()
    {
        First = null;
        Held.Clear();
    }

    // ---- effects ----

    /// <summary>
    /// What the scheduler does with an effect in a scope that is put aside, or whose own effect waits: 0 puts it back in
    /// the queue, 1 nothing (held here), 2 runs it.
    /// </summary>
    public static int Hold(Effect effect)
    {
        var what = WaitsFor(effect);
        if (what == 1)
        {
            Held.Enqueue(effect);
        }

        return what;
    }

    private static int WaitsFor(Effect effect)
    {
        for (var scope = effect.Owner; scope is not null; scope = scope.Parent)
        {
            if (scope.Paused)
            {
                // An outlet in it waits also in a page that runs: the path it would follow is another page's.
                if (!(effect is Router.UnloadEffect
                    || (KeptHooks.RunsHidden is not null && Of(scope)!.Route.RunsHidden && effect.action?.Target is not RouteOutlet)))
                {
                    return 1;
                }
            }
            else if (scope.WaitingDriver is { } driver)
            {
                // It may go with what that one decides, so it waits where that one does.
                return WaitsFor(driver) & 1;
            }
        }

        return 2;
    }

    // ---- hooks ----

    /// <summary>A question for when the content comes back (see <see cref="IsStale"/>); nothing to turn.</summary>
    private sealed class Check : KeptHook
    {
        public readonly Func<bool> Stale;

        public Check(Scope scope, Func<bool> stale)
            : base(scope) => Stale = stale;

        protected override void Run(bool on)
        {
        }
    }

    private sealed class Callback : KeptHook
    {
        private readonly Action? on;
        private readonly Action off;

        public Callback(Scope scope, Action? on, Action off)
            : base(scope)
        {
            this.on = on;
            this.off = off;
        }

        protected override void Run(bool active)
        {
            if ((active ? on : off) is { } action)
            {
                Lifecycle.Invoke(action, Scope);
            }
        }
    }

    /// <summary>An OnActivated callback: what it starts belongs to a scope of its own, disposed when the content is put aside.</summary>
    private sealed class Activation : KeptHook, IDisposable
    {
        private readonly Action<bool> callback;
        private Scope? active;
        private bool returning;

        public Activation(Scope scope, Action<bool> callback)
            : base(scope) => this.callback = callback;

        protected override void Run(bool on) => Lifecycle.Invoke(on ? Start : Dispose, Scope);

        // Detached: a page shown again and again would otherwise collect its old scopes.
        private void Start()
        {
            var before = returning;
            returning = true;
            (active = Scope.Detached(Scope)).Run(() => callback(before));
        }

        public void Dispose()
        {
            var scope = active;
            active = null;
            scope?.Dispose();
        }
    }
}
