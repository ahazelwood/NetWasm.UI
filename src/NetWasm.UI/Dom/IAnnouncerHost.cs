namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can move focus and announce a page after a navigation: the browser host, through its
/// <c>nwui.announce</c> module. A call, rather than an op in the batch, so that only an app that turns on
/// <see cref="Routing.RouterOptions.Focus"/> or <see cref="Routing.RouterOptions.Announce"/> reaches the browser host's
/// implementation, and the build bundles that module into that app only. A host without it (the server, the test
/// host) does nothing.
/// </summary>
internal interface IAnnouncerHost
{
    /// <summary>
    /// When <paramref name="focus"/>, moves focus to <paramref name="focusTarget"/> (a CSS selector; empty for none),
    /// else <c>main</c>, else the first heading. When <paramref name="announce"/>, reads the document title through the
    /// host's live region.
    /// </summary>
    void AnnouncePage(bool focus, string focusTarget, bool announce);
}
