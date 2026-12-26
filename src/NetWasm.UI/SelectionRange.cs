namespace NetWasm.UI;

/// <summary>
/// The selected part of a text field's value (<see cref="Element.GetSelectionRange"/>) or of an element's text
/// (<see cref="Element.GetTextSelection"/>), as indexes into the string (UTF-16 code units, like <c>string</c>'s own):
/// <c>value[Start..End]</c> is the selected text. With nothing selected, both are the caret's position.
/// </summary>
public readonly struct SelectionRange
{
    /// <param name="start">The index of the first selected character.</param>
    /// <param name="end">The index after the last selected character.</param>
    /// <param name="isBackward">See <see cref="IsBackward"/>.</param>
    public SelectionRange(int start, int end, bool isBackward = false)
    {
        Start = start;
        End = end;
        IsBackward = isBackward;
    }

    /// <summary>The index of the first selected character (<c>selectionStart</c>).</summary>
    public int Start { get; }

    /// <summary>The index after the last selected character (<c>selectionEnd</c>).</summary>
    public int End { get; }

    /// <summary>
    /// True when the selection was made from its end to its start, so Shift with an arrow key moves
    /// <see cref="Start"/>; else it moves <see cref="End"/>.
    /// </summary>
    public bool IsBackward { get; }

    /// <summary>True when nothing is selected: there is only a caret, at <see cref="Start"/>.</summary>
    public bool IsCollapsed => Start == End;
}
