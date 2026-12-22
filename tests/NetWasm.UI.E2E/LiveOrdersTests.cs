using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// samples/LiveOrders in two browsers: a save in one refreshes the order list in the other (pushed invalidation over
/// NwUi.Realtime), while the other's edit form holds its value, shows a notice, refuses a stale save (409) and takes the
/// new value on Accept. The browser's own saves apply at once.
/// </summary>
[Collection(LiveOrdersCollection.Name)]
public sealed class LiveOrdersTests(LiveOrdersServerFixture app) : PageTest(app)
{
    [Fact]
    public async Task Another_users_save_refreshes_the_list_and_flags_the_held_form()
    {
        await using var other = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl });
        other.SetDefaultTimeout(15_000);
        var alice = Page;
        var bob = await other.NewPageAsync();
        await OpenAsync(alice);
        await OpenAsync(bob);

        // Bob saves order 1. Alice's list shows it without a reload; her form keeps "new" and shows the notice.
        await bob.Locator("#status").FillAsync("shipped");
        await bob.Locator("#save").ClickAsync();
        await Expect(bob.Locator("#result")).ToContainTextAsync("Saved version 2");
        await Expect(alice.Locator("#orders")).ToContainTextAsync("#1 Ada: shipped (v2)");
        await Expect(alice.Locator("#changed")).ToContainTextAsync("\"shipped\"");
        await Expect(alice.Locator("#status")).ToHaveValueAsync("new");
        await Expect(alice.Locator("#version")).ToHaveTextAsync("1");

        // Bob's own save applied at once: his form shows his version and no notice.
        await Expect(bob.Locator("#version")).ToHaveTextAsync("2");
        await Expect(bob.Locator("#changed")).ToHaveCountAsync(0);

        // Saving the held (stale) version is refused.
        AllowConsoleError("409");
        await alice.Locator("#status").FillAsync("cancelled");
        await alice.Locator("#save").ClickAsync();
        await Expect(alice.Locator("#result")).ToContainTextAsync("Conflict");

        // Accept: the form takes Bob's version and the notice goes away.
        await alice.Locator("#reload").ClickAsync();
        await Expect(alice.Locator("#changed")).ToHaveCountAsync(0);
        await Expect(alice.Locator("#status")).ToHaveValueAsync("shipped");
        await Expect(alice.Locator("#version")).ToHaveTextAsync("2");

        // Now Alice saves; the change reaches Bob's list and flags Bob's form the same way.
        await alice.Locator("#status").FillAsync("delivered");
        await alice.Locator("#save").ClickAsync();
        await Expect(alice.Locator("#result")).ToContainTextAsync("Saved version 3");
        await Expect(alice.Locator("#version")).ToHaveTextAsync("3");
        await Expect(alice.Locator("#changed")).ToHaveCountAsync(0);
        await Expect(bob.Locator("#orders")).ToContainTextAsync("#1 Ada: delivered (v3)");
        await Expect(bob.Locator("#changed")).ToContainTextAsync("\"delivered\"");
        await Expect(bob.Locator("#status")).ToHaveValueAsync("shipped");
    }

    private static async Task OpenAsync(IPage page)
    {
        // The event stream answers once the server has registered the connection: from then on, invalidations reach it.
        var live = page.WaitForResponseAsync(r => r.Url.Contains("/_nwui/live", StringComparison.Ordinal) && r.Request.Method == "GET");
        await page.GotoAsync("/");
        await page.Locator("html[data-ready=true]").WaitForAsync();
        await live;
        await Expect(page.Locator("#version")).ToHaveTextAsync("1");
    }
}
