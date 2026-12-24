namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can tell which pointer the event whose handler is running is about: the browser host,
/// through its <c>nwui.pointer</c> module. Apart from <see cref="IEventHost"/>, as a page's bundle holds every function of
/// a module the app imports from: a slider that follows a pointer must not carry the drag and clipboard reads. A host
/// without it (prerender, server) answers as if the call came too late.
/// </summary>
internal interface IPointerHost
{
    /// <summary><c>pointerId</c> of the event being dispatched; -1 when there is no such event, or it has none.</summary>
    int PointerId();
}
