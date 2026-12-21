namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that applies <see cref="Element.ScrollTo"/>, <see cref="Element.ScrollBy"/>,
/// <see cref="Html.ScrollWindowTo"/> and <see cref="Html.ScrollWindowBy"/>: the browser host, through its
/// <c>nwui.scrollto</c> module. Only those call <see cref="UseScrollTo"/>, so only an app that scrolls in code reaches
/// the browser host's implementation, and the build bundles that module into that app only.
/// </summary>
internal interface IScrollToHost
{
    /// <summary>Called once, before the app's first scroll op.</summary>
    void UseScrollTo();
}
