using System;
using NetWasm.UI.Dom;

namespace NetWasm.UI;

/// <summary>
/// Times in the user's time zone, which the browser knows and .NET there doesn't: <c>DateTime.Now</c> and
/// <c>DateTime.Today</c> are in UTC in an app. Store and send UTC, and convert what you show:
/// <code>
/// var day = UserTime.Today;
/// var created = UserTime.FromUtc(order.CreatedUtc).ToString("HH:mm");
/// </code>
/// </summary>
/// <remarks>
/// Daylight saving time is that of the time converted, not of now. A server render and publish-time prerendering don't
/// know the user, and give UTC; the app shows the user's time once it runs in the browser. Reading these is not reactive:
/// a page that shows the current time sets a signal with <c>Html.SetInterval</c>.
/// </remarks>
public static class UserTime
{
    /// <summary>The current time in the user's time zone.</summary>
    public static DateTimeOffset Now => From(DateTimeOffset.UtcNow);

    /// <summary>The user's current date, at midnight.</summary>
    public static DateTime Today => Now.Date;

    /// <summary>The same moment in the user's time zone, with the offset from UTC that applies then.</summary>
    public static DateTimeOffset From(DateTimeOffset instant)
    {
        var minutes = Renderer.UserOffsetMinutes(instant.ToUnixTimeMilliseconds());
        var utc = instant.UtcTicks;
        var local = utc + minutes * TimeSpan.TicksPerMinute;

        // What DateTimeOffset can't hold stays in UTC: a local time before year 1, or an unset date (default(DateTime))
        // would throw only for users west of Greenwich, and an offset over 14 hours, which a few places had before 1870.
        return local < 0 || local > DateTime.MaxValue.Ticks || Math.Abs(minutes) > 14 * 60
            ? new DateTimeOffset(utc, TimeSpan.Zero)
            : new DateTimeOffset(local, new TimeSpan(0, minutes, 0));
    }

    /// <summary>A UTC time in the user's time zone. The value is taken as UTC whatever its <see cref="DateTime.Kind"/> is.</summary>
    public static DateTimeOffset FromUtc(DateTime utc) => From(new DateTimeOffset(utc.Ticks, TimeSpan.Zero));
}
