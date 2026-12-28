namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can read position, wheel, touch and key data of the event whose handler is running:
/// the browser host, through its <c>nwui.eventdata</c> module. Apart from <see cref="IEventHost"/>, as a page's bundle
/// holds every function of a module the app imports from: an app that only cancels events or reads a paste must not
/// carry these reads. A host without it (prerender, server) answers as if the call came too late.
/// </summary>
internal interface IEventDataHost
{
    /// <summary>
    /// A group of numbers of the event being dispatched (see <see cref="EventNumbers"/>), all in one call; empty when
    /// it has none.
    /// </summary>
    double[] Numbers(int kind);

    /// <summary><c>code</c> of the keyboard event being dispatched; empty when it has none.</summary>
    string Code();
}

/// <summary>Kinds for <see cref="IEventDataHost.Numbers"/>; eventdata.mjs switches on the same values.</summary>
internal static class EventNumbers
{
    // scrollLeft, scrollTop, scrollWidth, scrollHeight, clientWidth, clientHeight: the order of ScrollPosition's constructor.
    internal const int TargetScroll = 0;
    internal const int Offset = 1;         // offsetX, offsetY
    internal const int Page = 2;           // pageX, pageY
    internal const int Wheel = 3;          // deltaX, deltaY, deltaMode
    internal const int Touches = 4;        // per touch: identifier, clientX, clientY, pageX, pageY
    internal const int ChangedTouches = 5; // as Touches
    internal const int Trusted = 6;        // isTrusted: 1 or 0
    internal const int CapsLock = 7;       // getModifierState("CapsLock"): 1 or 0
    internal const int Count = 8;
    internal const int TouchStride = 5;
}
