namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can read and set the page's text selection: the browser host, through its
/// <c>nwui.textselection</c> module. Apart from <see cref="ISelectionHost"/>, as a page's bundle holds every function of a
/// module the app imports from: a masked field must not carry the walk over an element's text.
/// </summary>
internal interface ITextSelectionHost
{
    /// <summary>The part of the selection inside node <paramref name="id"/>; null when there is none, or no such node.</summary>
    SelectionRange? GetTextSelection(int id);

    /// <summary>Selects text inside node <paramref name="id"/>; does nothing when it doesn't exist.</summary>
    void SetTextSelection(int id, SelectionRange range);

    /// <summary>The selected text of the page; empty when there is none.</summary>
    string SelectedText();
}
