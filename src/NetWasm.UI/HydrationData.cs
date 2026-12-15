namespace NetWasm.UI;

/// <summary>
/// Lets a data library (such as NwUi.Data) carry values from a server render to the hydrating browser, next to the
/// values of keyed resources (<c>Resource.Create(key, ...)</c>) and without colliding with their keys. The server
/// records a value once per key; the browser can take it only while the first root mounts (initial hydration), after
/// which values nobody took are dropped.
/// </summary>
/// <remarks>
/// Values are strings; the library chooses the format and should include a version, so a client built from other code
/// than the server ignores them. Never record secrets: the values are written into the page.
/// </remarks>
public static class HydrationData
{
    /// <summary>True while a server render runs (NwUi.Server): values recorded now are written into the page.</summary>
    public static bool IsServerRendering => ServerRendering.Active;

    /// <summary>
    /// During a server render, records <paramref name="value"/> for <paramref name="key"/>; the first value recorded for
    /// a key is kept. Does nothing outside one.
    /// </summary>
    public static void Record(string key, string value) => TransferState.RecordOwned(key, value);

    /// <summary>
    /// Takes (and forgets) the value the server recorded for <paramref name="key"/>. False when there is none, or when
    /// the first root has finished mounting.
    /// </summary>
    public static bool TryTake(string key, out string value) => TransferState.TryTakeOwned(key, out value);
}
