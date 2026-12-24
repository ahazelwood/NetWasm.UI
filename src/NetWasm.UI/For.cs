using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Keyed list rendering. Each item is built once inside its own scope. When the list changes,
/// removed keys are disposed, new keys are built, and only items whose relative order changed
/// are moved. A key that stays but has a different item (another object, or for a value type or
/// a string a value that is not equal) is disposed and built again for that item, in the same place.
/// </summary>
public sealed class For<T, TKey> : Fragment, IRowKeys<TKey>
    where TKey : notnull
{
    private KeyedList? keyed;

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
        // A scope for the rows, so that they can wait for the list's effect (see Scope.DrivenBy).
        var scope = new Scope();
        var keyed = this.keyed = new KeyedList(parent, scope)
        {
            AnimateExit = animateExit,
            StandaloneRows = rows is { Standalone: true },
        };

        var effect = new Effect(() =>
        {
            var list = items();
            Tracker.Untracked(() =>
            {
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
                // A template row keeps its item itself, and may take a new one in place.
                Func<int, object?>? itemAt = keyIsItem || rows is not null ? null : i => list[i];
                keyed.Reconcile(keys, count, renderAt, itemAt);
                if (rows is not null)
                {
                    rows.Refresh(keyed, list, renderAt);
                }
                else if (itemAt is not null)
                {
                    // A key that stays but has a different item is rendered again for it, in the same place: the
                    // content was built once, for the old item. (A cleanup can dispose the list: it unmounts the app, say.)
                    for (var i = 0; i < count && !keyed.IsDisposed; i++)
                    {
                        if (!KeyedList.SameItem((T)keyed.ItemAt(i)!, list[i]))
                        {
                            keyed.Replace(i, renderAt, itemAt);
                        }
                    }
                }

                keyed.Rethrow();
            });
        });
        scope.DrivenBy(effect);
    }

    /// <summary>
    /// A list over a <see cref="SignalList{T}"/>: the list's changes are applied to their rows one at a time (see
    /// <see cref="Replay"/>). Built only by the <c>Func&lt;SignalList&lt;T&gt;&gt;</c> overloads, so an app that never
    /// uses a SignalList compiles none of it, and a list over anything else runs exactly the code it ran before.
    /// </summary>
    internal static For<T, TKey> Replaying(Func<SignalList<T>> source, Func<T, TKey> key, Func<T, Node> render,
        RowBindings<T>? rows, bool keyIsItem)
    {
        var replay = new Replay(source);
        var list = rows is null ? new For<T, TKey>(replay.Items, key, render, keyIsItem) : new For<T, TKey>(replay.Items, key, rows, keyIsItem);
        replay.List = list;
        return list;
    }

    /// <summary>
    /// The items a replaying list reads (see <see cref="Replaying"/>). When the SignalList is the one the rows last
    /// showed, and the change that showed it ran to the end, its changes since are applied to their rows here: an
    /// insert builds one row, a removal disposes one, a move moves one node. The list's diff then gets no items, and
    /// <see cref="KeyedList.Replayed"/> tells it the rows are already right. Anything else (the first run, another
    /// SignalList, changes the log no longer holds, a change that doesn't fit, or a change before this one that threw
    /// part way) gets the SignalList itself, and the usual keyed diff brings the rows in line from whatever state
    /// they are in.
    /// </summary>
    private sealed class Replay(Func<SignalList<T>> source) : IChangeSink
    {
        internal For<T, TKey> List = null!;
        // The SignalList the rows were last brought in line with, and its version then.
        private IChangeLog? seen;
        private int seenVersion;

        internal IReadOnlyList<T> Items()
        {
            var list = source();
            // Tracked here, in the list's effect, so it re-runs on each change of the SignalList.
            IChangeLog log = list;
            log.Track();
            var keyed = List.keyed!;
            var same = ReferenceEquals(log, seen);
            var replay = same && keyed.Replay != KeyedList.Unfinished;
            var since = seenVersion;
            seen = log;
            seenVersion = log.Version;
            keyed.Begin();
            if (replay && Tracker.Untracked(() => log.Replay(since, this)))
            {
                keyed.Rethrow();
                keyed.Replay = KeyedList.Replayed;
                return Array.Empty<T>();
            }

            // A Touch(index) not applied above (the log no longer holds it, or a change before it didn't fit): the
            // diff keeps rows whose item is the same object, so every row binds or renders again first. This costs as
            // much as the diff, which falling back already made O(n).
            if (same && log.LastTouch > since)
            {
                Tracker.Untracked(TouchAll);
                if (keyed.IsDisposed)
                {
                    // A row's cleanup unmounted the app: the list is cleared, and a diff would build rows into it.
                    keyed.Replay = KeyedList.Replayed;
                    return Array.Empty<T>();
                }
            }

            return list;
        }

        private void TouchAll()
        {
            var keyed = List.keyed!;
            for (var i = 0; i < keyed.Count && !keyed.IsDisposed; i++)
            {
                if (List.rows is not null)
                {
                    keyed.Invalidate(keyed.KeyAt(i));
                }
                else
                {
                    var t = List.keyIsItem ? (T)keyed.KeyAt(i) : (T)keyed.ItemAt(i)!;
                    keyed.Replace(i, _ => List.render(t), Keeps ? _ => t : null);
                }
            }
        }

        // Whether the list keeps each row's item, to render a key again when its item changes.
        private bool Keeps => !List.keyIsItem && List.rows is null;

        // IChangeSink: one change, applied to its row. Each returns false, before changing anything, when the change
        // can't be applied as a single-row edit (a key that would appear twice); the caller then diffs. A cleanup
        // can dispose the list (it unmounts the app, say): what is left then has nothing to apply to.
        bool IChangeSink.Insert(int index, object? item)
        {
            var keyed = List.keyed!;
            if (keyed.IsDisposed)
            {
                return true;
            }

            var t = (T)item!;
            return keyed.InsertAt(index, List.key(t), _ => List.render(t), Keeps ? _ => t : null);
        }

        bool IChangeSink.Remove(int index) => List.keyed!.IsDisposed || List.keyed!.RemoveAt(index);

        bool IChangeSink.Move(int from, int to) => List.keyed!.IsDisposed || List.keyed!.MoveTo(from, to);

        bool IChangeSink.Set(int index, object? item)
        {
            var keyed = List.keyed!;
            if (keyed.IsDisposed)
            {
                return true;
            }

            var t = (T)item!;
            var k = List.key(t);
            if (!EqualityComparer<TKey>.Default.Equals((TKey)keyed.KeyAt(index), k))
            {
                // Another key at this index: the old row goes and a new one is built. A key already elsewhere is a
                // duplicate, and the diff reports it before anything changes. The index is in range (its key was just
                // read), so the removal always fits.
                if (keyed.Contains(k))
                {
                    return false;
                }

                keyed.RemoveAt(index);
                return keyed.IsDisposed || keyed.InsertAt(index, k, _ => List.render(t), Keeps ? _ => t : null);
            }

            if (List.rows is { } rows)
            {
                rows.RefreshAt(keyed, index, t, _ => List.render(t));
            }
            else if (Keeps && !KeyedList.SameItem((T)keyed.ItemAt(index)!, t))
            {
                keyed.Replace(index, _ => List.render(t), _ => t);
            }

            return true;
        }

        bool IChangeSink.Refresh(int index, object? item)
        {
            var keyed = List.keyed!;
            if (keyed.IsDisposed)
            {
                return true;
            }

            var t = (T)item!;
            if (List.rows is not null)
            {
                // A template row binds again, in place.
                keyed.Invalidate(keyed.KeyAt(index));
            }
            else
            {
                keyed.Replace(index, _ => List.render(t), Keeps ? _ => t : null);
            }

            return true;
        }
    }
}

/// <summary>The non-generic part of <see cref="For{T, TKey}"/>: diffs boxed keys and moves DOM nodes.</summary>
internal sealed class KeyedList : IDisposable
{
    private readonly Anchor anchor = new();
    private readonly Scope? owner;
    // Each item's entry sits in a slot of `slots`; `entries` maps a key to its slot and `at` holds the slots in list
    // order. Slots rather than Dictionary<object, Entry> and List<Entry>: the Wasm compiler gives every generic
    // instantiation code of its own, and these two existed for this class alone, while Dictionary<object, int> is
    // there anyway (oldIndex) and arrays need none. A slot stays put while its item lives, so moving an item only
    // moves an int, and Replace renders into the same slot without touching the map.
    private readonly Dictionary<object, int> entries = new();
    private Entry[] slots = Array.Empty<Entry>();
    private int slotCount;
    // Released slots, reused before slots grows; at most one per slot, so it never outgrows slots.
    private int[] free = Array.Empty<int>();
    private int freeCount;
    // The keys in list order, and the buffer the next list's keys are written into. They change places after each
    // reconcile, so a list change allocates neither.
    private object[] order = Array.Empty<object>();
    private object[] spare = Array.Empty<object>();
    private int count;
    // The items' slots, in the same order as their keys: at[i] is the slot of order[i].
    private int[] at = Array.Empty<int>();
    // What the middle of a diff needs, kept from one reconcile to the next and emptied after each.
    private Dictionary<object, int>? oldIndex;
    // The new middle's keys, to find duplicates and survivors. A Dictionary rather than a HashSet<object>: the module
    // already has Dictionary<object, int> (oldIndex, entries), and each generic instantiation is code of its own.
    private Dictionary<object, int>? newKeys;
    private List<int>? tails;
    private int[] sequence = Array.Empty<int>();
    private int[] predecessor = Array.Empty<int>();
    private bool[] stable = Array.Empty<bool>();
    private int[] middle = Array.Empty<int>();

    // The first error of a row disposed in the change under way (see Discard).
    private ExceptionDispatchInfo? error;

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

    internal Node NodeAt(int index) => slots[at[index]].Node;

    /// <summary>The item the content at <paramref name="index"/> was rendered for, when the list keeps items.</summary>
    internal object? ItemAt(int index) => slots[at[index]].Item;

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

    /// <summary>
    /// What a list over a SignalList (see <see cref="For{T, TKey}"/>'s Replay) is doing with these rows; 0 for any other
    /// list. Apps with no SignalList pay only for this field, a store in Rethrow and a check in Reconcile.
    /// </summary>
    internal byte Replay;

    /// <summary>The changes were applied row by row: the diff that follows, of no items, leaves the rows as they are.</summary>
    internal const byte Replayed = 1;

    /// <summary>
    /// A change is under way. <see cref="Rethrow"/>, the last step of every change that ran to the end, clears it; still
    /// set at the next change, the last one threw part way, so the rows may not match the list and the next change is a
    /// diff, not a replay.
    /// </summary>
    internal const byte Unfinished = 2;

    /// <summary>
    /// Starts a change of a list over a SignalList. Drops an error kept by a change that a row's render ended (a
    /// cleanup threw, then a later insert): the render's error was the one to report, and this change's Rethrow would
    /// throw the old one as its own. Here and not in Reconcile, which a replay that stops part way goes on to: the
    /// errors that replay kept are this change's, and still have to come out.
    /// </summary>
    internal void Begin()
    {
        Replay = Unfinished;
        error = null;
    }

    internal bool Contains(object key) => entries.ContainsKey(key);

    // The row with this key, if any, binds again (see IRowKeys).
    internal void Invalidate(object key)
    {
        if (entries.TryGetValue(key, out var slot) && slots[slot].Node is RowNode node)
        {
            node.Row.MarkDirty();
        }
    }

    public void Dispose()
    {
        IsDisposed = true;
        error = null; // Left by a change that a row's own render ended, and reported then.
        for (var i = count - 1; i >= 0; i--)
        {
            Discard(slots[at[i]].Owned);
        }

        ClearSlots();
        Array.Clear(order, 0, count);
        count = 0;
        Rethrow();
    }

    // Disposes a row that left, keeping the first error (a cleanup that throws, when App.OnError rethrows it) for Rethrow:
    // thrown here, it would leave the other rows that go undisposed, and the list holding rows that are no longer on the
    // page. A field and calls that are not inlined, as several places use them: about 400 bytes less Wasm in an app with a
    // list. A slot is empty when a row's render or cleanup unmounts the app part way through a change that released it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Discard(IDisposable? owned)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception ex)
        {
            error ??= ExceptionDispatchInfo.Capture(ex);
        }
    }

    // Disposes a row whose render threw, or one built before it in the same change. The render's error is the one to
    // report: see ErrorHandling.Undoing. (Rethrow is not called after it, so one App.OnError rethrew goes no further.)
    private void Undo(IDisposable? owned)
    {
        var previous = ErrorHandling.Undoing;
        ErrorHandling.Undoing = true;
        Discard(owned);
        ErrorHandling.Undoing = previous;
    }

    /// <summary>Throws the first error kept since the change began, if any. Whoever calls <see cref="Reconcile"/> or
    /// <see cref="Replace"/> calls it last, when every row shows its item.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void Rethrow()
    {
        Replay = 0;
        var first = error;
        error = null;
        first?.Throw();
    }

    // Puts an entry in a free slot (a released one first) and returns the slot.
    private int Store(Entry entry)
    {
        int slot;
        if (freeCount > 0)
        {
            slot = free[--freeCount];
        }
        else
        {
            if (slotCount == slots.Length)
            {
                var grown = new Entry[Math.Max(8, slots.Length * 2)];
                Array.Copy(slots, 0, grown, 0, slotCount);
                slots = grown;
            }

            slot = slotCount++;
        }

        slots[slot] = entry;
        return slot;
    }

    // Empties a slot (so it holds no node or item) and keeps it for the next Store; returns what it held.
    private Entry Release(int slot)
    {
        var entry = slots[slot];
        slots[slot] = default;
        if (freeCount == free.Length)
        {
            var grown = new int[Math.Max(8, free.Length * 2)];
            Array.Copy(free, 0, grown, 0, freeCount);
            free = grown;
        }

        free[freeCount++] = slot;
        return entry;
    }

    // Forgets every key and empties every slot; the arrays keep their size for the next list, as the dictionary does.
    private void ClearSlots()
    {
        entries.Clear();
        Array.Clear(slots, 0, slotCount);
        slotCount = 0;
        freeCount = 0;
    }

    // Room for `size` positions in `at`, keeping the first `keep`.
    private void EnsurePositions(int size, int keep)
    {
        if (at.Length < size)
        {
            var grown = new int[Math.Max(size, at.Length * 2)];
            Array.Copy(at, 0, grown, 0, keep);
            at = grown;
        }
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
        // The key keeps its slot: only what the slot holds changes.
        var slot = at[index];
        var old = slots[slot];
        old.Node.Remove();
        Discard(old.Owned);
        if (IsDisposed)
        {
            return;
        }

        // try/finally with a flag rather than catch and rethrow: the render's exception passes through untouched.
        Entry entry = default;
        var done = false;
        try
        {
            entry = Build(index, render, item);
            done = true;
        }
        finally
        {
            // A render that disposed the list (by unmounting the app, say) has already cleared it: nothing to drop.
            if (!done && !IsDisposed)
            {
                DropKey(index, slot);
            }
        }

        slots[slot] = entry;
        Renderer.InsertBefore(index + 1 < count ? NodeAt(index + 1).Id : anchor.Id, entry.Node.Id);
    }

    // After a change that failed part way: keeps in the order only the keys that still have their slot, in the same
    // order. O(n), no allocation.
    // The rollbacks live in methods of their own: NetWasm compiles Reconcile and Replace more than once (a copy for
    // lists with no item signal), and code written inline there is paid for in each copy.

    /// <summary>
    /// A new item's render threw part way through a change. The rows that left are already gone (from the page, the
    /// slots and the keys); the new rows built before it are not on the page yet. Takes those back out, and keeps in
    /// the order only the rows still on the page, so the next change diffs against what is really there.
    /// </summary>
    private void TakeBack(object[] newOrder, int start, int built)
    {
        for (var i = start; i < built; i++)
        {
            if (sequence[i - start] < 0 && entries.Remove(newOrder[i]))
            {
                var entry = Release(middle[i - start]);
                entry.Node.Remove();
                Undo(entry.Owned);
            }
        }

        DropGone();
    }

    /// <summary>
    /// A row rendered again in place threw. Its old content is already removed and disposed: the key goes too, so the
    /// list holds only rows on the page and the next change renders this item afresh.
    /// </summary>
    private void DropKey(int index, int slot)
    {
        entries.Remove(order[index]);
        Release(slot);
        DropGone();
    }

    private void DropGone()
    {
        var kept = 0;
        for (var i = 0; i < count; i++)
        {
            if (entries.TryGetValue(order[i], out var slot) && slot == at[i])
            {
                order[kept] = order[i];
                at[kept] = at[i];
                kept++;
            }
        }

        Array.Clear(order, kept, count - kept);
        count = kept;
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
        var done = false;
        try
        {
            var node = render(index);
            Show.Enter(node, AnimateExit);
            var entry = new Entry(node, scope, item?.Invoke(index));
            done = true;
            return entry;
        }
        finally
        {
            Tracker.CurrentOwner = previousOwner;
            if (!done)
            {
                // The row never joins the list, so nothing else would dispose what it set up before it threw.
                Undo(scope);
            }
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

    public void Reconcile(object[] newOrder, int newCount, Func<int, Node> render, Func<int, object?>? item)
    {
        if (Replay == 0)
        {
            error = null; // Left by a change that a row's own render ended.
        }
        else if (Replay == Replayed)
        {
            Replay = 0;
            return;
        }

        var oldCount = count;

        // An empty list: detach every row with one op and dispose them; nothing to diff.
        if (newCount == 0)
        {
            if (oldCount > 1 && !AnimateExit)
            {
                Renderer.RemoveRange(NodeAt(0).Id, anchor.Id);
            }
            else
            {
                for (var i = 0; i < oldCount; i++)
                {
                    Show.Leave(NodeAt(i), AnimateExit);
                }
            }

            for (var i = 0; i < oldCount; i++)
            {
                Discard(slots[at[i]].Owned);
            }

            ClearSlots();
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
                var first = at[start];
                var last = at[oldEnd - 1];
                var firstId = slots[first].Node.Id;
                Renderer.InsertBefore(length > 2 ? NodeAt(start + 1).Id : firstId, slots[last].Node.Id);
                if (length > 2)
                {
                    Renderer.InsertBefore(oldEnd < oldCount ? NodeAt(oldEnd).Id : anchor.Id, firstId);
                }

                at[start] = last;
                at[oldEnd - 1] = first;
                Adopt(newOrder, newCount);
                return;
            }
        }

        var size = newEnd - start;
        Dictionary<object, int>? index = null;
        Dictionary<object, int>? fresh = null;
        try
        {
            // Validate before touching anything: no key twice among the new ones.
            var old = oldEnd - start;
            fresh = size > 1 || old > 0 ? newKeys ??= new Dictionary<object, int>() : null;
            if (fresh is not null)
            {
                for (var i = start; i < newEnd; i++)
                {
                    if (!fresh.TryAdd(newOrder[i], 0))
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
                survives = fresh!.ContainsKey(order[i]);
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
            // one range op detaches them all. When some survive, each leaving row goes by its own op, which finds
            // it wherever other code moved it and never takes a survivor along. All go before any is released, so
            // the host gets one sequence of removals: WebKit's does it last first, as removing <li> from the front
            // is quadratic there (see removeFromEnd in dom.mjs). Rows that animate out start their exit one by one.
            if (old > 0)
            {
                if (!survives && old > 1 && !AnimateExit)
                {
                    var endId = oldEnd < oldCount ? NodeAt(oldEnd).Id : anchor.Id;
                    Renderer.RemoveRange(NodeAt(start).Id, endId);
                }
                else if (!AnimateExit)
                {
                    for (var i = start; i < oldEnd; i++)
                    {
                        if (!survives || !fresh!.ContainsKey(order[i]))
                        {
                            NodeAt(i).Remove();
                        }
                    }
                }

                // Ends when a cleanup disposes the list (it unmounts the app, say), which empties what this reads.
                for (var i = start; i < oldEnd && !IsDisposed; i++)
                {
                    var k = order[i];
                    if ((!survives || !fresh!.ContainsKey(k)) && entries.Remove(k))
                    {
                        var entry = Release(at[i]);
                        if (AnimateExit)
                        {
                            Show.Leave(entry.Node, true);
                        }

                        Discard(entry.Owned);
                    }
                }

                if (IsDisposed)
                {
                    return;
                }
            }

            // Surviving items that form the longest increasing subsequence of old positions keep their
            // relative order and are never moved; everything else is (re)inserted before its successor.
            if (sequence.Length < size)
            {
                sequence = new int[size];
                predecessor = new int[size];
                stable = new bool[size];
                middle = new int[size];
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
            var built = start;
            var complete = false;
            try
            {
                for (; built < newEnd; built++)
                {
                    if (sequence[built - start] < 0)
                    {
                        var slot = Store(Build(built, render, item));
                        entries[newOrder[built]] = slot;
                        middle[built - start] = slot;
                    }
                }

                complete = true;
            }
            finally
            {
                // try/finally with a flag rather than catch, so the render's exception passes through untouched. (A
                // render that disposed the list itself, by unmounting the app, say, leaves nothing to take back.)
                if (!complete && !IsDisposed)
                {
                    TakeBack(newOrder, start, built);
                }
            }

            // Walk the middle backwards so the reference node is always already in position.
            var referenceId = oldEnd < oldCount ? NodeAt(oldEnd).Id : anchor.Id;
            for (var i = newEnd - 1; i >= start; i--)
            {
                int nodeId;

                if (sequence[i - start] >= 0)
                {
                    middle[i - start] = entries[newOrder[i]];
                    nodeId = slots[middle[i - start]].Node.Id;
                    if (!stable[i - start])
                    {
                        Renderer.InsertBefore(referenceId, nodeId);
                    }
                }
                else
                {
                    nodeId = slots[middle[i - start]].Node.Id;
                    Renderer.InsertBefore(referenceId, nodeId);
                }

                referenceId = nodeId;
            }

            // The suffix moves to follow the new middle (Array.Copy handles the overlap), then the middle goes in.
            if (size != oldEnd - start)
            {
                EnsurePositions(newCount, oldCount);
                Array.Copy(at, oldEnd, at, start + size, oldCount - oldEnd);
            }

            Array.Copy(middle, 0, at, start, size);

            Adopt(newOrder, newCount);
        }
        finally
        {
            index?.Clear();
            fresh?.Clear();
        }
    }

    // Single-row edits, for a list that reports its own changes one at a time (an insert, a removal or a move at an
    // index) instead of a new list to diff. Each costs a lookup and a block copy of the positions after the row, never
    // a comparison of every key. Each returns false, changing nothing, when the edit doesn't fit the list (an index out
    // of range, or a key that is already here); the caller then diffs the whole list instead. As with Reconcile, the
    // caller calls Rethrow when its edits are done, and checks IsDisposed between them: a row's cleanup can dispose
    // the list.
    //
    // Every row in `order` is on the page, also after a change whose render threw (TakeBack and DropKey keep it so),
    // so an edit needs no check for rows a failed change left behind, and the row after an index is the one to go
    // before.

    /// <summary>Builds a row for <paramref name="key"/> at <paramref name="index"/>; false if the key is already here.</summary>
    internal bool InsertAt(int index, object key, Func<int, Node> render, Func<int, object?>? item)
    {
        if ((uint)index > (uint)count || entries.ContainsKey(key))
        {
            return false;
        }

        // Built before anything changes: a row whose render throws is left out, the list stays as it was, and the
        // error goes to the caller.
        var entry = Build(index, render, item);
        if (IsDisposed)
        {
            // The render unmounted the app without throwing: Dispose has already cleared the list, so the row joins
            // nothing and nothing else would dispose it.
            Discard(entry.Owned);
            return true;
        }

        var slot = Store(entry);
        entries[key] = slot;
        // `order` changes places with `spare` after each diff, so it can be exactly full while `at` has room.
        if (order.Length == count)
        {
            var grown = new object[Math.Max(8, order.Length * 2)];
            Array.Copy(order, 0, grown, 0, count);
            order = grown;
        }

        EnsurePositions(count + 1, count);
        Array.Copy(order, index, order, index + 1, count - index);
        Array.Copy(at, index, at, index + 1, count - index);
        order[index] = key;
        at[index] = slot;
        count++;
        Renderer.InsertBefore(NextNodeId(index + 1), entry.Node.Id);
        return true;
    }

    /// <summary>Removes the row at <paramref name="index"/>, as a diff removes a key that left; false if out of range.</summary>
    internal bool RemoveAt(int index)
    {
        if ((uint)index >= (uint)count)
        {
            return false;
        }

        // Out of the list first, then off the page, and disposed last: a cleanup that disposes the list (it unmounts
        // the app, say) finds it whole without this row, and nothing here runs after it.
        var key = order[index];
        var slot = at[index];
        Array.Copy(order, index + 1, order, index, count - index - 1);
        Array.Copy(at, index + 1, at, index, count - index - 1);
        order[--count] = null!;
        entries.Remove(key);
        var entry = Release(slot);
        Show.Leave(entry.Node, AnimateExit);
        Discard(entry.Owned);
        return true;
    }

    /// <summary>Moves the row at <paramref name="from"/> to <paramref name="to"/>; false if either is out of range.</summary>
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

        // The rows between shift by one toward `from`; the moved row's node then goes before whatever follows `to`.
        var key = order[from];
        var slot = at[from];
        if (from < to)
        {
            Array.Copy(order, from + 1, order, from, to - from);
            Array.Copy(at, from + 1, at, from, to - from);
        }
        else
        {
            Array.Copy(order, to, order, to + 1, from - to);
            Array.Copy(at, to, at, to + 1, from - to);
        }

        order[to] = key;
        at[to] = slot;
        Renderer.InsertBefore(NextNodeId(to + 1), slots[slot].Node.Id);
        return true;
    }

    // The node a row placed at `index - 1` goes before: the next row's, or the anchor after the last row.
    private int NextNodeId(int index)
    {
        return index < count ? NodeAt(index).Id : anchor.Id;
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