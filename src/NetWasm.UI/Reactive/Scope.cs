using System;
using System.Collections.Generic;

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
                Array.Resize(ref owned, owned.Length * 2);
            }

            owned[ownedCount - 1] = disposable;
        }

        ownedCount++;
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

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        // Dispose in reverse creation order so children go before parents.
        var list = owned;
        for (var i = ownedCount - 1; i >= 1; i--)
        {
            list![i - 1].Dispose();
        }

        if (ownedCount > 0)
        {
            first!.Dispose();
        }

        first = null;
        owned = null;
        ownedCount = 0;
        contexts = null;
        ErrorHandler = null;
    }
}
