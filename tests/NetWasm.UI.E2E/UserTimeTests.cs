using System.Globalization;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary><c>UserTime</c> in browsers set to several time zones (TimeDemo in samples/Primitives).</summary>
[Collection(AppCollection.Name)]
public sealed class UserTimeTests : PageTest
{
    public UserTimeTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task<IPage> OpenAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        await page.Locator("#time-demo").WaitForAsync();
        return page;
    }

    [Theory]
    [InlineData("America/New_York", "2025-03-09 06:59|2025-03-09 01:59 -05:00", "2025-03-09 07:00|2025-03-09 03:00 -04:00")]
    [InlineData("America/New_York", "2025-11-02 05:59|2025-11-02 01:59 -04:00", "2025-11-02 06:59|2025-11-02 01:59 -05:00")]
    [InlineData("America/St_Johns", "2025-01-01 03:29|2024-12-31 23:59 -03:30", "2025-07-01 02:29|2025-06-30 23:59 -02:30")]
    [InlineData("Asia/Kolkata", "2025-06-30 18:30|2025-07-01 00:00 +05:30", "2025-12-31 18:30|2026-01-01 00:00 +05:30")]
    [InlineData("UTC", "2025-07-01 12:00|2025-07-01 12:00 +00:00", "2025-12-31 23:59|2025-12-31 23:59 +00:00")]
    public async Task A_time_has_the_offset_of_its_own_day(string zone, params string[] cases)
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, TimezoneId = zone });
        var page = await OpenAsync(context);
        foreach (var c in cases)
        {
            var (utc, expected) = (c.Split('|')[0], c.Split('|')[1]);
            var moment = DateTimeOffset.Parse(utc + "Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
            await page.FillAsync("#time-moment", moment.ToString(CultureInfo.InvariantCulture));
            await page.ClickAsync("#time-convert");
            await Expect(page.Locator("#time-converted")).ToHaveTextAsync(expected + " same");
        }
    }

    [Theory]
    [InlineData("Pacific/Kiritimati", 14)]
    [InlineData("Pacific/Pago_Pago", -11)]
    public async Task Now_and_today_are_the_users(string zone, int hours)
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, TimezoneId = zone });
        var page = await OpenAsync(context);
        var before = Now();
        await page.ClickAsync("#time-now");
        await Expect(page.Locator("#time-current")).Not.ToHaveTextAsync("");
        var shown = await page.Locator("#time-current").TextContentAsync();
        var after = Now();

        // The minute may pass between the readings.
        Assert.Contains(shown, new[] { before, after });

        string Now()
        {
            var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(hours));
            return now.ToString("yyyy-MM-dd HH:mm zzz yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
