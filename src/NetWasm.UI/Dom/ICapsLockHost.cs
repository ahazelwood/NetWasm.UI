namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can tell whether Caps Lock was on for the event whose handler is running: the browser
/// host, through its <c>nwui.capslock</c> module. Apart from <see cref="IEventDataHost"/>, as a page's bundle holds every
/// function of a module the app imports from: a hint at a password field must not carry the wheel and touch reads. A
/// host without it (prerender, server) answers as if the call came too late.
/// </summary>
internal interface ICapsLockHost
{
    /// <summary><c>getModifierState("CapsLock")</c> of the event being dispatched; false when it has no such state.</summary>
    bool CapsLock();
}
