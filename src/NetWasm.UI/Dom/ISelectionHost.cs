namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can read the selection of a text field: the browser host, through its
/// <c>nwui.selection</c> module. Only <see cref="Element.GetSelectionRange"/> reaches it, so the build bundles that module
/// only into apps that read a selection. Setting one needs no host support: it is a DOM method call
/// (<see cref="Op.Call"/>).
/// </summary>
internal interface ISelectionHost
{
    /// <summary>
    /// The selection of node <paramref name="id"/>; null when it doesn't exist, isn't a text field, or is an input whose
    /// type has no selection (<c>number</c>, <c>email</c>, <c>date</c>, <c>checkbox</c>…).
    /// </summary>
    SelectionRange? GetSelectionRange(int id);
}
