using System;
using System.Diagnostics;

namespace NetWasm.UI.Primitives;

/// <summary>
/// Typeahead for menus, listboxes and selects (WAI-ARIA APG): printable keys move focus to the next item whose
/// text starts with what was typed. Keep one per group, and give it each key the group does not handle itself.
/// </summary>
/// <remarks>
/// <para>
/// The typed text resets once <see cref="Timeout"/> has passed since the last key, measured at the next key, so no
/// timer runs. Typing one character again and again (<c>b</c>, <c>b</c>, <c>b</c>) cycles through the items
/// that start with it.
/// </para>
/// <para>
/// Matching ignores case as <see cref="StringComparison.OrdinalIgnoreCase"/> does, so <c>é</c> finds <c>Élan</c> and
/// <c>д</c> finds <c>Дом</c>, and ignores leading ASCII white space. It uses no culture: the same key matches the
/// same items in every language.
/// </para>
/// <para>
/// Skip keys pressed with Ctrl, Alt or Meta before calling <see cref="Next(string, int, int, Func{int, string}, Func{int, bool}, double)"/>:
/// those are shortcuts, not text.
/// </para>
/// </remarks>
public sealed class Typeahead
{
    private string search = "";
    private double last;

    /// <summary>Milliseconds without a key after which the typed text starts over. 500 by default.</summary>
    public double Timeout { get; set; } = 500;

    /// <summary>
    /// What has been typed so far. After a call to <c>Next</c> it is empty unless the key was taken as typeahead,
    /// so a Space that arrives while it is not empty is part of the text, not a key that selects the item.
    /// </summary>
    public string Search => search;

    /// <summary>Starts over, for example when the menu closes.</summary>
    public void Reset() => search = "";

    /// <summary>
    /// <see cref="Next(string, int, int, Func{int, string}, Func{int, bool}, double)"/> with the current time
    /// from <see cref="Stopwatch"/>.
    /// </summary>
    public int Next(string? key, int from, int count, Func<int, string?> textAt, Func<int, bool>? isDisabled) =>
        Next(key, from, count, textAt, isDisabled, Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

    /// <summary>Adds <paramref name="key"/> to the typed text and finds the item to move to.</summary>
    /// <param name="key">The <c>KeyboardEvent.key</c>. Only a single character is typeahead. A Space is
    /// typeahead only while <see cref="Search"/> is not empty.</param>
    /// <param name="from">The current item, or -1 for none.</param>
    /// <param name="count">The number of items.</param>
    /// <param name="textAt">An item's text, such as its label or a <c>TextValue</c> prop.</param>
    /// <param name="isDisabled">True for an item that is skipped. Null when no item is disabled.</param>
    /// <param name="now">The time in milliseconds, from any clock that only goes forward.</param>
    /// <returns>
    /// The index of the next enabled item, after <paramref name="from"/> and wrapping around, whose text starts with
    /// the typed text. <paramref name="from"/> itself when it still matches a longer text. -1 when the key is not
    /// typeahead or nothing matches.
    /// </returns>
    public int Next(string? key, int from, int count, Func<int, string?> textAt, Func<int, bool>? isDisabled, double now)
    {
        if (search.Length > 0 && now - last > Timeout)
        {
            search = "";
        }

        if (!IsCharacter(key) || (key == " " && search.Length == 0))
        {
            return -1;
        }

        search += key;
        last = now;
        if (count <= 0)
        {
            return -1;
        }

        // "bbb" looks for "b" again; "ba" looks for "ba".
        var needle = IsRepeated(search, key!) ? key! : search;
        var current = from >= 0 && from < count ? from : -1;
        var start = current < 0 ? 0 : current;
        var skipCurrent = needle.Length == key!.Length;   // one character moves on; a longer text may stay
        for (var i = 0; i < count; i++)
        {
            var index = (start + i) % count;
            if ((skipCurrent && index == current) || (isDisabled is not null && isDisabled(index)))
            {
                continue;
            }

            if (StartsWith(textAt(index), needle))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>One character, or one surrogate pair. Not a named key such as Enter or ArrowDown.</summary>
    private static bool IsCharacter(string? key) =>
        key is not null
        && ((key.Length == 1 && key[0] >= ' ' && key[0] != '\u007f')
            || (key.Length == 2 && char.IsHighSurrogate(key[0]) && char.IsLowSurrogate(key[1])));

    private static bool IsRepeated(string text, string key)
    {
        if (text.Length <= key.Length)
        {
            return false;
        }

        // Typed keys are one character or one surrogate pair, so a repeat is the key again and again, whole.
        if (text.Length % key.Length != 0)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i += key.Length)
        {
            if (string.Compare(text, i, key, 0, key.Length, StringComparison.OrdinalIgnoreCase) != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWith(string? text, string prefix)
    {
        if (text is null)
        {
            return false;
        }

        var start = 0;
        while (start < text.Length && IsAsciiSpace(text[start]))
        {
            start++;
        }

        if (text.Length - start < prefix.Length)
        {
            return false;
        }

        // OrdinalIgnoreCase rather than an ASCII fold: labels in other scripts must match what is typed in either case,
        // and its casing data is already in any app that routes (the router compares paths the same way).
        return string.Compare(text, start, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private static bool IsAsciiSpace(char c) => c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f';
}
