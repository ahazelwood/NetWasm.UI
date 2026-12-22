namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can send the scroll position with events (<see cref="ListenerFlags.ScrollPosition"/>):
/// the browser host, through its <c>nwui.scroll</c> module. Only <see cref="DomEvent.Scroll"/> calls
/// <see cref="UseScrollPosition"/>, so only an app that reads the scroll position reaches the browser host's
/// implementation, and the build bundles that module into that app only.
/// </summary>
internal interface IScrollHost
{
    /// <summary>Called once, when the app first reads a scroll position.</summary>
    void UseScrollPosition();
}
