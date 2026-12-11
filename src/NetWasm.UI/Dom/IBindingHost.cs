namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host with model binding support of its own: the browser host, whose <c>nwui.binding</c>
/// module reports an event's input data (<see cref="DomEvent.IsComposing"/>, <see cref="DomEvent.Values"/>, a
/// contenteditable element's text) and applies a bound <c>&lt;select&gt;</c>'s value or selection again when its
/// options arrive. Only the binders and <see cref="DomEvent"/>'s input data call <see cref="UseBinding"/>, so only an
/// app that binds reaches the browser host's implementation, and the build bundles that module into that app only.
/// </summary>
internal interface IBindingHost
{
    /// <summary>Called once, when the app first binds or reads an event's input data.</summary>
    void UseBinding();
}
