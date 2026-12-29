using System.Globalization;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><see cref="UserTime"/> with a user in a given time zone, and where there is no user's browser.</summary>
public class UserTimeTests
{
    private static string Show(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);

    private static DateTimeOffset Utc(string time) => DateTimeOffset.Parse(time + "Z", CultureInfo.InvariantCulture);

    private sealed class Shown(DateTimeOffset time) : Component
    {
        protected override Node Build() => P(Show(UserTime.From(time)));
    }

    [Theory]
    [InlineData("America/New_York", "2025-03-09 06:59", "2025-03-09 01:59 -05:00")]    // the last minute of winter time
    [InlineData("America/New_York", "2025-03-09 07:00", "2025-03-09 03:00 -04:00")]
    [InlineData("America/New_York", "2025-11-02 05:59", "2025-11-02 01:59 -04:00")]    // 01:59 comes twice that night
    [InlineData("America/New_York", "2025-11-02 06:59", "2025-11-02 01:59 -05:00")]
    [InlineData("Asia/Kolkata", "2025-06-30 18:30", "2025-07-01 00:00 +05:30")]
    [InlineData("America/St_Johns", "2025-07-01 02:29", "2025-06-30 23:59 -02:30")]
    [InlineData("Pacific/Kiritimati", "2025-12-31 10:00", "2026-01-01 00:00 +14:00")]
    [InlineData("UTC", "2025-07-01 12:00", "2025-07-01 12:00 +00:00")]
    public void A_time_has_the_offset_of_its_own_day(string zone, string utc, string expected)
    {
        using var r = TestRenderer.RenderIn(TimeZoneInfo.FindSystemTimeZoneById(zone), new Shown(Utc(utc)));

        Assert.Equal(expected, r.Find("p").Text);   // while building
        Assert.Equal(expected, Show(UserTime.From(Utc(utc).ToOffset(TimeSpan.FromHours(3)))));
        Assert.Equal(Utc(utc), UserTime.From(Utc(utc)));
        foreach (var kind in new[] { DateTimeKind.Utc, DateTimeKind.Unspecified, DateTimeKind.Local })
        {
            Assert.Equal(expected, Show(UserTime.FromUtc(DateTime.SpecifyKind(Utc(utc).DateTime, kind))));
        }
    }

    [Fact]
    public void Now_and_today_are_the_users()
    {
        using var r = TestRenderer.Render(new Shown(DateTimeOffset.UnixEpoch));
        Assert.Equal(TimeZoneInfo.Utc, r.TimeZone);

        // 25 hours apart: whenever this runs, their dates differ, so at least one isn't the UTC date.
        foreach (var (zone, hours) in new[] { ("Pacific/Kiritimati", 14), ("Pacific/Pago_Pago", -11) })
        {
            r.TimeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
            var before = DateTimeOffset.UtcNow;
            var now = UserTime.Now;
            var today = UserTime.Today;
            var after = DateTimeOffset.UtcNow;

            Assert.InRange(now, before, after);
            Assert.Equal(TimeSpan.FromHours(hours), now.Offset);
            Assert.InRange(today, before.UtcDateTime.AddHours(hours).Date, after.UtcDateTime.AddHours(hours).Date);
        }
    }

    [Fact]
    public void A_time_that_the_users_zone_cannot_hold_stays_in_UTC()
    {
        using var r = TestRenderer.RenderIn(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"), new Shown(DateTimeOffset.UnixEpoch));
        Assert.Equal(TimeSpan.Zero, UserTime.FromUtc(default).Offset);
        Assert.Equal(default, UserTime.FromUtc(default).DateTime);

        r.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        Assert.Equal(DateTime.MaxValue, UserTime.FromUtc(DateTime.MaxValue).DateTime);
        Assert.Throws<ArgumentNullException>(() => r.TimeZone = null!);
    }

    [Fact]
    public async Task A_server_render_gives_UTC()
    {
        var page = await ServerRenderer.RenderAsync(() => new Shown(Utc("2025-07-01 12:00")));

        Assert.Contains("2025-07-01 12:00 +00:00", page.Html);
    }

    [Fact]
    public void Without_an_app_the_users_time_is_UTC()
    {
        using (TestRenderer.RenderIn(TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"), new Shown(DateTimeOffset.UnixEpoch)))
        {
        }

        Assert.Equal(TimeSpan.Zero, UserTime.From(DateTimeOffset.UnixEpoch).Offset);
    }
}
