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

    [Fact]
    public async Task A_link_waits_for_the_answer_and_stay_keeps_the_page()
    {
        await OpenAsync("/edit");
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.Locator("#guard-link").ClickAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");

        await Page.Locator("#guard-stay").ClickAsync();
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
        await Expect(Page.Locator("#guard-dirty")).ToBeCheckedAsync();

        await Page.Locator("#guard-link").ClickAsync();
        await Page.Locator("#guard-leave").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Done");
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit/done");
    }

    [Fact]
    public async Task Refused_back_puts_the_url_back_and_keeps_the_history()
    {
        await OpenAsync("/edit");
        await Page.Locator("#guard-link").ClickAsync();                    // clean: no question
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Done");
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.GoBackAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Page.Locator("#guard-stay").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit/done");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Done");
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);

        // The entry before is still the editor: going back again, and leaving, ends there.
        await Page.GoBackAsync();
        await Page.Locator("#guard-leave").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");

        // And forward still leads to the next page.
        await Page.GoForwardAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Done");
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit/done");
    }

    [Fact]
    public async Task A_query_change_keeps_the_page_and_does_not_ask()
    {
        await OpenAsync("/edit");
        var build = await Page.Locator("#guard-build").TextContentAsync();
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.Locator("#guard-query").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit?n=1");
        await Expect(Page.Locator("#guard-n")).ToHaveTextAsync("1");
        await Page.Locator("#guard-query").ClickAsync();
        await Expect(Page.Locator("#guard-n")).ToHaveTextAsync("2");

        await Expect(Page.Locator("#guard-build")).ToHaveTextAsync(build!);
        await Expect(Page.Locator("#guard-dirty")).ToBeCheckedAsync();
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task BeforeUnload_makes_the_browser_ask_while_there_are_unsaved_changes()
    {
        await OpenAsync("/edit");
        var dialogs = new List<string>();
        Page.Dialog += async (_, dialog) =>
        {
            dialogs.Add(dialog.Type);
            await dialog.DismissAsync();
        };

        await Page.Locator("#guard-dirty").CheckAsync();
        await Page.CloseAsync(new() { RunBeforeUnload = true });
        await Task.Delay(500);
        Assert.Equal(["beforeunload"], dialogs);
    }

    [Fact]
    public async Task Reload_link_asks_first_and_rebuilds_the_page()
    {
        await OpenAsync("/edit");
        var build = await Page.Locator("#guard-build").TextContentAsync();
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.Locator("#guard-reload").ClickAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Page.Locator("#guard-leave").ClickAsync();

        await Expect(Page.Locator("#guard-build")).Not.ToHaveTextAsync(build!);
        await Expect(Page.Locator("#guard-dirty")).Not.ToBeCheckedAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");
    }
}
