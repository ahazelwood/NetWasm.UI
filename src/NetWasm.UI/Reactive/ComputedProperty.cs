using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NetWasm.UI.Reactive;

/// <summary>The cache behind a <see cref="ComputedAttribute"/> property. Called by generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ComputedProperty
{
    /// <summary>
    /// The value of the <see cref="Computed{T}"/> in <paramref name="cache"/>, created from <paramref name="compute"/>
    /// on the first read. <paramref name="holder"/> is the object the property is on, and what
    /// <paramref name="compute"/> is called with: a component owns the cache.
    /// </summary>
    /// <remarks>
    /// <paramref name="compute"/> takes the holder so that the generated code can pass a static lambda, one delegate
    /// for the type: a read that finds a live cache allocates nothing. Only creating the cache binds it to the holder.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Get<T>(object holder, ref Computed<T>? cache, Func<object, T> compute)
    {
        // Only the hit is inlined into the generated getter, so a cached read costs about what Computed<T>.Value does
        // (in Wasm at Oz, a call to the whole method made a cached read several times as slow). The miss stays a call.
        var computed = cache;
        return computed is { IsDisposed: false } ? computed.Value : Miss(holder, ref cache, compute);
    }

    // No cache yet, or one disposed with its component: create it, or work the formula out without one.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Miss<T>(object holder, ref Computed<T>? cache, Func<object, T> compute)
    {
        Scope? owner = null;
        if (holder is Component component)
        {
            // The component's own scope, so the cache is disposed with it: a Computed subscribes to what it reads, and a
            // longer-lived signal (a store, a context value) would otherwise hold the cache, and through its closure the
            // component, after the component is gone. Not built yet, or already removed: there is nothing to own the
            // cache, and a cache created now could never be disposed, so work the formula out without one. It is read
            // in the reader's own tracking, as a plain expression property would be.
            owner = component.ComputedOwner;
            if (owner is null || owner.IsDisposed)
            {
                return compute(holder);
            }
        }

        var computed = cache = Create(holder, compute, owner);
        return computed.Value;
    }

    // Its own method because the lambda captures holder and compute: the compiler allocates a closure for captured
    // parameters on entry to the method that declares them, so in Miss it would cost every miss, even one with no cache
    // to create.
    private static Computed<T> Create<T>(object holder, Func<object, T> compute, Scope? owner)
    {
        // Created outside whatever is reading it (often a binding's effect, which would dispose it when it re-runs and
        // leave the property with a dead cache): owned by the component, or in another class by nothing, so it lives as
        // long as the object holding the field.
        var previous = Tracker.CurrentOwner;
        Tracker.CurrentOwner = owner;
        try
        {
            return new Computed<T>(() => compute(holder));
        }
        finally
        {
            Tracker.CurrentOwner = previous;
        }
    }
}
