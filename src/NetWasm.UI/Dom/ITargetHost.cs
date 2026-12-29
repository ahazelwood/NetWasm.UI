namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can ask what the event whose handler is running hit: the browser host, through its
/// <c>nwui.target</c> module. Apart from <see cref="IEventDataHost"/>, as a page's bundle holds every function of a
/// module the app imports from: a slider that reads offsets must not carry these queries. A host without it (prerender,
/// server) answers as if the call came too late.
/// </summary>
internal interface ITargetHost
{
    /// <summary>
    /// Whether the target of the event being dispatched, or an ancestor of it, matches the selector; with
    /// <paramref name="withinId"/> (0 for none), only one inside that element.
    /// </summary>
    bool TargetMatches(string selector, int withinId);

    /// <summary>
    /// An attribute of the target, or of the closest element from it outwards that matches the selector; null when there
    /// is no such element or attribute.
    /// </summary>
    string? TargetAttribute(string name, string? selector);
}
