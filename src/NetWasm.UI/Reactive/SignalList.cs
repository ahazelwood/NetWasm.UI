using System;
using System.Collections;
using System.Collections.Generic;

namespace NetWasm.UI.Reactive;

/// <summary>
/// A list whose changes are reactive. Reading it (<see cref="Count"/>, the indexer, enumerating) inside an
/// <see cref="Effect"/> or <see cref="Computed{T}"/> tracks it; every change (<see cref="Add"/>, <see cref="RemoveAt"/>,
/// <see cref="Move"/>, setting an index...) re-runs them. A keyed <c>@foreach</c> over it, or
/// <see cref="Html.Each{T, TKey}(Func{SignalList{T}}, Func{T, TKey}, Func{T, Node})"/>, applies each change to its one
/// row instead of comparing every key, so adding a row to a list of 10,000 costs one row.
/// </summary>
/// <remarks>
/// Items that change in place are not seen unless they are reactive themselves (<c>[Reactive]</c> properties), or
/// you say so with <see cref="Touch(int)"/>. Use it from one thread, like the rest of the reactive state.
/// </remarks>
public sealed class SignalList<T> : IList<T>, IReadOnlyList<T>, IReadOnlySignal<IReadOnlyList<T>>
{
    private readonly List<T> items;
    private readonly IEqualityComparer<T> comparer;
    private readonly ListLog log = new();
    private System.Collections.ObjectModel.ReadOnlyCollection<T>? view;

    public SignalList()
        : this(null, null)
    {
    }

    public SignalList(IEnumerable<T> items)
        : this(items, null)
    {
    }

    /// <param name="items">The first items, or null for none.</param>
    /// <param name="comparer">Decides whether setting an index changes it; the default is <see cref="EqualityComparer{T}.Default"/>.</param>
    public SignalList(IEnumerable<T>? items, IEqualityComparer<T>? comparer)
    {
        this.items = items is null ? new List<T>() : new List<T>(items);
        this.comparer = comparer ?? EqualityComparer<T>.Default;
    }

    /// <summary>The number of items. Tracked.</summary>
    public int Count
    {
        get
        {
            Read();
            return items.Count;
        }
    }

    bool ICollection<T>.IsReadOnly => false;

    /// <summary>The item at <paramref name="index"/>. Reading tracks the list; setting it to a different item re-runs its readers.</summary>
    public T this[int index]
    {
        get
        {
            Read();
            return items[index];
        }

        set
        {
            CheckOwner();
            var old = items[index];
            if (comparer.Equals(old, value))
            {
                return;
            }

            items[index] = value;
            Record(ListChangeKind.Set, index, 0, value);
        }
    }

    /// <summary>The list itself, tracked: for APIs that take a signal of a list.</summary>
    public IReadOnlyList<T> Value
    {
        get
        {
            Read();
            return this;
        }
    }

    /// <summary>
    /// The items, untracked: a read-only view whose reads don't track (the list itself would). Made once, on first use.
    /// </summary>
    public IReadOnlyList<T> Peek()
    {
        CheckOwner();
        return view ??= items.AsReadOnly();
    }

    /// <summary>The item at <paramref name="index"/>, untracked.</summary>
    public T Peek(int index)
    {
        CheckOwner();
        return items[index];
    }

    public void Add(T item)
    {
        CheckOwner();
        items.Add(item);
        Record(ListChangeKind.Insert, items.Count - 1, 0, item);
    }

    /// <summary>Adds the items, in one update.</summary>
    public void AddRange(IEnumerable<T> collection)
    {
        if (collection is null)
        {
            throw new ArgumentNullException(nameof(collection));
        }

        CheckOwner();

        // Copied first, as in ReplaceAll: the collection may be this list, or a query over it.
        var added = new List<T>(collection);
        Scheduler.BeginBatch();
        try
        {
            foreach (var item in added)
            {
                items.Add(item);
                Record(ListChangeKind.Insert, items.Count - 1, 0, item);
            }
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    public void Insert(int index, T item)
    {
        CheckOwner();
        items.Insert(index, item);
        Record(ListChangeKind.Insert, index, 0, item);
    }

    public bool Remove(T item)
    {
        CheckOwner();
        var index = items.IndexOf(item);
        if (index < 0)
        {
            return false;
        }

        RemoveAt(index);
        return true;
    }

    public void RemoveAt(int index)
    {
        CheckOwner();
        items.RemoveAt(index);
        Record(ListChangeKind.Remove, index, 0, default);
    }

    /// <summary>
    /// Removes every item that matches, in one pass and one update. Returns how many were removed. When
    /// <paramref name="match"/> throws, the items it had matched are removed; it must not change the list.
    /// </summary>
    public int RemoveAll(Predicate<T> match)
    {
        if (match is null)
        {
            throw new ArgumentNullException(nameof(match));
        }

        CheckOwner();

        // Every item is matched before anything changes: match may read this list, directly or through a Computed, and
        // that would keep what it saw of a list half way through its removals.
        var gone = new List<int>();
        var before = log.Version;
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                var matches = match(items[i]);
                if (log.Version != before)
                {
                    gone.Clear();
                    throw new InvalidOperationException("RemoveAll's match changed the list.");
                }

                if (matches)
                {
                    gone.Add(i);
                }
            }
        }
        finally
        {
            RemoveIndexes(gone);
        }

        return gone.Count;
    }

    // Compacts in place, one pass. The indexes are in ascending order.
    private void RemoveIndexes(List<int> gone)
    {
        if (gone.Count == 0)
        {
            return;
        }

        Scheduler.BeginBatch();
        try
        {
            var kept = gone[0];
            var next = 0;
            for (var i = kept; i < items.Count; i++)
            {
                if (next < gone.Count && gone[next] == i)
                {
                    next++;
                }
                else
                {
                    items[kept++] = items[i];
                }
            }

            items.RemoveRange(kept, items.Count - kept);

            // Each at its index in the list as it is after the removals before it, with how many are still to come.
            for (var i = 0; i < gone.Count; i++)
            {
                Record(ListChangeKind.Remove, gone[i] - i, gone.Count - 1 - i, default);
            }
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    /// <summary>Moves the item at <paramref name="from"/> so that it ends up at <paramref name="to"/>. A keyed list moves its row.</summary>
    public void Move(int from, int to)
    {
        CheckOwner();
        if ((uint)from >= (uint)items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }

        if ((uint)to >= (uint)items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }

        if (from == to)
        {
            return;
        }

        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
        Record(ListChangeKind.Move, from, to, default);
    }

    public void Clear()
    {
        CheckOwner();
        if (items.Count == 0)
        {
            return;
        }

        items.Clear();
        Record(ListChangeKind.Reset, 0, 0, default);
    }

    /// <summary>Replaces the contents with <paramref name="collection"/>. A keyed list diffs the old and new keys once.</summary>
    public void ReplaceAll(IEnumerable<T> collection)
    {
        if (collection is null)
        {
            throw new ArgumentNullException(nameof(collection));
        }

        CheckOwner();
        var next = new List<T>(collection);
        items.Clear();
        items.AddRange(next);
        Record(ListChangeKind.Reset, 0, 0, default);
    }

    /// <summary>Sorts the items. A keyed list moves rows, as few as it can, and builds none.</summary>
    public void Sort(Comparison<T> comparison)
    {
        if (comparison is null)
        {
            throw new ArgumentNullException(nameof(comparison));
        }

        CheckOwner();
        if (items.Count < 2)
        {
            return;
        }

        items.Sort(comparison);
        Record(ListChangeKind.Reset, 0, 0, default);
    }

    /// <summary>
    /// Says the item at <paramref name="index"/> changed in place (a plain object whose fields were set). Its row
    /// is bound or rendered again, and the list's readers re-run; nothing else is compared. As
    /// <see cref="Signal{T}.Touch"/> does for a signal.
    /// </summary>
    public void Touch(int index)
    {
        CheckOwner();
        if ((uint)index >= (uint)items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        log.Touching();
        Record(ListChangeKind.Refresh, index, 0, items[index]);
    }

    public int IndexOf(T item)
    {
        Read();
        return items.IndexOf(item);
    }

    public bool Contains(T item)
    {
        Read();
        return items.Contains(item);
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        Read();
        items.CopyTo(array, arrayIndex);
    }

    /// <summary>Enumerates the items. Tracks the list.</summary>
    public List<T>.Enumerator GetEnumerator()
    {
        Read();
        return items.GetEnumerator();
    }

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Changes kept for readers to replay; for tests (emptied after each flush).</summary>
    internal int LoggedChanges => log.Count;

    /// <summary>What a keyed list needs to apply the changes it has not seen.</summary>
    internal ListLog Log => log;

    /// <summary>
    /// A copy of the items, untracked, for a diff: the rows it builds and disposes run the app's code, which may change
    /// this list while the diff is still reading it.
    /// </summary>
    internal IReadOnlyList<T> Snapshot() => items.ToArray();

    private void Read() => log.Read();

    private void Record(ListChangeKind kind, int index, int to, T? item) => log.Record(kind, index, to, item, items.Count);

    private void CheckOwner() => log.CheckOwner();
}

internal enum ListChangeKind : byte
{
    Insert,
    Remove,
    Set,
    Move,
    Refresh,
    Reset,
}

/// <summary>
/// The part of a <see cref="SignalList{T}"/> that doesn't depend on its item type: its readers, and the log of changes a
/// keyed list replays (see <see cref="ListReplay"/>). Not generic, because the Wasm compiler gives every generic
/// instantiation code of its own: a second item type then adds only the list's typed members.
/// </summary>
/// <remarks>
/// It holds changes since the last flush only: once the flush that follows a change has run every list that reads this
/// one, the log is emptied (trimLog), so it holds no removed item longer than one update. It is also capped near the
/// list's length, because past that a keyed diff of the whole list is cheaper than replaying; a reader that missed
/// changes does that diff instead, and so does one whose replay would shift too many rows (see Replay). An item of a value type is boxed in it, as the row it goes to needs it boxed anyway.
/// </remarks>
internal sealed class ListLog
{
    private readonly SourceNode observers = new();
    private ListChange[] log = Array.Empty<ListChange>();
    private int logBase;
    // The list's length after the last change recorded.
    private int length;
    // The rows that applying the whole log shifts (see Record).
    private long shifts;
    private bool trimQueued;
    private Action? trimLog;
#if NWUI_ISOLATED
    // As Signal<T>: the server render this list belongs to; another render using it throws.
    private RenderToken? owner = RenderState.CurrentToken;
#endif

    internal int Version { get; private set; }

    /// <summary>
    /// The version of the last in-place change (<see cref="SignalList{T}.Touch(int)"/>): a reader that has to diff instead
    /// of replaying renders every row again if it missed one (see For).
    /// </summary>
    internal int LastTouch { get; private set; }

    /// <summary>Changes kept for readers to replay.</summary>
    internal int Count { get; private set; }

    /// <summary>The next change recorded is an in-place one.</summary>
    internal void Touching() => LastTouch = Version + 1;

    /// <summary>Tracks the list in the running computation.</summary>
    internal void Read()
    {
        CheckOwner();
        observers.Track();
    }

    /// <summary>
    /// Applies the changes made after <paramref name="since"/>, up to <see cref="Version"/> as it is when called, to
    /// <paramref name="rows"/>, in order. False when they are not all known any more, or the rows refused one: the
    /// reader then diffs the whole list.
    /// </summary>
    internal bool Replay(int since, ListReplay rows)
    {
        if (since < logBase || since > Version)
        {
            return false;
        }

        // An insert or a removal shifts every row after it, so many of them far from the end cost the square of the list,
        // where one diff costs its length: about as much as shifting 640 rows for each item (measured). Not when a
        // Touch(index) is among them: a diff would have to render every row again for it.
        if (Version - since >= 16 && LastTouch <= since && shifts > 640L * length)
        {
            return false;
        }

        // Up to the version it starts at: a row's cleanup or render may change the list again, and the reader, which that
        // change re-runs, applies it then.
        var end = Version;
        for (var v = since; v < end; v++)
        {
            // Such a change can also drop the log, with what is left of this replay.
            if (v < logBase)
            {
                return false;
            }

            var c = log[v - logBase];
            var applied = c.Kind switch
            {
                ListChangeKind.Insert => rows.Insert(c.Index, c.Item),
                ListChangeKind.Remove => rows.Remove(c.Index),
                ListChangeKind.Set => rows.Set(c.Index, c.Item),
                ListChangeKind.Move => rows.Move(c.Index, c.To),
                _ => rows.Refresh(c.Index, c.Item),   // Refresh: Reset is never logged (it drops the log)
            };
            if (!applied)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Logs a change already made to the list, which now has <paramref name="length"/> items, and re-runs its readers.</summary>
    internal void Record(ListChangeKind kind, int index, int to, object? item, int length)
    {
        Version++;
        this.length = length;
        if (kind == ListChangeKind.Reset || Count >= Math.Max(16, length))
        {
            // Too many changes to replay cheaply, or a change that is only a diff: readers diff the whole list.
            DropLog();
        }
        else
        {
            if (Count == log.Length)
            {
                Array.Resize(ref log, Math.Max(4, log.Length * 2));
            }

            log[Count++] = new ListChange(kind, index, to, item);

            // An insert counts ten times: a diff that only adds rows is about that much cheaper than one that removes
            // some. The items a RemoveAll has still to record, in "to", are gone from the list already.
            if (kind == ListChangeKind.Insert)
            {
                shifts += 10L * (length - 1 - index);
            }
            else if (kind == ListChangeKind.Remove)
            {
                shifts += length + to - index;
            }
            else if (kind == ListChangeKind.Move)
            {
                shifts += to > index ? to - index : index - to;
            }
        }

        if (!trimQueued && Count > 0)
        {
            // Queued for after the next flush, the one that runs this change's readers. Not Scheduler.AfterFlush: outside
            // an update that flushes at once, before the readers are even marked, and the log would be gone before any
            // list could replay it.
            trimQueued = true;
            Scheduler.QueueAfterFlush(trimLog ??= TrimLog);
        }

        Scheduler.BeginBatch();
        try
        {
            observers.Notify();
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    // After the flush: every list reading this one has applied the log. One that did not (not rendered yet, or
    // disposed) diffs the whole list when it next runs.
    private void TrimLog()
    {
        trimQueued = false;
        DropLog();
    }

    private void DropLog()
    {
        Array.Clear(log, 0, Count);
        Count = 0;
        shifts = 0;
        logBase = Version;
    }

    internal void CheckOwner()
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

    private readonly struct ListChange
    {
        public ListChange(ListChangeKind kind, int index, int to, object? item)
        {
            Kind = kind;
            Index = index;
            To = to;
            Item = item;
        }

        public ListChangeKind Kind { get; }

        public int Index { get; }

        public int To { get; }

        public object? Item { get; }
    }
}
