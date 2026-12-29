namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that knows the user's time zone: the browser host, through its <c>nwui.time</c> module. Only
/// <see cref="UserTime"/> reaches it, so the build bundles that module only into apps that use it. Without such a host (a
/// server render, or no app at all), the user's time is UTC.
/// </summary>
internal interface IUserTimeHost
{
    /// <summary>The minutes the user's time is ahead of UTC at a time given in milliseconds since 1970, UTC.</summary>
    int UserOffsetMinutes(double unixMilliseconds);
}
