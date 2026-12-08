using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>The router's opt-in features in a real browser (samples/Routing, prerendered at publish time).</summary>
[Collection(AppCollection.Name)]
public sealed class RouterFeatureTests : PageTest
{
    public RouterFeatureTests(RoutingServerFixture app) : base(app)
    {
    }

    private async Task OpenAsync(string path)
    {
        await Page.GotoAsync(path);
        await Page.Locator("#app:not([data-nwui-prerender]) #page").WaitForAsync();      // the app, not the prerendered page
    }

    [Fact]
    public async Task Route_titles_set_the_document_title()
    {
        await OpenAsync("/");
        await Expect(Page).ToHaveTitleAsync("Routing");

        await Page.Locator("#nav-intro").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Introduction");
        await Expect(Page).ToHaveTitleAsync("Introduction");

        await Page.Locator("#nav-api").ClickAsync();                 // no title of its own: the layout's
        await Expect(Page).ToHaveTitleAsync("Docs");

        await Page.GoBackAsync();
        await Expect(Page).ToHaveTitleAsync("Introduction");
    }

    [Fact]
    public async Task Match_lists_the_shown_routes_of_every_branch()
    {
        await OpenAsync("/docs/intro");
        await Expect(Page.Locator("#match")).ToHaveTextAsync("/docs/* > /intro > /docs/*");
        await Expect(Page.Locator("#side")).ToHaveTextAsync("Docs help");

        await Page.Locator("#nav-about").ClickAsync();
        await Expect(Page.Locator("#match")).ToHaveTextAsync("/about > /*");
    }

    [Fact]
    public async Task Prerendered_pages_have_their_route_titles()
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
        var page = await context.NewPageAsync();

        await page.GotoAsync("/docs/intro");
        await Expect(page.Locator("#app[data-nwui-prerender] #page")).ToHaveTextAsync("Introduction");
        await Expect(page).ToHaveTitleAsync("Introduction");

        await page.GotoAsync("/about");
        await Expect(page.Locator("#app[data-nwui-prerender] #page")).ToHaveTextAsync("About");
        await Expect(page).ToHaveTitleAsync("About");

        await page.GotoAsync("/");
        await Expect(page.Locator("#app[data-nwui-prerender] #page")).ToHaveTextAsync("Home");
        await Expect(page).ToHaveTitleAsync("Routing");
    }
}
