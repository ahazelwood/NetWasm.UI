using System;
using System.Collections.Generic;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>
/// Puts a group's items in the order they are shown, before the keyboard moves through them. Items register as they
/// are built, so a keyed list that moves them, or a conditional that adds one later, leaves the registration order
/// behind the DOM's (issue #91). The DOM is asked once per key press, from the key handler.
/// </summary>
internal static class DomOrder
{
    /// <summary>
    /// Removes <paramref name="item"/>, looking from both ends at once: all items go last first when their list closes,
    /// and first to last when a list that is shown is emptied, and a search from the other end would pass every item
    /// still there each time.
    /// </summary>
    public static void Remove<T>(List<T> items, T item)
        where T : class
    {
        for (int i = 0, j = items.Count - 1; i <= j; i++, j--)
        {
            if (ReferenceEquals(items[j], item))
            {
                items.RemoveAt(j);
                return;
            }

            if (ReferenceEquals(items[i], item))
            {
                items.RemoveAt(i);
                return;
            }
        }
    }

    /// <summary>
    /// Sorts <paramref name="items"/> into document order. True when the order changed, so what was derived from it
    /// (the tab stop, the first enabled item) is derived again.
    /// </summary>
    public static bool Sort<T>(List<T> items, Func<T, int> nodeId)
    {
        var count = items.Count;
        if (count < 2)
        {
            return false;
        }

        Span<int> ids = count <= 64 ? stackalloc int[count] : new int[count];
        Span<int> order = count <= 64 ? stackalloc int[count] : new int[count];
        for (var i = 0; i < count; i++)
        {
            ids[i] = nodeId(items[i]);
        }

        DocumentOrder(ids, order);
        var i0 = 0;
        while (i0 < count && order[i0] == i0)
        {
            i0++;
        }

        if (i0 == count)
        {
            return false;
        }

        var copy = items.ToArray();
        for (var i = i0; i < count; i++)
        {
            items[i] = copy[order[i]];
        }

        return true;
    }
}
