namespace NetWasm.UI;

/// <summary>
/// The selected part of a text field's value (<see cref="Element.GetSelectionRange"/>), as indexes into the string
/// (UTF-16 code units, like <c>string</c>'s own): <c>value[Start..End]</c> is the selected text. With nothing selected,
/// both are the caret's position.
/// </summary>
public readonly struct SelectionRange
{
    public SelectionRange(int start, int end)
    {
        Start = start;
        End = end;
    }

    /// <summary><c>selectionStart</c>: the index of the first selected character.</summary>
    public int Start { get; }

    /// <summary><c>selectionEnd</c>: the index after the last selected character.</summary>
    public int End { get; }

    /// <summary>True when nothing is selected: there is only a caret, at <see cref="Start"/>.</summary>
    public bool IsCollapsed => Start == End;
}
