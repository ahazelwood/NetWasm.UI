using System;
using System.Collections.Generic;
using NetWasm.UI.Data;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.ServerFunctions.Realtime;

/// <summary>Holds a query's value against other users' changes: <see cref="HoldRemoteChanges{T}(Query{T})"/>.</summary>
public static class HeldQueryExtensions
{
    /// <summary>
    /// Keeps showing the value <paramref name="query"/> had when it first loaded, for an edit form that must not change
    /// under the user's hands. When the query loads a different value because the data changed elsewhere (another
    /// user's command, pushed by the server), <see cref="HeldQuery{T}.Changed"/> turns true and
    /// <see cref="HeldQuery{T}.ChangedValue"/> holds the new value; the form shows a notice and the user takes it with
    /// <see cref="HeldQuery{T}.Accept"/>. This app's own commands are applied at once. Other readers of the same query
    /// (a list) are not affected: they update as usual.
    /// <code>
    /// var booking = Api.GetBookingQuery(id).HoldRemoteChanges();
    /// Effect(() =&gt; { if (booking.Changed) ShowNotice(); });
    /// </code>
    /// </summary>
    /// <remarks>
    /// Values are compared with <see cref="EqualityComparer{T}.Default"/> (records compare by value), so a reload with
    /// the same data doesn't count as a change. When the query's arguments change (another ID), the hold starts over
    /// with the new value. Dispose the hold, or let the component that created it dispose it; the query is not disposed.
    /// </remarks>
    public static HeldQuery<T> HoldRemoteChanges<T>(this Query<T> query) => new(query ?? throw new ArgumentNullException(nameof(query)));
}

/// <summary>
/// A query's value, held while the data changes elsewhere (<see cref="HeldQueryExtensions.HoldRemoteChanges{T}(Query{T})"/>).
/// Its members are tracked, like the query's.
/// </summary>
/// <typeparam name="T">The query's value type.</typeparam>
public sealed class HeldQuery<T> : IReadOnlySignal<T?>, IDisposable
{
    private readonly Signal<int> version = new(0);
    private readonly ServerInvalidation? invalidation;
    private readonly Effect effect;
    private QueryKey key;
    private bool pinned;
    private T? value;
    private bool changed;
    private T? changedValue;
    private int local;

    internal HeldQuery(Query<T> query)
    {
        Query = query;
        Html.TryInject(out invalidation);
        effect = new Effect(Observe);
    }

    /// <summary>The query: its <see cref="Query{T}.Value"/> is the latest value, not the held one.</summary>
    public Query<T> Query { get; }

    /// <summary>
    /// The held value: the value the query first loaded, this app's own changes, or the value taken with
    /// <see cref="Accept"/>; the query's value (which may throw) until it first loads.
    /// </summary>
    public T? Value
    {
        get
        {
            _ = version.Value;
            return pinned ? value : Query.Value;
        }
    }

    /// <summary>Whether the data changed elsewhere since <see cref="Value"/> was taken: <see cref="ChangedValue"/> is newer.</summary>
    public bool Changed
    {
        get
        {
            _ = version.Value;
            return changed;
        }
    }

    /// <summary>The newer value while <see cref="Changed"/> is true; otherwise <c>default</c>.</summary>
    public T? ChangedValue
    {
        get
        {
            _ = version.Value;
            return changedValue;
        }
    }

    /// <summary>Takes <see cref="ChangedValue"/> as <see cref="Value"/> and clears <see cref="Changed"/>.</summary>
    public void Accept()
    {
        if (changed)
        {
            value = changedValue;
            changed = false;
            changedValue = default;
            version.Touch();
        }
    }

    /// <summary>The held value, without registering a dependency.</summary>
    public T? Peek() => pinned ? value : Query.Peek();

    /// <summary>Stops holding; the query keeps running.</summary>
    public void Dispose() => effect.Dispose();

    /// <summary>The held value, formatted with the invariant culture (tracked); empty while not loaded.</summary>
    public override string ToString() => TemplateRuntime.Str(Value) ?? string.Empty;

    private void Observe()
    {
        var state = Query.State;
        var latest = Query.Latest;
        var current = Query.Request.Key;
        if (current != key)
        {
            key = current;
            pinned = changed = false;
            value = changedValue = default;
            version.Touch();
        }

        if (state != ResourceState.Ready)
        {
            return;
        }

        var localVersion = invalidation?.LocalVersion(current.Operation) ?? 0;
        if (!pinned || localVersion != local)
        {
            // The first value, or this app's own command changed the data: take it.
            pinned = true;
            local = localVersion;
            Set(latest, false);
        }
        else if (EqualityComparer<T>.Default.Equals(latest!, value!))
        {
            if (changed)
            {
                Set(value, false);
            }
        }
        else
        {
            changed = true;
            changedValue = latest;
            version.Touch();
        }
    }

    private void Set(T? held, bool isChanged)
    {
        value = held;
        changed = isChanged;
        changedValue = default;
        version.Touch();
    }
}
