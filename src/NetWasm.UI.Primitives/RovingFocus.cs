using System;

namespace NetWasm.UI.Primitives;

/// <summary>
/// Keyboard navigation for a roving-tabindex group (tabs, menus, toolbars, listboxes): only the active item has
/// <c>tabindex="0"</c>, and the arrow keys, Home and End move between items.
/// </summary>
public static class RovingFocus
{
    /// <summary>
    /// The index to move to from <paramref name="from"/> for <paramref name="key"/>, or -1 when the key does not
    /// navigate. Vertical groups use ArrowUp/ArrowDown, horizontal ones ArrowLeft/ArrowRight; both wrap around.
    /// </summary>
    public static int Move(string? key, int from, int count, bool vertical = false) =>
        Move(key, from, count, vertical, rtl: false, isDisabled: null, loop: true);

    /// <summary>
    /// The index to move to from <paramref name="from"/> for <paramref name="key"/>, skipping disabled items.
    /// </summary>
    /// <param name="key">The <c>KeyboardEvent.key</c>: ArrowUp/ArrowDown (vertical) or ArrowLeft/ArrowRight
    /// (horizontal), Home or End.</param>
    /// <param name="from">The current item. Out of range (-1 for none), the next key moves to the first enabled
    /// item and the previous key to the last.</param>
    /// <param name="count">The number of items.</param>
    /// <param name="vertical">Use ArrowUp/ArrowDown instead of ArrowLeft/ArrowRight.</param>
    /// <param name="rtl">The group is laid out right to left (<c>dir="rtl"</c>): in a horizontal group ArrowLeft
    /// moves to the next item and ArrowRight to the previous one. Ignored when <paramref name="vertical"/>.</param>
    /// <param name="isDisabled">True for an item that the keys skip. Null when no item is disabled.</param>
    /// <param name="loop">Wrap from the last item to the first and back. Without it, the keys stop at the ends.</param>
    /// <returns>The index of an enabled item, or -1 when the key does not navigate, every item is disabled, or
    /// there is no enabled item before the end of a group that does not loop.</returns>
    public static int Move(string? key, int from, int count, bool vertical, bool rtl = false,
        Func<int, bool>? isDisabled = null, bool loop = true)
    {
        if (count <= 0)
        {
            return -1;
        }

        var inRange = from >= 0 && from < count;
        var next = vertical ? "ArrowDown" : rtl ? "ArrowLeft" : "ArrowRight";
        var previous = vertical ? "ArrowUp" : rtl ? "ArrowRight" : "ArrowLeft";
        if (key == next)
        {
            return Find(inRange ? from + 1 : 0, 1, count, isDisabled, loop);
        }

        if (key == previous)
        {
            return Find(inRange ? from - 1 : count - 1, -1, count, isDisabled, loop);
        }

        return key switch
        {
            "Home" => Find(0, 1, count, isDisabled, loop: false),
            "End" => Find(count - 1, -1, count, isDisabled, loop: false),
            _ => -1,
        };
    }

    /// <summary>
    /// The keys <see cref="Move(string?, int, int, bool, bool, Func{int, bool}?, bool)"/> navigates with, as a
    /// <see cref="NetWasm.UI.Dom.ListenerFlags.PreventDefaultKeys"/> list: the group's arrow keys, Home and End.
    /// </summary>
    internal static string Keys(bool vertical) => vertical ? "ArrowUp ArrowDown Home End" : "ArrowLeft ArrowRight Home End";

    /// <summary>The first enabled index from <paramref name="start"/> in steps of <paramref name="step"/>, or -1.</summary>
    private static int Find(int start, int step, int count, Func<int, bool>? isDisabled, bool loop)
    {
        var index = start;
        for (var i = 0; i < count; i++, index += step)
        {
            if (index < 0 || index >= count)
            {
                if (!loop)
                {
                    return -1;
                }

                index = index < 0 ? count - 1 : 0;
            }

            if (isDisabled is null || !isDisabled(index))
            {
                return index;
            }
        }

        return -1;
    }
}
