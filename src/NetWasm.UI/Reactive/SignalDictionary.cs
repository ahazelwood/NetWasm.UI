using System;
using System.Collections;
using System.Collections.Generic;

namespace NetWasm.UI.Reactive;

/// <summary>
/// A dictionary whose changes are reactive, per key. Reading one key (the indexer, <see cref="TryGetValue"/>,
/// <see cref="ContainsKey"/>) tracks that key only: setting or removing another key does not re-run the reader.
/// Reading the whole (<see cref="Count"/>, <see cref="Keys"/>, enumerating) tracks every change.
/// </summary>
/// <remarks>
/// String keys compare ordinally unless a comparer is given, as elsewhere in the framework. A key's tracking node
/// exists only while something reads that key, so a dictionary of many keys with few readers holds few nodes.
/// </remarks>
public sealed class SignalDictionary<TKey, TValue> : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> items;
    private readonly IEqualityComparer<TValue> valueComparer;
    // Readers of the key set and of every value: Count, Keys, Values, enumerating.
    private readonly SourceNode all = new();
    // Readers of single keys, present or not. A node is dropped when its last reader goes (KeyNode.Unobserved).
    private readonly Dictionary<TKey, KeyNode> keys;
#if NWUI_ISOLATED
    private RenderToken? owner;
#endif

    public SignalDictionary()
        : this(null, null, null)
    {
    }

    public SignalDictionary(IEqualityComparer<TKey>? comparer)
        : this(null, comparer, null)
    {
    }

    /// <param name="items">The first entries, or null for none.</param>
    /// <param name="comparer">Compares keys; strings compare ordinally by default.</param>
    /// <param name="valueComparer">Decides whether setting a key changes it; the default is <see cref="EqualityComparer{T}.Default"/>.</param>
    public SignalDictionary(IEnumerable<KeyValuePair<TKey, TValue>>? items, IEqualityComparer<TKey>? comparer, IEqualityComparer<TValue>? valueComparer)
    {
        comparer ??= typeof(TKey) == typeof(string) ? (IEqualityComparer<TKey>)(object)StringComparer.Ordinal : EqualityComparer<TKey>.Default;
        this.items = new Dictionary<TKey, TValue>(comparer);
        keys = new Dictionary<TKey, KeyNode>(comparer);
        this.valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
        // Another SignalDictionary is copied without tracking it: a copy made in an effect shouldn't subscribe the effect
        // to the whole original.
        var source = items is SignalDictionary<TKey, TValue> other ? other.items : items;
        if (source is not null)
        {
            foreach (var pair in source)
            {
                this.items.Add(pair.Key, pair.Value);
            }
        }

#if NWUI_ISOLATED
        owner = RenderState.CurrentToken;
#endif
    }

    /// <summary>The value for <paramref name="key"/>. Reading tracks that key only; setting a different value re-runs its readers.</summary>
    public TValue this[TKey key]
    {
        get
        {
            TrackKey(key);
            return items[key];
        }

        set
        {
            CheckOwner();
            if (items.TryGetValue(key, out var old))
            {
                if (valueComparer.Equals(old, value))
                {
                    return;
                }

                items[key] = value;
            }
            else
            {
                items.Add(key, value);
            }

            Notify(key);
        }
    }

    /// <summary>The number of entries. Tracks every change.</summary>
    public int Count
    {
        get
        {
            TrackAll();
            return items.Count;
        }
    }

    bool ICollection<KeyValuePair<TKey, TValue>>.IsReadOnly => false;

    /// <summary>The keys. Tracks every change.</summary>
    public IEnumerable<TKey> Keys
    {
        get
        {
            TrackAll();
            return items.Keys;
        }
    }

    /// <summary>The values. Tracks every change.</summary>
    public IEnumerable<TValue> Values
    {
        get
        {
            TrackAll();
            return items.Values;
        }
    }

    ICollection<TKey> IDictionary<TKey, TValue>.Keys
    {
        get
        {
            TrackAll();
            return items.Keys;
        }
    }

    ICollection<TValue> IDictionary<TKey, TValue>.Values
    {
        get
        {
            TrackAll();
            return items.Values;
        }
    }

    /// <summary>Whether <paramref name="key"/> is present. Tracks that key only.</summary>
    public bool ContainsKey(TKey key)
    {
        TrackKey(key);
        return items.ContainsKey(key);
    }

    /// <summary>The value for <paramref name="key"/>, if present. Tracks that key only, present or not.</summary>
    public bool TryGetValue(TKey key, out TValue value)
    {
        TrackKey(key);
        return items.TryGetValue(key, out value!);
    }

    /// <summary>The value for <paramref name="key"/>, untracked.</summary>
    public bool TryPeek(TKey key, out TValue value)
    {
        CheckOwner();
        return items.TryGetValue(key, out value!);
    }

    public void Add(TKey key, TValue value)
    {
        CheckOwner();
        items.Add(key, value);
        Notify(key);
    }

    public bool Remove(TKey key)
    {
        CheckOwner();
        if (!items.Remove(key))
        {
            return false;
        }

        NotifyRemoved(key);
        return true;
    }

    public void Clear()
    {
        CheckOwner();
        if (items.Count == 0)
        {
            return;
        }

        // Every present key changes; readers of absent keys don't. One update for all of them. Whole-dictionary
        // readers first (see NotifyRemoved): a loop over the keys drops its rows before their bindings would re-run.
        Scheduler.BeginBatch();
        try
        {
            all.Notify();
            foreach (var key in items.Keys)
            {
                if (keys.TryGetValue(key, out var node))
                {
                    node.Notify();
                }
            }

            items.Clear();
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    /// <summary>
    /// Says the value of <paramref name="key"/> changed in place (a plain object whose fields were set), as <see cref="Signal{T}.Touch"/> does for a signal: its
    /// readers re-run.
    /// </summary>
    public void Touch(TKey key)
    {
        CheckOwner();
        if (items.ContainsKey(key))
        {
            Notify(key);
        }
    }

    /// <summary>Enumerates the entries. Tracks every change.</summary>
    public Dictionary<TKey, TValue>.Enumerator GetEnumerator()
    {
        TrackAll();
        return items.GetEnumerator();
    }

    IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    void ICollection<KeyValuePair<TKey, TValue>>.Add(KeyValuePair<TKey, TValue> item) => Add(item.Key, item.Value);

    bool ICollection<KeyValuePair<TKey, TValue>>.Contains(KeyValuePair<TKey, TValue> item) =>
        TryGetValue(item.Key, out var value) && valueComparer.Equals(value, item.Value);

    void ICollection<KeyValuePair<TKey, TValue>>.CopyTo(KeyValuePair<TKey, TValue>[] array, int arrayIndex)
    {
        TrackAll();
        ((ICollection<KeyValuePair<TKey, TValue>>)items).CopyTo(array, arrayIndex);
    }

    bool ICollection<KeyValuePair<TKey, TValue>>.Remove(KeyValuePair<TKey, TValue> item)
    {
        CheckOwner();
        return items.TryGetValue(item.Key, out var value) && valueComparer.Equals(value, item.Value) && Remove(item.Key);
    }

    /// <summary>Replaces the contents with <paramref name="entries"/>, in one update. Readers of keys whose value is unchanged don't re-run.</summary>
    public void ReplaceAll(IEnumerable<KeyValuePair<TKey, TValue>> entries)
    {
        if (entries is null)
        {
            throw new ArgumentNullException(nameof(entries));
        }

        CheckOwner();
        var next = new Dictionary<TKey, TValue>(items.Comparer);
        foreach (var pair in entries)
        {
            next[pair.Key] = pair.Value;
        }

        Scheduler.BeginBatch();
        try
        {
            // One pass over each side: keys that went, then keys that are new or changed.
            var changed = false;
            foreach (var pair in items)
            {
                if (!next.ContainsKey(pair.Key))
                {
                    NotifyKey(pair.Key);
                    changed = true;
                }
            }

            foreach (var pair in next)
            {
                if (!items.TryGetValue(pair.Key, out var old) || !valueComparer.Equals(old, pair.Value))
                {
                    NotifyKey(pair.Key);
                    changed = true;
                }
            }

            items.Clear();
            foreach (var pair in next)
            {
                items.Add(pair.Key, pair.Value);
            }

            if (changed)
            {
                all.Notify();
            }
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    /// <summary>The number of keys with a reader; for tests.</summary>
    internal int TrackedKeys => keys.Count;

    private void TrackKey(TKey key)
    {
        CheckOwner();
        if (Tracker.Current is null)
        {
            return;
        }

        if (!keys.TryGetValue(key, out var node))
        {
            node = new KeyNode(this, key);
            keys[key] = node;
        }

        node.Track();
    }

    private void TrackAll()
    {
        CheckOwner();
        all.Track();
    }

    private void Notify(TKey key)
    {
        Scheduler.BeginBatch();
        try
        {
            NotifyKey(key);
            all.Notify();
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    // A removal notifies the whole-dictionary readers before the key's: effects run in the order they are queued,
    // so a loop over the keys runs first and disposes the removed key's row, whose binding (reading the key with
    // the indexer, which now throws) is then skipped rather than run.
    private void NotifyRemoved(TKey key)
    {
        Scheduler.BeginBatch();
        try
        {
            all.Notify();
            NotifyKey(key);
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    private void NotifyKey(TKey key)
    {
        if (keys.TryGetValue(key, out var node))
        {
            node.Notify();
        }
    }

    private void CheckOwner()
    {
#if NWUI_ISOLATED
        var token = RenderState.CurrentToken;
        if (token is not null && owner != token)
        {
            var existing = System.Threading.Interlocked.CompareExchange(ref owner, token, null);
            if (existing is not null && existing != token)
            {
                throw RenderState.CrossRender();
            }
        }
#endif
    }

    private sealed class KeyNode : SourceNode
    {
        private readonly SignalDictionary<TKey, TValue> owner;
        private readonly TKey key;

        public KeyNode(SignalDictionary<TKey, TValue> owner, TKey key)
        {
            this.owner = owner;
            this.key = key;
        }

        // Forget keys nobody reads any more, so reading many keys once does not keep a node for each.
        internal override void Unobserved()
        {
            // Only if the key still maps to this node: ICollection.Remove takes the pair, so a newer node for the key stays.
            ((ICollection<KeyValuePair<TKey, KeyNode>>)owner.keys).Remove(new KeyValuePair<TKey, KeyNode>(key, this));
        }
    }
}
