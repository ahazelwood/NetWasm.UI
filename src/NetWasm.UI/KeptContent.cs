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
    /// <summary>Notes what the browser forgets when the element leaves the document. Called while it's still there.</summary>
    void HideKept(int id);

    /// <summary>Restores it. <paramref name="page"/>: also the scroll position of the page and of the boxes around the element.</summary>
    void ShowKept(int id, bool page);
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
/// Content that can be put aside, out of the DOM, and shown again with its state: a page of a route with
/// <see cref="Route.KeepAlive"/>, or the content of a key of <see cref="Html.KeepAlive"/>. While put aside, its effects wait (see
/// <see cref="Hold"/>) and what <see cref="Html.OnActivated"/> started is stopped. A hook of the kept content around it:
/// active only while both are shown.
/// </summary>
internal class KeptContent : KeptHook, IDisposable
{
    private static readonly object Key = new();

    private readonly Queue<Effect> held = new();
    private readonly Pause pause;
    private KeptHook? firstHook;
    private KeptHook? lastHook;
    private int hooks;
    private int sweepAt = 16;
    private bool turning;

    /// <summary>The kept content around this one.</summary>
    public readonly KeptContent? Outer;

    /// <summary>The key given to <see cref="Html.KeepAlive"/>.</summary>
    public object? Tag;

    /// <summary>The route whose limit it counts for, or null.</summary>
    public readonly object? Group;

    /// <summary>True when its effects run while it's put aside.</summary>
    public bool RunsHidden;

    public Node? Node;
    public bool Hidden;

    /// <summary>It goes, rather than be put aside or shown again: it failed, is being reloaded, or is past a limit.</summary>
    public bool Goes;

    /// <summary>The store it's in while put aside, and the content put aside before it.</summary>
    public KeptStore? Store;
    public KeptContent? Next;

    public KeptContent(Scope scope, object? group)
        : base(scope)
    {
        Group = group;
        On = true;
        pause = new Pause(this);
        Outer = Around(scope);
        Outer?.Add(this);
        scope.SetContext(Key, this);

        // First in the scope, so disposed last: by then the effects it holds are disposed.
        scope.Register(this);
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
                if (content.Hidden)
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
    public bool IsStale(ref ExceptionDispatchInfo? error)
    {
        if (KeptHooks.Checks is null)
        {
            return false;
        }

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
    /// For a portal, a page title and a leave guard: runs <paramref name="off"/> when the kept content around
    /// <paramref name="place"/> is put aside and <paramref name="on"/> when it's shown again. Nothing happens outside kept content.
    /// </summary>
    public static void Attach(Scope? place, Action? on, Action off)
    {
        if (Around(place) is { } content)
        {
            var hook = new Callback(Scope.Current!, on, off) { On = true };
            content.Add(hook);
            if (!content.Active)
            {
                hook.Turn(false);     // built while put aside (a lazy page whose code arrived)
            }
        }
    }

    // ---- outlets in content outside the router ----

    /// <summary>The router whose outlets are in the content, or null when there are none.</summary>
    public Router? Router;

    /// <summary>
    /// Called with the place of each outlet that is shown. A page takes its outlets with it when it's put aside; content
    /// outside the router leaves them in the router's lists, which then has to hear about it.
    /// </summary>
    public static void Joined(Scope place, Router router)
    {
        for (var content = Around(place); content is not null; content = content.Outer)
        {
            content.Router = router;
        }
    }

    // ---- showing and putting aside ----

    /// <summary>Puts the content aside. The caller takes its node out of the DOM after this.</summary>
    public void Hide()
    {
        // From here an error in it must not take the place of the content shown now: see Fail.
        Scope.ErrorHandler = Fail;
        if (Node is not null)
        {
            (Renderer.Host as IKeepHost)?.HideKept(Node.Id);
        }

        if (Active)
        {
            TurnHooks(false);
        }

        Hidden = true;
        Scope.DrivenBy(pause);
        pause.Start();
    }

    /// <summary>Shows the content again. The caller has put its node back in the DOM.</summary>
    /// <param name="driver">The effect that decides which content is shown.</param>
    /// <param name="page">Whether the page's scroll position is restored too.</param>
    public void Show(Effect driver, bool page)
    {
        Hidden = false;
        Scope.ErrorHandler = null;
        pause.Unschedule();
        Scope.DrivenBy(driver);
        while (held.Count > 0)
        {
            Scheduler.Enqueue(held.Dequeue());
        }

        Scheduler.QueueAfterFlush(() =>
        {
            // Unless it was put aside again, or went, before the DOM caught up.
            if (!Active || Scope.IsDisposed)
            {
                return;
            }

            (Renderer.Host as IKeepHost)?.ShowKept(Node!.Id, page);
            TurnHooks(true);
        });
    }

    // Kept content inside this one, turned as the one around it is.
    protected override void Run(bool on)
    {
        if (!Hidden)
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

    // An error in content that is put aside, with no boundary of its own: the content can't be trusted any more, and
    // the boundary around it holds the content that is shown now, which did nothing wrong. So it goes.
    private void Fail(Exception error)
    {
        if (!Goes)
        {
            Goes = true;
            void Drop() => Store?.Drop(null)?.Throw();     // no store: dropped already
            if (Scheduler.Updating)
            {
                Scheduler.QueueAfterFlush(Drop);     // the effect that threw is still running
            }
            else
            {
                Drop();
            }
        }

        ErrorHandling.Report(error, null);
    }

    public void Dispose()
    {
        pause.Unschedule();
        while (held.Count > 0)
        {
            held.Dequeue().Unschedule();
        }
    }

    // ---- effects ----

    /// <summary>Keeps the effects of content that is put aside waiting: it counts as an effect that is about to run and decides whether they stay. It is never queued, so it never runs.</summary>
    internal sealed class Pause : Effect
    {
        public readonly KeptContent Content;

        public Pause(KeptContent content)
            : base(register: false) => Content = content;

        public void Start() => StartWaiting();
    }

    /// <summary>What the scheduler does with an effect that has to wait: 0 puts it back in the queue, 1 nothing (held here), 2 runs it.</summary>
    public static int Hold(Effect effect)
    {
        var behind = false;     // an effect inside the kept content decides about it, and waits
        for (var scope = effect.Owner; scope is not null; scope = scope.Parent)
        {
            if (scope.WaitingDriver is not { } driver)
            {
                continue;
            }

            if (driver is not Pause { Content: { } content })
            {
                behind = true;
            }
            else if (behind || !(effect is Router.UnloadEffect
                || (KeptHooks.RunsHidden is not null && content.RunsHidden && effect.action?.Target is not (RouteOutlet or KeptStore))))
            {
                content.held.Enqueue(effect);
                return 1;
            }
            else
            {
                behind = false;
            }
        }

        return behind ? 0 : 2;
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

/// <summary>
/// The content an outlet or an <see cref="Html.KeepAlive"/> has put aside, last shown first. That of an outlet is held by
/// the outlet's effect, whose action it wraps, so that an outlet is no bigger in an app that keeps no page. Goes with that effect when the outlet is shown in a new place.
/// </summary>
internal sealed class KeptStore
{
    private readonly Action? action;

    public KeptStore(Action? action) => this.action = action;

    public KeptContent? First;

    /// <summary>What the outlet behind <paramref name="effect"/> has put aside; null when it never did, and for other effects.</summary>
    public static KeptStore? Of(Effect? effect) => effect?.action?.Target as KeptStore;

    /// <summary>The store of a shown outlet, made the first time it puts a page aside.</summary>
    public static KeptStore For(RouteOutlet level)
    {
        var effect = level.effect!;
        if (Of(effect) is { } found)
        {
            return found;
        }

        var store = new KeptStore(effect.action);
        effect.action = store.Run;
        level.FollowTable(store);
        return store;
    }

    private void Run() => action!();

    /// <summary>Adds <paramref name="content"/>, then disposes the content shown longest ago past either limit.</summary>
    public ExceptionDispatchInfo? Add(KeptContent content, int groupLimit, int limit, ExceptionDispatchInfo? error)
    {
        content.Store = this;
        content.Next = First;
        First = content;
        for (var c = First; c is not null; c = c.Next)
        {
            if (c.Goes)
            {
                continue;
            }

            var counts = c.Group == content.Group ? 1 : 0;
            if (limit == 0 || groupLimit < counts)
            {
                c.Goes = true;
            }
            else
            {
                limit--;
                groupLimit -= counts;
            }
        }

        return Drop(error);
    }

    public void Remove(KeptContent content)
    {
        ref var at = ref First;
        while (at != content)
        {
            at = ref at!.Next;
        }

        at = content.Next;
        content.Store = null;
        content.Next = null;
    }

    /// <summary>Takes out and disposes the contents that go (see <see cref="KeptContent.Goes"/>), last shown first.</summary>
    public ExceptionDispatchInfo? Drop(ExceptionDispatchInfo? error)
    {
        // All of them are out before the first is disposed: a cleanup can change this list.
        KeptContent? gone = null;
        KeptContent? lastGone = null;
        ref var at = ref First;
        while (at is { } c)
        {
            if (!c.Goes)
            {
                at = ref c.Next;
                continue;
            }

            at = c.Next;
            c.Store = null;
            c.Next = null;
            if (lastGone is null)
            {
                gone = c;
            }
            else
            {
                lastGone.Next = c;
            }

            lastGone = c;
        }

        for (; gone is not null; gone = gone.Next)
        {
            error = gone.Scope.DisposeAll(error);
        }

        return error;
    }
}

// The key and the content of a KeptRegion. Not Func<object?> and Func<object?, Node>: a Func of any class could be used as
// one of those, so the compiler has to join their code to that of every such Func in the app, which makes it far bigger.
internal delegate object? KeptKey();

internal delegate Node KeptRender(object? key);

/// <summary>Content chosen by a key, kept per key (see <see cref="Html.KeepAlive"/>).</summary>
internal sealed class KeptRegion : Fragment
{
    private readonly KeptKey key;
    private readonly KeptRender render;
    private readonly int limit;

    public KeptRegion(KeptKey key, KeptRender render, int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        this.key = key;
        this.render = render;
        this.limit = limit;
        KeptHooks.Tabs = KeptHooks.InUse ??= new object();
    }

    protected override void Apply(Element parent)
    {
        var owner = Scope.Current;
        var anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);
        var store = new KeptStore(null);
        KeptContent? shown = null;
        _ = new Effect(() =>
        {
            var next = key();
            if (shown is not null && Equals(next, shown.Tag))
            {
                return;
            }

            var self = (Effect)Tracker.Current!;
            Tracker.Untracked(() =>
            {
                ExceptionDispatchInfo? error = null;
                var back = store.First;
                while (back is not null && (back.Goes || !Equals(back.Tag, next)))
                {
                    back = back.Next;
                }

                if (back is not null)
                {
                    store.Remove(back);
                    if (back.IsStale(ref error))
                    {
                        error = back.Scope.DisposeAll(error);
                        back = null;
                    }
                }

                if (shown is { Node: { } node } old)
                {
                    old.Hide();
                    node.Remove();
                    old.Router?.OutletsChanged();
                    error = store.Add(old, int.MaxValue, limit, error);
                }
                else
                {
                    error = shown?.Scope.DisposeAll(error);     // it failed to build
                }

                shown = back;
                if (back is not null)
                {
                    Renderer.InsertBefore(anchor.Id, back.Node!.Id);
                    back.Show(self, page: false);
                    back.Router?.OutletsChanged();
                }
                else
                {
                    var scope = new Scope(owner);
                    scope.DrivenBy(self);
                    shown = new KeptContent(scope, null) { Tag = next };
                    shown.Node = scope.Run(() => render(next));
                    Renderer.InsertBefore(anchor.Id, shown.Node.Id);
                }

                error?.Throw();
            });
        });
    }
}
