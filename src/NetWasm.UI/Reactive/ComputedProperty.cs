using System;
using System.ComponentModel;

namespace NetWasm.UI.Reactive;

/// <summary>The cache behind a <see cref="ComputedAttribute"/> property. Called by generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ComputedProperty
{
    /// <summary>
    /// The value of the <see cref="Computed{T}"/> in <paramref name="cache"/>, created from <paramref name="compute"/>
    /// on the first read.
    /// </summary>
    public static T Get<T>(ref Computed<T>? cache, Func<T> compute)
    {
        var computed = cache;
        if (computed is null)
        {
            // Owned by nothing: whoever reads it first (often a binding's effect) would otherwise dispose it when it
            // re-runs, leaving the property with a dead cache. It lives as long as the object holding the field.
            var owner = Tracker.CurrentOwner;
            Tracker.CurrentOwner = null;
            try
            {
                computed = cache = new Computed<T>(compute);
            }
            finally
            {
                Tracker.CurrentOwner = owner;
            }
        }

        return computed.Value;
    }
}
