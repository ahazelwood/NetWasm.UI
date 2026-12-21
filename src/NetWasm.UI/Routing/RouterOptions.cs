namespace NetWasm.UI.Routing;

/// <summary>
/// Opt-in router features, passed to <see cref="Router.Install(IHistory, RouterOptions, string?)"/>. Everything is off
/// by default, and an app that never passes options carries none of the code behind them.
/// </summary>
public sealed class RouterOptions
{
    /// <summary>
    /// After a navigation to another page, moves focus to the new page, as a full page load starts focus at the top of
    /// the new document: to <see cref="FocusTarget"/> when it matches, else <c>main</c>, else the first heading
    /// (<c>h1</c> to <c>h6</c>) in document order, else focus stays where it is. The target gets <c>tabindex="-1"</c>
    /// only when it has no <c>tabindex</c>, and is focused without scrolling, since the router has scrolled already.
    /// </summary>
    /// <remarks>
    /// "Another page" is another path once the navigation has committed (guards allowed it), back and forward included:
    /// not the first page, a change of the query or <c>#fragment</c> alone, a trailing slash alone, a navigation to the
    /// path already shown, or a reload. A target that a lazy page or a page still loading its data adds within a few
    /// seconds gets focus when it appears, unless focus has moved since.
    /// </remarks>
    public bool Focus { get; set; }

    /// <summary>
    /// A CSS selector for the element <see cref="Focus"/> moves focus to, tried before <c>main</c> and the first
    /// heading; null (the default) starts with <c>main</c>. An invalid selector is reported in the browser console and
    /// skipped.
    /// </summary>
    public string? FocusTarget { get; set; }

    /// <summary>
    /// After a navigation to another page (as for <see cref="Focus"/>), writes the new <c>document.title</c>, or the
    /// first heading's text when the title is empty, into a visually hidden <c>aria-live="polite"</c> region the router
    /// adds to the document, so screen readers read it as they read the title of a page that loads. The region is
    /// cleared first, so the same title twice in a row is read twice.
    /// </summary>
    public bool Announce { get; set; }
}
