using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Owns computations and other disposables created while it is the current owner.
/// Disposing a scope disposes everything created inside it, which is how conditional
/// and list rendering tear down their subtrees without any runtime reflection.
/// Scopes form a tree (via <see cref="Parent"/>) that <see cref="Context{T}"/> lookups walk.
/// </summary>
public sealed class Scope : IDisposable
{
    // What the scope disposes, in registration order: the first inline (most scopes, such as a list row's, own
    // one thing), the rest in an array that exists only from the second on.
    private IDisposable? first;
    private IDisposable[]? owned;
    private int ownedCount;
    private Dictionary<object, object?>? contexts;
    private bool disposed;

    // A component's or list row's scope: see LifetimeOwner.
    private bool ownsHandlerWork;

    /// <summary>The content is put aside (see <see cref="KeptContent"/>): its effects wait, and its errors are its own.</summary>
    internal bool Paused;

    /// <summary>Creates a scope owned by the current owner, if any.</summary>
    public Scope()
        : this(Tracker.CurrentOwner)
    {
    }

    /// <summary>Creates a scope owned by an explicit parent (or a root scope when <paramref name="parent"/> is null).</summary>
    public Scope(Scope? parent)
        : this(parent, register: true)
    {
    }

    private Scope(Scope? parent, bool register)
    {
        Parent = parent;
        Region = parent?.Region;
        if (register)
        {
            parent?.Register(this);
        }
    }

    /// <summary>
    /// A scope that sees <paramref name="parent"/>'s context but is not disposed by it. The caller owns
    /// its lifetime; used for list items, which come and go long before their parent is disposed.
    /// </summary>
    internal static Scope Detached(Scope? parent) => new(parent, register: false);

    /// <summary>A detached scope for one list row (see <see cref="Detached"/> and <see cref="LifetimeOwner"/>).</summary>
    internal static Scope ForRow(Scope? list)
    {
        var scope = new Scope(list, register: false);
        scope.ownsHandlerWork = true;
        return scope;
    }

    /// <summary>
    /// Marks the scope as a component's (list rows' are made by <see cref="ForRow"/>), as opposed to the scope of a
    /// branch inside one (<c>When</c>, <c>Show</c>, <c>Dynamic</c>, an error boundary, a route, a provider): see
    /// <see cref="LifetimeOwner"/>.
    /// </summary>
    internal void OwnHandlerWork() => ownsHandlerWork = true;

    /// <summary>
    /// The scope that owns what an event handler or <c>OnMount</c> running in this scope adds with a lifetime of its
    /// own (a document listener): the nearest component's or list row's scope, from this one up, or else the topmost.
    /// Not the branch the handler's element was built in: a handler that hides its own branch (an "Edit" button that
    /// shows an editor and listens for a click outside it) must not lose what it adds when the branch goes.
    /// </summary>
    internal Scope LifetimeOwner
    {
        get
        {
            var s = this;
            while (!s.ownsHandlerWork && s.Parent is { } parent)
            {
                s = parent;
            }

            return s;
        }
    }

    /// <summary>
    /// What ends work that the running code starts and no build or effect run owns (a timer, a channel subscription, a
    /// document listener): from an event handler, or a timer or channel callback, the component or list row of its
    /// scope (<see cref="LifetimeOwner"/>), so the work outlives a branch the handler hides; from <c>OnMount</c>, the
    /// scope that called it, as when building. Null outside all of these. Callers check for a build or effect first.
    /// </summary>
    internal static Scope? HandlerLifetime
    {
        get
        {
            var handler = Tracker.HandlerOwner;
            return handler is null || Lifecycle.Mounting == handler ? handler : handler.LifetimeOwner;
        }
    }

    /// <summary>This scope, or its nearest ancestor that is not disposed (null if none).</summary>
    internal Scope? Live
    {
        get
        {
            var s = this;
            while (s is { disposed: true })
            {
                s = s.Parent;
            }

            return s;
        }
    }

    internal static Scope? Current => Tracker.CurrentOwner;

    /// <summary>
    /// Where context and service lookups (<c>Use</c>, <c>Inject</c>) start: the current owner while building; inside
    /// an effect (reactive text and attributes, <c>When</c> conditions, an <see cref="Effect"/>), the scope the effect
    /// was created in; in an event handler or timer callback, the scope that added it. Effects run with no current owner
    /// (what they create must pick one explicitly), so without this a lookup there would find nothing.
    /// </summary>
    /// <remarks>
    /// Inside a <see cref="Computed{T}"/> being evaluated there is no scope to look in: computeds don't keep their
    /// creator's scope, to save a field on each of them.
    /// </remarks>
    internal static Scope? ForLookup
    {
        get
        {
            // The handler's scope counts only outside any computation, or in an effect that has no owner of its own
            // (one created in that handler, on its first run: the scheduler clears HandlerOwner for re-runs). A Computed
            // is cached and shared, so whichever handler reads it first must not decide what every later reader gets.
            // (current == effect: no computation, or an effect; one type check keeps this small.)
            var current = Tracker.Current;
            var effect = current as Effect;
            var scope = Tracker.CurrentOwner ?? effect?.Owner ?? (current == effect ? Tracker.HandlerOwner : null);

            // A disposed scope has dropped its own values: looking past it would find a value it shadowed.
            return scope is { IsDisposed: true } ? null : scope;
        }
    }

    public Scope? Parent { get; }

    public bool IsDisposed => disposed;

    /// <summary>
    /// The innermost slot with fallback content whose content this scope is inside, or null. Copied from the parent
    /// when the scope is created (the region sets it on its content scope before building into it), so an effect
    /// that runs again finds the regions around it with one field read, whatever the depth of its scope.
    /// </summary>
    internal FallbackSlot? Region;

    // The effect that builds and disposes what is in this scope (see DrivenBy), or null.
    private Effect? driver;

    /// <summary>
    /// Names the effect that decides whether this scope's content stays: the one behind an <c>@if</c>, a list, a
    /// <c>Dynamic</c> or a route outlet. While it waits to run, the effects inside the scope wait for it, so content
    /// that is about to go never runs against the state that removes it (see <see cref="IsStale"/>).
    /// </summary>
    internal void DrivenBy(Effect effect)
    {
        driver = effect;
        effect.Drive();
    }

    /// <summary>The effect that decides whether this scope stays, while it waits to run; otherwise null.</summary>
    internal Effect? WaitingDriver => driver is { IsWaiting: true } ? driver : null;

    /// <summary>
    /// Whether an effect that decides if this scope, or one around it, stays is waiting to run. Only asked while
    /// some such effect waits (see <see cref="Scheduler"/>).
    /// </summary>
    internal bool IsStale
    {
        get
        {
            for (var s = this; s is not null; s = s.Parent)
            {
                if ((KeptHooks.InUse is not null && s.Paused) || s.driver is { IsWaiting: true })
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Receives errors raised inside this scope or its descendants (set by <see cref="ErrorBoundary"/>).</summary>
    internal Action<Exception>? ErrorHandler { get; set; }

    public void Register(IDisposable disposable)
    {
        if (ownedCount == 0)
        {
            first = disposable;
        }
        else
        {
            if (owned is null)
            {
                owned = new IDisposable[8];
            }
            else if (ownedCount - 1 == owned.Length)
            {
                MakeRoom(owned);
            }

            owned[ownedCount - 1] = disposable;
        }

        ownedCount++;
    }

    /// <summary>
    /// Called when the array is full: drops the scopes in it that are gone, and doubles it if it is still more than
    /// half full. Content that is replaced (a <c>When</c> that toggles, a route that changes) gets a new scope each
    /// time, and the old ones would otherwise stay here until this scope goes, which can be when the app does.
    /// </summary>
    /// <remarks>
    /// Done here rather than when a scope is disposed, which would search the array for it every time. At least half
    /// the array is free afterwards, so the walk costs each registration a constant share.
    /// </remarks>
    private void MakeRoom(IDisposable[] list)
    {
        var kept = list.Length;

        // Not while this scope is being disposed (a cleanup can still add to it): Dispose is walking the array.
        if (!disposed)
        {
            kept = 0;
            for (var i = 0; i < list.Length; i++)
            {
                // Cleared first, so the array holds nothing past the kept ones.
                var item = list[i];
                list[i] = null!;
                if (item is not Scope { disposed: true })
                {
                    list[kept++] = item;
                }
            }

            ownedCount = kept + 1;
        }

        if (kept > list.Length / 2)
        {
            Array.Resize(ref owned, list.Length * 2);
        }
    }

    /// <summary>
    /// Takes <paramref name="disposable"/> out of what the scope disposes, for something disposed before its scope
    /// (a global listener added in an event handler and removed again). Does nothing while the scope is being disposed.
    /// </summary>
    internal void Unregister(IDisposable disposable)
    {
        if (disposed || ownedCount == 0)
        {
            return;
        }

        // Index 0 is first; index i (from 1) is owned[i - 1].
        var index = -1;
        for (var i = ownedCount - 1; i >= 0; i--)
        {
            if (ReferenceEquals(i == 0 ? first : owned![i - 1], disposable))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return;
        }

        // Shift the later ones down, keeping registration order.
        for (var i = index; i < ownedCount - 1; i++)
        {
            var next = owned![i];
            if (i == 0)
            {
                first = next;
            }
            else
            {
                owned[i - 1] = next;
            }
        }

        // Clear the slot the last one left, so the scope does not keep it alive.
        ownedCount--;
        if (ownedCount == 0)
        {
            first = null;
        }
        else
        {
            owned![ownedCount - 1] = null!;
        }
    }

    internal void SetContext(object key, object? value) => (contexts ??= new Dictionary<object, object?>())[key] = value;

    /// <summary>Looks <paramref name="key"/> up in this scope and its ancestors.</summary>
    internal bool TryGetContext(object key, out object? value)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.contexts is not null && s.contexts.TryGetValue(key, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }

    /// <summary>Looks <paramref name="key"/> up in this scope only.</summary>
    internal bool TryGetLocalContext(object key, out object? value)
    {
        if (contexts is not null && contexts.TryGetValue(key, out value))
        {
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Runs <paramref name="action"/> with this scope as the current owner.</summary>
    public void Run(Action action)
    {
        var previous = Tracker.CurrentOwner;
        Tracker.CurrentOwner = this;
        try
        {
            action();
        }
        finally
        {
            Tracker.CurrentOwner = previous;
        }
    }

    public T Run<T>(Func<T> func)
    {
        var previous = Tracker.CurrentOwner;
        Tracker.CurrentOwner = this;
        try
        {
            return func();
        }
        finally
        {
            Tracker.CurrentOwner = previous;
        }
    }

    public void Dispose() => DisposeAll()?.Throw();

    /// <summary>
    /// As <see cref="Dispose"/>, but returns the first error instead of throwing it, for callers that put something in
    /// the place of what goes: they finish that first and then throw it, so the page is not left with neither. An
    /// <paramref name="error"/> the caller already has comes first and is the one returned.
    /// </summary>
    internal ExceptionDispatchInfo? DisposeAll(ExceptionDispatchInfo? error = null)
    {
        if (disposed)
        {
            return error;
        }

        disposed = true;
        // In reverse creation order, so children go before parents. One that throws (a cleanup whose error App.OnError
        // rethrows, or a registered disposable) must not keep the others alive: nothing else holds them, and a second
        // Dispose does nothing. The first error is thrown once all are gone.
        var list = owned;
        for (var i = ownedCount - 1; i >= 0; i--)
        {
            error = TryDispose(i == 0 ? first! : list![i - 1], error);
        }

        first = null;
        owned = null;
        ownedCount = 0;
        contexts = null;
        ErrorHandler = null;
        return error;
    }

    /// <summary>
    /// Disposes <paramref name="item"/> and returns the first error so far: <paramref name="error"/>, or else the one it
    /// threw. For callers with more to do before they throw it. One shared try block keeps the Wasm small.
    /// </summary>
    internal static ExceptionDispatchInfo? TryDispose(IDisposable item, ExceptionDispatchInfo? error)
    {
        try
        {
            item.Dispose();
        }
        catch (Exception ex)
        {
            error ??= ExceptionDispatchInfo.Capture(ex);
        }

        return error;
    }
}
