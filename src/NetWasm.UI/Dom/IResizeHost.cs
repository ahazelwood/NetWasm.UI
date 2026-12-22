namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can send an element's rect with each resize observation: the browser host, through
/// its <c>nwui.resize</c> module. Only <see cref="Html.OnResize"/> calls <see cref="UseResizeRects"/>, so only an app
/// that observes sizes reaches the browser host's implementation, and the build bundles that module into that app only.
/// A host without it sends no rect, and the handler reads one (<see cref="Element.GetRect"/>).
/// </summary>
internal interface IResizeHost
{
    /// <summary>Called once, when the app first observes a size.</summary>
    void UseResizeRects();
}
