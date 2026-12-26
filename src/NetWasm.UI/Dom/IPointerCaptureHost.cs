namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can tell whether an element holds a pointer: the browser host, through its
/// <c>nwui.capture</c> module. Only <see cref="Element.HasPointerCapture"/> reaches it. Apart from
/// <see cref="IPointerHost"/>, as a page's bundle holds every function of a module the app imports from, and a slider
/// that keeps track of its drag never asks this.
/// </summary>
internal interface IPointerCaptureHost
{
    /// <summary>Whether node <paramref name="id"/> captured the pointer; false when the node doesn't exist.</summary>
    bool HasPointerCapture(int id, int pointerId);
}
