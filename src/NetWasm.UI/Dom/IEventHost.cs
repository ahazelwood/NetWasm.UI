namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can act on the event whose handler is running: the browser host, whose
/// dispatch is synchronous (dom.mjs calls Renderer.Dispatch inside the DOM listener), so the event is still being
/// dispatched by the browser while the handler runs. Calls rather than payload fields, so only an app that uses a
/// member reaches the browser host's implementation, and nothing is read from the event unless a handler asks.
/// A host without it (prerender, server, tests) answers as if the call came too late.
/// </summary>
/// <remarks>
/// Reads take a kind instead of one method per member: each method is one JS import, and one call returns a whole
/// list (all of <c>dataTransfer.types</c>), the way GetRect returns a double[].
/// </remarks>
internal interface IEventHost
{
    /// <summary>Calls <c>preventDefault()</c> on the event being dispatched; false when there is none, or it can't be cancelled.</summary>
    bool PreventDefault();

    /// <summary>A string list of the event being dispatched (see <see cref="EventStrings"/>); empty when it has none.</summary>
    string[] Strings(int kind);

    /// <summary>
    /// A text of the event being dispatched (see <see cref="EventStrings"/>); empty when it has none. At most
    /// <paramref name="maxLength"/> UTF-16 code units, cut before it crosses; -1 for all of it.
    /// </summary>
    string Text(int kind, int maxLength);
}

/// <summary>Kinds for <see cref="IEventHost.Strings"/> and <see cref="IEventHost.Text"/>; events.mjs switches on the same values.</summary>
internal static class EventStrings
{
    internal const int DataTransfer = 0; // dataTransfer: types / getData("text/plain")
    internal const int Clipboard = 1;    // clipboardData: types / getData("text/plain")
}
