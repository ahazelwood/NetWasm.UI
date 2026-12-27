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

    /// <summary>Not null once there is an <see cref="Html.KeepAlive"/>.</summary>
    internal static object? Tabs;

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

/// <summary>
/// Something kept content turns off when it's put aside and on again when it's shown, or a callback for that. It observes
/// each kept content around it, as an effect observes a signal, but turns at once rather than being queued.
/// </summary>
internal class KeptHook : Computation
{
    private readonly KeptContent? content;
    private readonly Scope scope;
    private readonly Action? turnOn;
    private readonly Action? turnOff;
    private bool on;

    /// <summary>For <paramref name="content"/>, and disposed with <paramref name="scope"/>; without content, it's always shown.</summary>
    public KeptHook(Scope scope, KeptContent? content, Action? turnOn, Action? turnOff, bool on)
    {
        this.scope = scope;
        this.turnOn = turnOn;
        this.turnOff = turnOff;
        this.on = on;
        this.content = content;
        for (var c = content; c is not null; c = c.Outer)
        {
            Link(c);
        }

        scope.Register(this);
    }

    /// <summary>Turns when the content was put aside or shown since the last time.</summary>
    internal override void MarkDirty()
    {
        var active = content is null || content.Active;
        if (active != on && !IsDisposed)
        {
            on = active;
            if (Callback(active) is { } callback)
            {
                Lifecycle.Invoke(callback, scope);
            }
        }
    }

    protected virtual Action? Callback(bool on) => on ? turnOn : turnOff;

    public override void Dispose()
    {
        // One made in an OnActivated callback goes as the content is put aside, and is still to hear of that.
        if (on)
        {
            MarkDirty();
        }

        base.Dispose();
    }
}

/// <summary>
/// Content that can be put aside, out of the DOM, and shown again with its state: a page of a route with
/// <see cref="Route.KeepAlive"/>, or what <see cref="Html.KeepAlive"/> shows for a key. While put aside, its effects wait (see <see cref="Hold"/>) and what
/// <see cref="Html.OnActivated(Action)"/> started is stopped. Its hooks observe it, and the kept content around it.
/// </summary>
internal sealed class KeptContent : SourceNode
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

    public readonly Scope Scope;

    /// <summary>The kept content around this one.</summary>
    public readonly KeptContent? Outer;

    /// <summary>The outlet or the <see cref="Html.KeepAlive"/> it belongs to.</summary>
    public readonly object Place;

    /// <summary>The route it's a page of; null for <see cref="Html.KeepAlive"/>.</summary>
    public readonly Route? Route;

    /// <summary>What it's kept for: the route's parameters, or the key.</summary>
    public readonly object? Tag;

    /// <summary>The most contents of its route put aside.</summary>
    public int Limit;

    /// <summary>For the page of a prefix route: the rest of the path, which the outlets in it match.</summary>
    public Signal<string>? Remainder;

    public Node? Node;

    private bool goes;
    private bool wholePage;
    private KeptContent? next;

    public KeptContent(Scope scope, object place, Route? route, object? tag)
    {
        Scope = scope;
        Place = place;
        Route = route;
        Tag = tag;
        Outer = Around(scope);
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
    public bool Active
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
        // to work in both places. The first time is once the content is in the DOM.
        Lifecycle.OnMount(new Activation(scope, Around(scope), callback).MarkDirty);
    }

    public static void OnDeactivated(Action callback)
    {
        if (Around(Scope.Current) is { } content)
        {
            _ = new KeptHook(Scope.Current!, content, null, callback, content.Active);
        }
    }

    public static void RefreshIf(Func<bool> stale)
    {
        if (Around(Scope.Current) is { } content)
        {
            KeptHooks.Checks ??= new object();
            _ = new Check(Scope.Current!, content, stale);
        }
    }

    /// <summary>Asked before the content is shown again: whether it has to be built afresh instead.</summary>
    private bool IsStale(ref ExceptionDispatchInfo? error)
    {
        for (var i = 0; i < Observers.Count; i++)
        {
            // Not those of kept content inside this one, which observe it too.
            if (Observers.Item(i) is Check check && check.Content == this)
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
    /// For a portal, a page title, a leave guard and an outlet: runs <paramref name="off"/> when the kept content around
    /// <paramref name="place"/> is put aside and <paramref name="on"/> when it's shown again. Nothing happens outside kept
    /// content.
    /// </summary>
    public static void Attach(Scope? place, Action? on, Action off)
    {
        if (Around(place) is { } content)
        {
            // Off at once when it's built while put aside (a lazy page whose code arrived).
            new KeptHook(Scope.Current!, content, on, off, on: true).MarkDirty();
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
    /// Takes the content kept for a set of parameters or a key out of the list; null when there is none, or when it's stale and
    /// goes with the next <see cref="Sweep"/>.
    /// </summary>
    public static KeptContent? Take(object place, Route? route, object? tag, ref ExceptionDispatchInfo? error)
    {
        for (var c = First; c is not null; c = c.next)
        {
            if (c.Place == place && c.Route == route && !c.Goes && Same(c.Tag, tag))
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

    // Only a page's tag is RouteParams, which an app without kept pages may not have the code to compare.
    private static bool Same(object? a, object? b) =>
        KeptHooks.Pages is not null && a is RouteParams parameters ? parameters.SameAs((RouteParams)b!) : ((KeptKey)a!).Is((KeptKey)b!);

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
            content.Scope.Paused = true;
            content.Notify();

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

    /// <summary>Has the pages of the outlet <paramref name="place"/>, or of any, go: those of <paramref name="route"/>, or all.</summary>
    public static void Mark(object? place, Route? route)
    {
        for (var c = First; c is not null; c = c.next)
        {
            c.goes |= c.Route is not null && (place is null || c.Place == place) && (route is null || c.Route == route);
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
            c.goes |= c.Place == place && !known.TryGetValue(c.Route!, out _);
        }

        if (shown is not null)
        {
            shown.goes |= !known.TryGetValue(shown.Route!, out _);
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
            try
            {
                (Renderer.Host as IKeepHost)?.Keep(Node!.Id, wholePage ? 2 : 1);
            }
            finally
            {
                // Also when the browser part fails: the content is shown, and its OnActivated has to run.
                Notify();
            }
        }
    }

    /// <summary>Clears all state. Intended for tests.</summary>
    internal static void Reset()
    {
        First = null;
        Held.Clear();
    }

    /// <summary>
    /// Where the search for the boundary of an error starts. Null when the error comes from content that is put aside,
    /// with no boundary of its own: that content can't be trusted any more, so it goes, and the boundary around it holds
    /// the content shown now, which did nothing wrong.
    /// </summary>
    public static Scope? Failed(Scope? owner)
    {
        for (var scope = owner; scope is not null && (scope.ErrorHandler is null || scope.IsDisposed); scope = scope.Parent)
        {
            if (scope is { Paused: true, IsDisposed: false })
            {
                Of(scope)!.Goes = true;
                return null;
            }
        }

        return owner;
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
                    || (KeptHooks.RunsHidden is not null && Of(scope)!.Route is { RunsHidden: true } && effect.action?.Target is not RouteOutlet)))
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
        public readonly KeptContent Content;
        public readonly Func<bool> Stale;

        public Check(Scope scope, KeptContent content, Func<bool> stale)
            : base(scope, content, null, null, on: true)
        {
            Content = content;
            Stale = stale;
        }
    }

    /// <summary>An OnActivated callback: what it starts belongs to a scope of its own, disposed when the content is put aside.</summary>
    private sealed class Activation : KeptHook
    {
        private readonly Scope scope;
        private readonly Action<bool> callback;
        private Scope? active;
        private bool returning;

        public Activation(Scope scope, KeptContent? content, Action<bool> callback)
            : base(scope, content, null, null, on: false)
        {
            this.scope = scope;
            this.callback = callback;
        }

        protected override Action? Callback(bool on) => on ? Start : Stop;

        // Detached: a page shown again and again would otherwise collect its old scopes.
        private void Start()
        {
            var before = returning;
            returning = true;
            (active = Scope.Detached(scope)).Run(() => callback(before));
        }

        private void Stop()
        {
            var started = active;
            active = null;
            started?.Dispose();
        }

        public override void Dispose()
        {
            base.Dispose();
            Stop();
        }
    }
}

/// <summary>Content chosen by a key, kept per key (see <see cref="Html.KeepAlive"/>).</summary>
/// <remarks>
/// The key and its content come from overrides, not from delegates that return an object: such a delegate could call any
/// function of the app that takes nothing and returns a class, and the compiler would then inline none of those.
/// </remarks>
internal sealed class KeptRegion<TKey> : KeptRegion
{
    private readonly Func<TKey> key;
    private readonly Func<TKey, Node> render;

    public KeptRegion(Func<TKey> key, Func<TKey, Node> render, int limit)
        : base(limit)
    {
        this.key = key;
        this.render = render;
    }

    protected override KeptKey Key() => new KeptKey<TKey>(key());

    protected override Node Build(KeptKey key) => render(((KeptKey<TKey>)key).Value);
}

/// <summary>What an <see cref="Html.KeepAlive"/> keeps a content for.</summary>
/// <remarks>Not the key itself as an object: an enum stored so has the compiler keep the code that formats enums, about 5 KB.</remarks>
internal abstract class KeptKey
{
    public abstract bool Is(KeptKey other);
}

/// <inheritdoc/>
internal sealed class KeptKey<TKey> : KeptKey
{
    public readonly TKey Value;

    public KeptKey(TKey value) => Value = value;

    public override bool Is(KeptKey other) => EqualityComparer<TKey>.Default.Equals(Value, ((KeptKey<TKey>)other).Value);
}

/// <summary>The part of <see cref="KeptRegion{TKey}"/> that is the same for every type of key.</summary>
internal abstract class KeptRegion : Fragment
{
    private readonly int limit;

    protected KeptRegion(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        this.limit = limit;
        KeptHooks.Tabs = KeptHooks.InUse ??= new object();
    }

    protected abstract KeptKey Key();

    protected abstract Node Build(KeptKey key);

    protected override void Apply(Element parent) => new View(this).Show(parent);

    // One for each place it's shown in, with what closures would hold.
    private sealed class View
    {
        private readonly KeptRegion region;
        private readonly Scope? owner = Scope.Current;
        private readonly Anchor anchor = new();
        private KeptContent? shown;
        private Effect? effect;
        private KeptKey? next;

        public View(KeptRegion region) => this.region = region;

        public void Show(Element parent)
        {
            Renderer.AppendChild(parent.Id, anchor.Id);
            _ = new Effect(Sync);
        }

        private void Sync()
        {
            next = region.Key();
            if (shown is null || !next.Is((KeptKey)shown.Tag!))
            {
                effect = (Effect)Tracker.Current!;
                Tracker.Untracked(Swap);
            }
        }

        private void Swap()
        {
            // Null when it failed to build.
            if (shown?.Node is { } node)
            {
                KeptContent.Leaving(shown.Scope, node);
                node.Remove();
            }

            ExceptionDispatchInfo? error = null;
            var back = KeptContent.Take(this, null, next, ref error);
            error = KeptContent.Leave(shown?.Scope, shown?.Node, region.limit, error);
            shown = back;
            if (back is null)
            {
                var scope = new Scope(owner);
                scope.DrivenBy(effect!);
                shown = new KeptContent(scope, this, null, next) { Limit = int.MaxValue };
                shown.Node = scope.Run(Build);
            }

            Renderer.InsertBefore(anchor.Id, shown!.Node!.Id);
            back?.Show(wholePage: false);
            error?.Throw();
        }

        private Node Build() => region.Build(next!);
    }
}
