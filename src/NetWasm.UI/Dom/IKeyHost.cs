namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that knows whether an input method composes text: the browser host, through its
/// <c>nwui.keys</c> module. Only a template's <c>:keys</c> list asks, so it is apart from <see cref="IEventHost"/> for the
/// reason given at <see cref="IPointerHost"/>. A host without it (prerender, server) has no input method.
/// </summary>
internal interface IKeyHost
{
    /// <summary>Whether the event being dispatched belongs to a composition: its Enter commits the text and isn't the app's.</summary>
    bool Composes();
}
