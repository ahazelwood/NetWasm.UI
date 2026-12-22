using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Keyed list rendering. Each item is built once inside its own scope. When the list changes,
/// removed keys are disposed, new keys are built, and only items whose relative order changed
/// are moved. A key that stays but has a different item (another object, or for a value type or
/// a string a value that is not equal) is disposed and built again for that item, in the same place.
/// </summary>
public sealed class For<T, TKey> : Fragment, IRowKeys<TKey>, IChangeSink
    where TKey : notnull
{
    private KeyedList? keyed;

    // The SignalList this list last showed, and its version then: its next changes are replayed row by row.
    private IChangeLog? seenLog;
    private int seenVersion;

    private readonly Func<IReadOnlyList<T>> items;
    private readonly Func<T, TKey> key;
    private readonly Func<T, Node> render;
    private readonly RowBindings<T>? rows;
    // The items are their own keys (no @key), so an item whose key stays is equal to the one it replaces.
    private readonly bool keyIsItem;
    private bool animateExit;

    public For(Func<IReadOnlyList<T>> items, Func<T, TKey> key, Func<T, Node> render)
    {
        this.items = items;
        this.key = key;
        this.render = render;
    }

    internal For(Func<IReadOnlyList<T>> items, Func<T, TKey> key, Func<T, Node> render, bool keyIsItem)
        : this(items, key, render)
    {
        this.keyIsItem = keyIsItem;
    }

    // Rows of a template: after each new list, a row whose key got a different item shows that item.
    internal For(Func<IReadOnlyList<T>> items, Func<T, TKey> key, RowBindings<T> rows, bool keyIsItem)
        : this(items, key, rows.Render, keyIsItem)
    {
        this.rows = rows;
        rows.Keys = this;
    }

    TKey IRowKeys<TKey>.KeyOf(TemplateRow row) => key((T)row.Item!);

    void IRowKeys<TKey>.Changed(TKey k) => keyed?.Invalidate(k);

    bool IRowKeys<TKey>.IsAlive => keyed is { IsDisposed: false };

    /// <summary>
    /// Lets removed items play an exit animation before they leave the DOM, as <see cref="Show.AnimateExit"/> does
    /// for a branch: an item that goes away gets <c>data-state="closed"</c> and stays until its animations finish;
    /// new items get <c>data-state="open"</c>. An item rendered again because its key got a different item is
    /// replaced without animation.
    /// </summary>
    public For<T, TKey> AnimateExit()
    {
        animateExit = true;
        return this;
    }

    protected override void Apply(Element parent)
    {
        var keyed = this.keyed = new KeyedList(parent, Scope.Current)
        {
            AnimateExit = animateExit,
            StandaloneRows = rows is { Standalone: true },
        };

        _ = new Effect(() =>
        {
            var list = items();

            // A SignalList is tracked here, so a list that items() returns without reading anything reactive
            // (a getter-only property) still re-runs this effect when it changes.
            (list as IChangeLog)?.Track();
            Tracker.Untracked(() =>
            {
                // Asked again here rather than captured: one more captured variable would make every run's closure
                // bigger, for lists that are not SignalLists too.
                var log = list as IChangeLog;
                // The same SignalList as last time, and the changes since are known: apply them row by row, which
                // costs the changed rows only. Anything else (another list, a reset, a refused change) falls
                // through to the keyed diff below, from whatever state the replay reached.
                var previousLog = seenLog;
                var previousVersion = seenVersion;
                if (log is not null && ReferenceEquals(log, seenLog))
                {
                    if (log.Replay(seenVersion, this) && keyed.Count == list.Count)
                    {
                        seenVersion = log.Version;
                        return;
                    }
                }

                // Until the diff below has finished, the rows match no known version: if it throws (a duplicate
                // key), the next run diffs again instead of replaying on top of rows it never reached.
                seenLog = null;
                // Keys are boxed so the diffing below is shared by every For<T, TKey> instead of being
                // compiled once per instantiation (closed-world AOT doesn't share generic code). They go into a
                // buffer the list keeps, and a key that is where it was, counted from the start or from the end,
                // keeps its boxed object: appending, removing or swapping rows then allocates a key only for the
                // rows that changed, and unchanged keys compare by reference.
                var count = list.Count;
                var keys = keyed.KeyBuffer(count);
                var oldCount = keyed.Count;
                var fromEnd = oldCount - count;
                for (var i = 0; i < count; i++)
                {
                    var k = key(list[i]);
                    if (i < oldCount && keyed.KeyAt(i) is TKey same && EqualityComparer<TKey>.Default.Equals(same, k))
                    {
                        keys[i] = keyed.KeyAt(i);
                    }
                    else if (fromEnd != 0 && i + fromEnd >= 0 && keyed.KeyAt(i + fromEnd) is TKey shifted &&
                        EqualityComparer<TKey>.Default.Equals(shifted, k))
                    {
                        keys[i] = keyed.KeyAt(i + fromEnd);
                    }
                    else
                    {
                        keys[i] = k;
                    }
                }

                Func<int, Node> renderAt = i => render(list[i]);
                if (keyIsItem)
                {
                    keyed.Reconcile(keys, count, renderAt, null);
                }
                else if (rows is not null)
                {
                    // A template row keeps its item itself, and may take a new one in place.
                    keyed.Reconcile(keys, count, renderAt, null);
                    rows.Refresh(keyed, list, renderAt);
                }
                else
                {
                    // A key that stays but has a different item is rendered again for it, in the same place: the
                    // content was built once, for the old item.
                    Func<int, object?> itemAt = i => list[i];
                    keyed.Reconcile(keys, count, renderAt, itemAt);
                    for (var i = 0; i < count; i++)
                    {
                        if (!KeyedList.SameItem((T)keyed.ItemAt(i)!, list[i]))
                        {
                            keyed.Replace(i, renderAt, itemAt);
                        }
                    }
                }

                // A Changed(index) whose change could not be replayed (the log overflowed in one update): the diff
                // above sees the same items and keeps their rows, so bind or render every row again. This costs as
                // much as the diff, which the overflow already made O(n).
                if (log is not null && ReferenceEquals(log, previousLog) && log.LastRefresh > previousVersion)
                {
                    RefreshAll(keyed, list, renderAt);
                }

                seenLog = log;
                seenVersion = log?.Version ?? 0;
            });
        });
    }

    // A Changed(index) whose change could not be replayed (the log overflowed in one update): the diff saw the same
    // items and kept their rows, so bind or render every row again. This costs as much as the diff, which the overflow
    // already made O(n). A method of its own so that its lambda does not enlarge the closure of every run in Apply.
    private void RefreshAll(KeyedList keyed, IReadOnlyList<T> list, Func<int, Node> renderAt)
    {
        var count = list.Count;
        for (var i = 0; i < count; i++)
        {
            if (rows is not null)
            {
                keyed.Invalidate(keyed.KeyAt(i));
            }
            else
            {
                keyed.Replace(i, renderAt, keyIsItem ? null : index => list[index]);
            }
        }
    }

    // IChangeSink: one change of a SignalList, applied to its row. Only reached when the app uses a SignalList (see
    // IChangeLog), so apps that don't compile none of it. Each returns false when the change can't be applied as a
    // single-row edit (a key that would appear twice); the caller then diffs the whole list.
    bool IChangeSink.Insert(int index, object? item)
    {
        var t = (T)item!;
        return keyed!.InsertAt(index, key(t), _ => render(t), Keeps ? _ => t : null);
    }

    bool IChangeSink.Remove(int index) => keyed!.RemoveAt(index);

    bool IChangeSink.Move(int from, int to) => keyed!.MoveTo(from, to);

    bool IChangeSink.Set(int index, object? item)
    {
        var t = (T)item!;
        var k = key(t);
        var list = keyed!;
        if (!EqualityComparer<TKey>.Default.Equals((TKey)list.KeyAt(index), k))
        {
            // Another key at this index: the old row goes and a new one is built.
            return !list.Contains(k) && list.RemoveAt(index) && list.InsertAt(index, k, _ => render(t), Keeps ? _ => t : null);
        }

        if (keyIsItem)
        {
            return true;
        }

        if (rows is not null)
        {
            rows.RefreshAt(list, index, t, _ => render(t));
        }
        else if (!KeyedList.SameItem((T)list.ItemAt(index)!, t))
        {
            list.Replace(index, _ => render(t), _ => t);
        }

        return true;
    }

    bool IChangeSink.Refresh(int index, object? item)
    {
        var t = (T)item!;
        var list = keyed!;
        if (rows is not null)
        {
            // A template row binds again, in place.
            list.Invalidate(list.KeyAt(index));
        }
        else
        {
            list.Replace(index, _ => render(t), Keeps ? _ => t : null);
        }

        return true;
    }

    // Whether the list keeps each row's item, to render a key again when its item changes (see Apply).
    private bool Keeps => !keyIsItem && rows is null;
}

/// <summary>The non-generic part of <see cref="For{T, TKey}"/>: diffs boxed keys and moves DOM nodes.</summary>
internal sealed class KeyedList : IDisposable
{
    private readonly Anchor anchor = new();
    private readonly Scope? owner;
    private readonly Dictionary<object, Entry> entries = new();
    // The keys in list order, and the buffer the next list's keys are written into. They change places after each
    // reconcile, so a list change allocates neither.
    private object[] order = Array.Empty<object>();
    private object[] spare = Array.Empty<object>();
    private int count;
    // The items' nodes (and items, when the list keeps them), in the same order as their keys.
    private readonly List<Entry> rendered = new();
    // What the middle of a diff needs, kept from one reconcile to the next and emptied after each.
    private Dictionary<object, int>? oldIndex;
    private HashSet<object>? newKeys;
    private List<int>? tails;
    private int[] sequence = Array.Empty<int>();
    private int[] predecessor = Array.Empty<int>();
    private bool[] stable = Array.Empty<bool>();
    private Entry[] middle = Array.Empty<Entry>();

    public KeyedList(Element parent, Scope? owner)
    {
        this.owner = owner;
        Renderer.AppendChild(parent.Id, anchor.Id);
        // Item scopes are detached from the owner (so removed items don't pile up in it); the list
        // disposes whatever items are left when the owner goes away.
        owner?.Register(this);
    }

    internal int Count => count;

    /// <summary>Removed items animate out (see <see cref="For{T, TKey}.AnimateExit"/>), so they leave one by one.</summary>
    internal bool AnimateExit { get; set; }

    /// <summary>
    /// The items are template rows that own nothing but themselves (see <see cref="RowBindings.Standalone"/>): each
    /// row is built in the list's owner and is what the list disposes, so an item needs no scope of its own.
    /// </summary>
    internal bool StandaloneRows { get; set; }

    internal object KeyAt(int index) => order[index];

    internal Node NodeAt(int index) => rendered[index].Node;

    /// <summary>The item the content at <paramref name="index"/> was rendered for, when the list keeps items.</summary>
    internal object? ItemAt(int index) => rendered[index].Item;

    /// <summary>The buffer for the next list's keys; pass it to <see cref="Reconcile"/>.</summary>
    internal object[] KeyBuffer(int size)
    {
        if (spare.Length < size)
        {
            spare = new object[Math.Max(size, spare.Length * 2)];
        }

        return spare;
    }

    internal bool IsDisposed { get; private set; }

    // The row with this key, if any, binds again (see IRowKeys).
    internal void Invalidate(object key)
    {
        if (entries.TryGetValue(key, out var entry) && entry.Node is RowNode node)
        {
            node.Row.MarkDirty();
        }
    }

    public void Dispose()
    {
        IsDisposed = true;
        for (var i = count - 1; i >= 0; i--)
        {
            if (entries.TryGetValue(order[i], out var entry))
            {
                entry.Owned.Dispose();
            }
        }

        entries.Clear();
        Array.Clear(order, 0, count);
        count = 0;
        rendered.Clear();
    }

    // Most keys of a new list are the very objects of the old one (see For), so try the reference first.
    private static bool Same(object left, object right) => ReferenceEquals(left, right) || left.Equals(right);

    /// <summary>
    /// Whether a key's item is still the one its content was rendered for: the same object, for a value type an
    /// equal value, and for a string an equal string. When it is not, the content has to show the new item (see
    /// <see cref="Replace"/>).
    /// </summary>
    internal static bool SameItem<T>(T rendered, T item)
    {
        if (typeof(T).IsValueType)
        {
            return EqualityComparer<T>.Default.Equals(rendered, item);
        }

        if (ReferenceEquals(rendered, item))
        {
            return true;
        }

        // A string is a value: it can't change, and two equal strings render the same, so an equal string is the same
        // item even when it is another object (a constant put back, a string built again, string keys fetched again).
        // Other classes, records included, keep reference identity: an Equals that compares by an Id, or a record's
        // shallow equality over a mutable member, can call a newer object with changed data equal, and the row would
        // keep showing the old one.
        return rendered is string text && item is string other && string.Equals(text, other);
    }

    /// <summary>
    /// Renders the item at <paramref name="index"/> again, in place: what was rendered for it is removed and
    /// disposed, and the new node goes where the old one was. The key, and every other item, stay as they are.
    /// </summary>
    internal void Replace(int index, Func<int, Node> render, Func<int, object?>? item)
    {
        var k = order[index];
        var old = entries[k];
        old.Node.Remove();
        old.Owned.Dispose();
        entries.Remove(k);

        var entry = Build(index, render, item);
        entries[k] = entry;
        rendered[index] = entry;
        Renderer.InsertBefore(index + 1 < count ? rendered[index + 1].Node.Id : anchor.Id, entry.Node.Id);
    }

    // Renders an item inside a scope of its own, which the list disposes when the item goes.
    private Entry Build(int index, Func<int, Node> render, Func<int, object?>? item)
    {
        if (StandaloneRows)
        {
            var previous = Tracker.CurrentOwner;
            Tracker.CurrentOwner = owner;
            try
            {
                // A template row keeps its item itself (the list passes none for them), and takes a new one in place.
                var row = (RowNode)render(index);
                Show.Enter(row, AnimateExit);
                return new Entry(row, row.Row, null);
            }
            finally
            {
                Tracker.CurrentOwner = previous;
            }
        }

        var scope = Scope.ForRow(owner);
        var previousOwner = Tracker.CurrentOwner;
        Tracker.CurrentOwner = scope;
        try
        {
            var node = render(index);
            Show.Enter(node, AnimateExit);
            return new Entry(node, scope, item?.Invoke(index));
        }
        finally
        {
            Tracker.CurrentOwner = previousOwner;
        }
    }

    // The new keys become the order, and the old order becomes the buffer for the next list.
    private void Adopt(object[] newOrder, int newCount)
    {
        Array.Clear(order, 0, count);
        spare = order;
        order = newOrder;
        count = newCount;
    }

    internal bool Contains(object key) => entries.ContainsKey(key);

    // Single-row edits, for a SignalList's changes (see For's IChangeSink). Each costs a lookup and an array shift
    // (a block copy of the keys and entries after the row), never a comparison of every key.

    /// <summary>Builds a row for <paramref name="key"/> at <paramref name="index"/>; false if the key is already here.</summary>
    internal bool InsertAt(int index, object key, Func<int, Node> render, Func<int, object?>? item)
    {
        if ((uint)index > (uint)count || entries.ContainsKey(key))
        {
            return false;
        }

        // Build first: if rendering throws, the list is as it was.
        var entry = Build(index, render, item);
        if (order.Length == count)
        {
            var grown = new object[Math.Max(4, order.Length * 2)];
            Array.Copy(order, grown, count);
            order = grown;
        }

        Array.Copy(order, index, order, index + 1, count - index);
        order[index] = key;
        count++;
        entries[key] = entry;
        rendered.Insert(index, entry);
        Renderer.InsertBefore(index + 1 < count ? rendered[index + 1].Node.Id : anchor.Id, entry.Node.Id);
        return true;
    }

    internal bool RemoveAt(int index)
    {
        if ((uint)index >= (uint)count)
        {
            return false;
        }

        var key = order[index];
        entries.Remove(key, out var entry);
        Array.Copy(order, index + 1, order, index, count - index - 1);
        order[--count] = null!;
        rendered.RemoveAt(index);
        Show.Leave(entry.Node, AnimateExit);
        entry.Owned.Dispose();
        return true;
    }

    internal bool MoveTo(int from, int to)
    {
        if ((uint)from >= (uint)count || (uint)to >= (uint)count)
        {
            return false;
        }

        if (from == to)
        {
            return true;
        }

        var key = order[from];
        var entry = rendered[from];
        if (from < to)
        {
            Array.Copy(order, from + 1, order, from, to - from);
        }
        else
        {
            Array.Copy(order, to, order, to + 1, from - to);
        }

        order[to] = key;
        rendered.RemoveAt(from);
        rendered.Insert(to, entry);
        Renderer.InsertBefore(to + 1 < count ? rendered[to + 1].Node.Id : anchor.Id, entry.Node.Id);
        return true;
    }

    public void Reconcile(object[] newOrder, int newCount, Func<int, Node> render, Func<int, object?>? item)
    {
        var oldCount = count;

        // An empty list: detach every row with one op and dispose them; nothing to diff.
        if (newCount == 0)
        {
            if (oldCount > 1 && !AnimateExit)
            {
                Renderer.RemoveRange(rendered[0].Node.Id, anchor.Id);
            }
            else
            {
                for (var i = 0; i < oldCount; i++)
                {
                    Show.Leave(rendered[i].Node, AnimateExit);
                }
            }

            for (var i = 0; i < oldCount; i++)
            {
                entries[order[i]].Owned.Dispose();
            }

            entries.Clear();
            rendered.Clear();
            Adopt(newOrder, 0);
            return;
        }

        // Skip the common prefix and suffix: they stay where they are. Appending, removing one row or
        // swapping two then only diffs the few keys in between.
        var start = 0;
        while (start < oldCount && start < newCount && Same(order[start], newOrder[start]))
        {
            start++;
        }

        var oldEnd = oldCount;
        var newEnd = newCount;
        while (oldEnd > start && newEnd > start && Same(order[oldEnd - 1], newOrder[newEnd - 1]))
        {
            oldEnd--;
            newEnd--;
        }

        // Two rows changed places and everything between them stayed: move the two, with no lookup tables.
        var length = oldEnd - start;
        if (length >= 2 && newEnd - start == length &&
            Same(order[start], newOrder[newEnd - 1]) && Same(order[oldEnd - 1], newOrder[start]))
        {
            var between = start + 1;
            while (between < oldEnd - 1 && Same(order[between], newOrder[between]))
            {
                between++;
            }

            if (between == oldEnd - 1)
            {
                var first = rendered[start];
                var last = rendered[oldEnd - 1];
                Renderer.InsertBefore(length > 2 ? rendered[start + 1].Node.Id : first.Node.Id, last.Node.Id);
                if (length > 2)
                {
                    Renderer.InsertBefore(oldEnd < oldCount ? rendered[oldEnd].Node.Id : anchor.Id, first.Node.Id);
                }

                rendered[start] = last;
                rendered[oldEnd - 1] = first;
                Adopt(newOrder, newCount);
                return;
            }
        }

        var size = newEnd - start;
        Dictionary<object, int>? index = null;
        HashSet<object>? fresh = null;
        try
        {
            // Validate before touching anything: no key twice among the new ones.
            var old = oldEnd - start;
            fresh = size > 1 || old > 0 ? newKeys ??= new HashSet<object>() : null;
            if (fresh is not null)
            {
                for (var i = start; i < newEnd; i++)
                {
                    if (!fresh.Add(newOrder[i]))
                    {
                        throw DuplicateKey(newOrder[i]);
                    }
                }
            }

            // Does any key of the old middle survive? When none does (a replaced list), nothing asks where an
            // old key was, so the table of old positions is not built.
            var survives = false;
            for (var i = start; !survives && i < oldEnd; i++)
            {
                survives = fresh!.Contains(order[i]);
            }

            if (survives)
            {
                index = oldIndex ??= new Dictionary<object, int>();
                for (var i = start; i < oldEnd; i++)
                {
                    index[order[i]] = i;
                }
            }

            // A middle key that exists but is not in the old middle is a prefix/suffix key, i.e. a duplicate.
            for (var i = start; i < newEnd; i++)
            {
                var k = newOrder[i];
                if (entries.ContainsKey(k) && (index is null || !index.ContainsKey(k)))
                {
                    throw DuplicateKey(k);
                }
            }

            // Remove entries of the old middle that disappeared. Each item is one node and they sit in order
            // before the next item (or the anchor), so when none of the old middle survives (replace)
            // one range op detaches them all.
            if (old > 0)
            {
                var bulk = !survives && old > 1 && !AnimateExit;
                if (bulk)
                {
                    var endId = oldEnd < oldCount ? rendered[oldEnd].Node.Id : anchor.Id;
                    Renderer.RemoveRange(rendered[start].Node.Id, endId);
                }

                for (var i = start; i < oldEnd; i++)
                {
                    var k = order[i];
                    if (!survives || !fresh!.Contains(k))
                    {
                        entries.Remove(k, out var entry);
                        if (!bulk)
                        {
                            Show.Leave(entry.Node, AnimateExit);
                        }

                        entry.Owned.Dispose();
                    }
                }
            }

            // Surviving items that form the longest increasing subsequence of old positions keep their
            // relative order and are never moved; everything else is (re)inserted before its successor.
            if (sequence.Length < size)
            {
                sequence = new int[size];
                predecessor = new int[size];
                stable = new bool[size];
                middle = new Entry[size];
            }

            var anySurvivor = false;
            for (var i = 0; i < size; i++)
            {
                if (index is not null && index.TryGetValue(newOrder[start + i], out var idx))
                {
                    sequence[i] = idx;
                    anySurvivor = true;
                }
                else
                {
                    sequence[i] = -1;
                }
            }

            if (anySurvivor)
            {
                LongestIncreasingSubsequence(size);
            }

            // Build the new items first, in list order: what they register as they are built (the options of a
            // listbox, say) then comes in the order the items are shown.
            for (var i = start; i < newEnd; i++)
            {
                if (sequence[i - start] < 0)
                {
                    var entry = Build(i, render, item);
                    entries[newOrder[i]] = entry;
                    middle[i - start] = entry;
                }
            }

            // Walk the middle backwards so the reference node is always already in position.
            var referenceId = oldEnd < oldCount ? rendered[oldEnd].Node.Id : anchor.Id;
            for (var i = newEnd - 1; i >= start; i--)
            {
                int nodeId;

                if (sequence[i - start] >= 0)
                {
                    middle[i - start] = entries[newOrder[i]];
                    nodeId = middle[i - start].Node.Id;
                    if (!stable[i - start])
                    {
                        Renderer.InsertBefore(referenceId, nodeId);
                    }
                }
                else
                {
                    nodeId = middle[i - start].Node.Id;
                    Renderer.InsertBefore(referenceId, nodeId);
                }

                referenceId = nodeId;
            }

            if (size == oldEnd - start)
            {
                for (var i = 0; i < size; i++)
                {
                    rendered[start + i] = middle[i];
                }
            }
            else
            {
                rendered.RemoveRange(start, oldEnd - start);
                rendered.InsertRange(start, new ArraySegment<Entry>(middle, 0, size));
            }

            Adopt(newOrder, newCount);
        }
        finally
        {
            index?.Clear();
            fresh?.Clear();
            Array.Clear(middle, 0, Math.Min(size, middle.Length));
        }
    }

    private static InvalidOperationException DuplicateKey(object key) =>
        new("Duplicate key in For: " + key);

    /// <summary>Marks positions belonging to a longest increasing subsequence of non-negative values.</summary>
    // Marks in stable the items of sequence[0..size) that form its longest increasing subsequence.
    private void LongestIncreasingSubsequence(int size)
    {
        var tail = tails ??= new List<int>(); // indices into sequence
        tail.Clear();
        Array.Clear(stable, 0, size);

        for (var i = 0; i < size; i++)
        {
            if (sequence[i] < 0)
            {
                continue;
            }

            var lo = 0;
            var hi = tail.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (sequence[tail[mid]] < sequence[i])
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            predecessor[i] = lo > 0 ? tail[lo - 1] : -1;
            if (lo == tail.Count)
            {
                tail.Add(i);
            }
            else
            {
                tail[lo] = i;
            }
        }

        if (tail.Count > 0)
        {
            for (var idx = tail[^1]; idx >= 0; idx = predecessor[idx])
            {
                stable[idx] = true;
            }
        }
    }

    private readonly struct Entry
    {
        public Entry(Node node, IDisposable owned, object? item)
        {
            Node = node;
            Owned = owned;
            Item = item;
        }

        public Node Node { get; }
        // What the list disposes when the item goes: the item's scope, or a standalone row itself.
        public IDisposable Owned { get; }
        // The item the node was rendered for; only kept by lists that render it again when it changes.
        public object? Item { get; }
    }
}