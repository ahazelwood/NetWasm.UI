using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// The scheduler's cycle guard in a real browser (samples/Primitives' CycleGuardDemo, mounted in #cycle-guard): an effect that
/// writes the 10,000-row list it reads is stopped, its error boundary shows the error, and the page keeps working.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class CycleGuardTests : PageTest
{
    public CycleGuardTests(PrimitivesServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task A_cycle_is_stopped_shown_in_its_boundary_and_the_page_stays_usable()
    {
        var pageErrors = new List<string>();
        Page.PageError += (_, e) => pageErrors.Add(e);
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        // The demo is its own root (#cycle-guard), mounted after the page's App.
        await Page.Locator("#cycle-fill").ClickAsync();
        await Expect(Page.Locator("#cycle-rows li")).ToHaveCountAsync(10_000);

        var start = Page.Locator("#cycle-start");
        await start.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");

        // The boundary's content is an alert, so it is announced; the button that started the loop keeps focus.
        var error = Page.Locator("#cycle-error");
        await Expect(error).ToHaveAttributeAsync("role", "alert");
        await Expect(error).ToContainTextAsync("Reactive update cycle detected");
        await Expect(start).ToBeFocusedAsync();
        Assert.Equal(0, await Page.Locator("[inert], [aria-busy]").CountAsync());

        // The page still responds, and the list that followed the loop still updates.
        await Page.Locator("#cycle-count").ClickAsync();
        await Expect(Page.Locator("#cycle-clicks")).ToHaveTextAsync("1");
        // WebKit takes about 38 s to replace these 10,000 keyed rows with 3, on main as much as with this change (measured
        // with this demo and no cycle started): a slowness of keyed-list removal in WebKit, not of the cycle guard.
        float? removal = AppServerFixture.BrowserName == "webkit" ? 120_000 : null;
        await Page.Locator("#cycle-trim").ClickAsync(new() { Timeout = removal });
        await Expect(Page.Locator("#cycle-rows li")).ToHaveCountAsync(3, new() { Timeout = removal });

        // The error UI is reachable from the keyboard and can be dismissed.
        await Page.Locator("#cycle-reset").FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Page.Locator("#cycle-idle")).ToBeVisibleAsync();
        Assert.Empty(pageErrors);
    }
}
