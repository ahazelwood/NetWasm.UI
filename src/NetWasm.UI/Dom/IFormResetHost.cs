using System;

namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can tell that a control's form was reset: the browser host, through its
/// <c>nwui.formreset</c> module. Only <see cref="Html.OnFormReset"/> reaches it, so the build bundles that module into apps
/// that use it only. With a host without it (prerender, server) the handler never runs.
/// </summary>
internal interface IFormResetHost
{
    /// <summary>
    /// Dispatches to <paramref name="handlerId"/> after each reset of the form that <paramref name="controlId"/> belongs
    /// to, until the result is disposed; null when that node is gone. The node must have reached the host.
    /// </summary>
    IDisposable? OnFormReset(int controlId, int handlerId);
}
