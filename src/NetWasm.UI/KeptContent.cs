using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;

namespace NetWasm.UI;

/// <summary>What a portal, a page title and a leave guard ask of kept content, without bringing its code along.</summary>
internal static class KeptHooks
{
    /// <summary>
    /// Set once something is kept: runs the second action when the kept content around the given scope is put aside and
    /// the first when it's shown again. Nothing happens outside kept content.
    /// </summary>
    internal static Action<Scope?, Action, Action>? Attach;

    /// <summary>
    /// Set by the first <see cref="Html.KeepAlive"/>: whether an outlet built in the scope is on screen. A page takes its
    /// outlets with it when it's put aside; content outside the router leaves them in the router's lists.
    /// </summary>
    internal static Func<Scope, bool>? Shown;

    /// <summary>Set with <see cref="Shown"/>: called with each outlet that is shown.</summary>
    internal static Action<RouteOutlet, Scope>? Joined;

    /// <summary>What to do with an effect that has to wait (see KeptContent.Hold).</summary>
    internal static Func<Effect, int>? Hold;

    /// <summary>
    /// Set by the first <see cref="Route.KeepAlive"/> or <see cref="RouteOutlet.MaxKeptPages"/> (see
    /// <see cref="KeptPages"/>): takes the shown page away, puts it aside or disposes it, and puts back a page kept for
    /// the route shown now. The page's scope is null after it when a page has to be built.
    /// </summary>
    internal static Func<RouteOutlet, ExceptionDispatchInfo?>? Swap;

    /// <summary>Set with <see cref="Swap"/>: called with a new page's scope in place, before the page is built.</summary>
    internal static Action<RouteOutlet>? Opened;

    /// <summary>Set with <see cref="Swap"/>: disposes the pages an outlet put aside.</summary>
    internal static Func<RouteOutlet, ExceptionDispatchInfo?>? Cleared;
}

/// <summary>Implemented by a DOM host that restores scroll positions and focus: the browser host, through its <c>nwui.keep</c> module.</summary>
internal interface IKeepHost
{
    /// <summary>Notes what the browser forgets when the element leaves the document. Called while it's still there.</summary>
    void HideKept(int id);

    /// <summary>Restores it. <paramref name="page"/>: also the scroll position of the page and of the boxes around the element.</summary>
    void ShowKept(int id, bool page);
}

/// <summary>
/// Content that can be put aside, out of the DOM, and shown again with its state: a page of a route with
/// <see cref="Route.KeepAlive"/>, or the content of a key of <see cref="Html.KeepAlive"/>. While put aside, its effects wait (see
/// <see cref="Hold"/>) and what <see cref="Html.OnActivated"/> started is stopped.
/// </summary>
internal sealed class KeptContent : IDisposable
{
    private static readonly object Key = new();

    private readonly KeptContent? outer;
    private readonly List<Hook> hooks = new();
    private readonly Queue<Effect> held = new();
    private readonly Pause pause;
    private int sweepAt = 16;
    private bool turning;
    private bool failed;

    public readonly Scope Scope;

    /// <summary>What the owner finds it by: its <see cref="RoutePage"/>, or the key given to <see cref="Html.KeepAlive"/>.</summary>
    public readonly object? Tag;

    /// <summary>The route whose limit it counts for, or null.</summary>
    public readonly object? Group;

    /// <summary>True when its effects run while it's put aside.</summary>
    public readonly bool RunsHidden;

    public Node? Node;
    public bool Hidden;

    /// <summary>The store it's in while put aside, and the content put aside before it.</summary>
    public KeptStore? Store;
    public KeptContent? Next;

    public KeptContent(Scope scope, object? tag, object? group, bool runsHidden)
    {
        Scope = scope;
        Tag = tag;
        Group = group;
        RunsHidden = runsHidden;
        pause = new Pause(this);
        if (scope.TryGetContext(Key, out var found))
        {
            outer = (KeptContent)found!;
            outer.Add(new Inner(scope, this));
        }

        scope.SetContext(Key, this);

        // First in the scope, so disposed last: by then the effects it holds are disposed.
        scope.Register(this);
    }

    private bool Active => !Hidden && (outer is null || outer.Active);

    public static void Enable()
    {
        KeptHooks.Hold ??= Hold;
        KeptHooks.Attach ??= Attach;
    }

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
        var content = scope.TryGetContext(Key, out var found) ? (KeptContent)found! : null;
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
        if (Scope.Current is { } scope && scope.TryGetContext(Key, out var found))
        {
            ((KeptContent)found!).Add(new Callback(scope, null, callback) { On = true });
        }
    }

    public static void RefreshIf(Func<bool> stale)
    {
        if (Scope.Current is { } scope && scope.TryGetContext(Key, out var found))
        {
            ((KeptContent)found!).Add(new Check(scope, stale));
        }
    }

    /// <summary>Asked before the content is shown again: whether it has to be built afresh instead.</summary>
    public bool IsStale(ref ExceptionDispatchInfo? error)
    {
        for (var i = 0; i < hooks.Count; i++)
        {
            if (hooks[i] is Check { Scope: { IsDisposed: false } } check)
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

    private static void Attach(Scope? place, Action on, Action off)
    {
        if (place is not null && place.TryGetContext(Key, out var found))
        {
            var content = (KeptContent)found!;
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

    public static bool IsShown(Scope scope)
    {
        for (var content = scope.TryGetContext(Key, out var found) ? (KeptContent)found! : null; content is not null; content = content.outer)
        {
            if (content.Hidden)
            {
                return false;
            }
        }

        return true;
    }

    public static void Joined(RouteOutlet level, Scope scope)
    {
        for (var content = scope.TryGetContext(Key, out var found) ? (KeptContent)found! : null; content is not null; content = content.outer)
        {
            content.Router = level.Router;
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

        if (outer is null || outer.Active)
        {
            Turn(false);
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
            Turn(true);
        });
    }

    private void Turn(bool on)
    {
        turning = true;
        if (on)
        {
            for (var i = 0; i < hooks.Count; i++)
            {
                hooks[i].Turn(true);
            }
        }
        else
        {
            for (var i = hooks.Count - 1; i >= 0; i--)
            {
                hooks[i].Turn(false);
            }
        }

        turning = false;
    }

    private void Add(Hook hook)
    {
        // A list row or a branch in the content can add hooks and go, again and again. Not while Turn walks the list.
        if (hooks.Count >= sweepAt && !turning)
        {
            hooks.RemoveAll(static h => h.Scope.IsDisposed);
            sweepAt = Math.Max(16, hooks.Count * 2);
        }

        hooks.Add(hook);
    }

    // An error in content that is put aside, with no boundary of its own: the content can't be trusted any more, and
    // the boundary around it holds the content that is shown now, which did nothing wrong. So it goes.
    private void Fail(Exception error)
    {
        if (!failed)
        {
            failed = true;
            void Drop()
            {
                if (Store is { } store)     // not dropped already
                {
                    store.Remove(this);
                    Scope.Dispose();
                }
            }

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

    /// <summary>True when its content failed while put aside, so it must not be shown again.</summary>
    public bool Failed => failed;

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
    private static int Hold(Effect effect)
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
            else if (behind || !(effect is Router.UnloadEffect || (content.RunsHidden && effect is not RouteOutlet.OutletEffect)))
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

    private abstract class Hook
    {
        public readonly Scope Scope;
        public bool On;

        protected Hook(Scope scope) => Scope = scope;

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

    /// <summary>Kept content inside this one: active only while both are shown.</summary>
    private sealed class Inner : Hook
    {
        private readonly KeptContent content;

        public Inner(Scope scope, KeptContent content)
            : base(scope)
        {
            this.content = content;
            On = true;
        }

        protected override void Run(bool on)
        {
            if (!content.Hidden)
            {
                content.Turn(on);
            }
        }
    }

    /// <summary>A question for when the content comes back (see <see cref="IsStale"/>); nothing to turn.</summary>
    private sealed class Check : Hook
    {
        public readonly Func<bool> Stale;

        public Check(Scope scope, Func<bool> stale)
            : base(scope) => Stale = stale;

        protected override void Run(bool on)
        {
        }
    }

    private sealed class Callback : Hook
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
    private sealed class Activation : Hook, IDisposable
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

/// <summary>The content an outlet or an <see cref="Html.KeepAlive"/> has put aside, last shown first.</summary>
internal sealed class KeptStore
{
    private KeptContent? first;

    public KeptContent? First => first;

    /// <summary>Adds <paramref name="content"/>, then disposes the content shown longest ago past either limit.</summary>
    public ExceptionDispatchInfo? Add(KeptContent content, int groupLimit, int limit, ExceptionDispatchInfo? error)
    {
        content.Store = this;
        content.Next = first;
        first = content;
        var inGroup = 0;
        var kept = 0;
        return Drop(
            c =>
            {
                if (c.Failed || kept >= limit || (c.Group == content.Group && inGroup >= groupLimit))
                {
                    return true;
                }

                kept++;
                inGroup += c.Group == content.Group ? 1 : 0;
                return false;
            },
            error);
    }

    public void Remove(KeptContent content)
    {
        KeptContent? before = null;
        for (var c = first; c is not null; before = c, c = c.Next)
        {
            if (c == content)
            {
                if (before is null)
                {
                    first = c.Next;
                }
                else
                {
                    before.Next = c.Next;
                }

                c.Store = null;
                c.Next = null;
                return;
            }
        }
    }

    /// <summary>Takes out and disposes the contents that <paramref name="goes"/> picks, asked once each, last shown first.</summary>
    public ExceptionDispatchInfo? Drop(Func<KeptContent, bool> goes, ExceptionDispatchInfo? error)
    {
        // All of them are out before the first is disposed: a cleanup can change this list.
        KeptContent? gone = null;
        KeptContent? lastGone = null;
        KeptContent? before = null;
        for (var c = first; c is not null;)
        {
            var next = c.Next;
            if (goes(c))
            {
                if (before is null)
                {
                    first = next;
                }
                else
                {
                    before.Next = next;
                }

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
            else
            {
                before = c;
            }

            c = next;
        }

        for (; gone is not null; gone = gone.Next)
        {
            error = gone.Scope.DisposeAll(error);
        }

        return error;
    }
}

/// <summary>Content chosen by a key, kept per key (see <see cref="Html.KeepAlive"/>).</summary>
internal sealed class KeptRegion : Fragment
{
    private readonly Func<object?> key;
    private readonly Func<object?, Node> render;
    private readonly int limit;

    public KeptRegion(Func<object?> key, Func<object?, Node> render, int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        this.key = key;
        this.render = render;
        this.limit = limit;
        KeptContent.Enable();
        KeptHooks.Shown ??= KeptContent.IsShown;
        KeptHooks.Joined ??= KeptContent.Joined;
    }

    protected override void Apply(Element parent)
    {
        var owner = Scope.Current;
        var anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);
        var store = new KeptStore();
        KeptContent? shown = null;
        var started = false;
        _ = new Effect(() =>
        {
            var next = key();
            if (started && Equals(next, shown?.Tag))
            {
                return;
            }

            started = true;
            var self = (Effect)Tracker.Current!;
            Tracker.Untracked(() =>
            {
                ExceptionDispatchInfo? error = null;
                KeptContent? back = null;
                for (var c = store.First; c is not null; c = c.Next)
                {
                    if (Equals(c.Tag, next) && !c.Failed)
                    {
                        store.Remove(c);
                        if (c.IsStale(ref error))
                        {
                            error = c.Scope.DisposeAll(error);
                        }
                        else
                        {
                            back = c;
                        }

                        break;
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
                    shown = new KeptContent(scope, next, null, runsHidden: false);
                    shown.Node = scope.Run(() => render(next));
                    Renderer.InsertBefore(anchor.Id, shown.Node.Id);
                }

                error?.Throw();
            });
        });
    }
}
