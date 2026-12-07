using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Router guards, reload, query, titles and BeforeUnload in a real browser (the Leave guard section of samples/Primitives,
/// which is prerendered at publish time).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class GuardTests : PageTest
{
    public GuardTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app:not([data-nwui-prerender]) main h1").WaitForAsync();      // the app, not the prerendered page
    }

    [Fact]
    public async Task A_link_waits_for_the_answer_and_stay_keeps_the_page()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.Locator("#guard-link").ClickAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("First page");
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/");

        await Page.Locator("#guard-stay").ClickAsync();
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("First page");
        await Expect(Page.Locator("#guard-dirty")).ToBeCheckedAsync();

        await Page.Locator("#guard-link").ClickAsync();
        await Page.Locator("#guard-leave").ClickAsync();
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("Next page");
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/guard-next");
    }

    [Fact]
    public async Task Refused_back_puts_the_url_back_and_keeps_the_history()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#guard-link").ClickAsync();                    // clean: no question
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("Next page");
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.GoBackAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Page.Locator("#guard-stay").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/guard-next");
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("Next page");
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);

        // The entry before is still the first page: going back again, and leaving, ends there.
        await Page.GoBackAsync();
        await Page.Locator("#guard-leave").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/");
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("First page");

        // And forward still leads to the next page.
        await Page.GoForwardAsync();
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("Next page");
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/guard-next");
    }

    [Fact]
    public async Task Reload_link_asks_first_and_rebuilds_the_page()
    {
        await OpenPrimitivesAsync();
        var build = await Page.Locator("#guard-build").TextContentAsync();
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.Locator("#guard-reload").ClickAsync();
        await Page.Locator("#guard-leave").ClickAsync();

        await Expect(Page.Locator("#guard-build")).Not.ToHaveTextAsync(build!);
        await Expect(Page.Locator("#guard-dirty")).Not.ToBeCheckedAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/");
    }

    [Fact]
    public async Task A_query_change_keeps_the_page()
    {
        await OpenPrimitivesAsync();
        var build = await Page.Locator("#guard-build").TextContentAsync();
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.Locator("#guard-query").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/?n=1");
        await Expect(Page.Locator("#guard-n")).ToHaveTextAsync("1");
        await Page.Locator("#guard-query").ClickAsync();
        await Expect(Page.Locator("#guard-n")).ToHaveTextAsync("2");

        await Expect(Page.Locator("#guard-build")).ToHaveTextAsync(build!);
        await Expect(Page.Locator("#guard-dirty")).ToBeCheckedAsync();
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Route_titles_set_the_document_title()
    {
        await OpenPrimitivesAsync();
        await Expect(Page).ToHaveTitleAsync("Primitives");

        await Page.Locator("#guard-link").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Next page");

        await Page.GoBackAsync();
        await Expect(Page).ToHaveTitleAsync("Primitives");
    }

    [Fact]
    public async Task A_kept_page_comes_back_with_what_was_typed_and_its_scroll_position()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#guard-kept-link").ClickAsync();
        await Expect(Page.Locator("#guard-kept-shown")).ToHaveTextAsync("1");
        await Page.Locator("#guard-kept-input").FillAsync("draft");

        // Leave from the bottom of the page: the next page starts at the top.
        await Page.Locator("#guard-kept-bottom").ScrollIntoViewIfNeededAsync();
        var y = await Page.EvaluateAsync<double>("window.scrollY");
        Assert.True(y > 1000, $"scrolled to {y}");
        await Page.Locator("#guard-kept-bottom").ClickAsync();
        await Expect(Page.Locator("#guard-page")).ToHaveTextAsync("First page");

        // Back by a link: the same page, as it was.
        await Page.Locator("#guard-kept-link").ClickAsync();
        await Expect(Page.Locator("#guard-kept-shown")).ToHaveTextAsync("2");
        await Expect(Page.Locator("#guard-kept-input")).ToHaveValueAsync("draft");
        await Expect(Page).ToHaveTitleAsync("Kept page");
        await Page.WaitForFunctionAsync($"Math.abs(window.scrollY - {y.ToString(System.Globalization.CultureInfo.InvariantCulture)}) < 2");

        // And by the back button.
        await Page.Locator("#guard-kept-back").ClickAsync();
        await Page.GoBackAsync();
        await Expect(Page.Locator("#guard-kept-shown")).ToHaveTextAsync("3");
        await Expect(Page.Locator("#guard-kept-input")).ToHaveValueAsync("draft");
    }

    [Fact]
    public async Task Prerendered_pages_have_their_route_titles()
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
        var page = await context.NewPageAsync();

        await page.GotoAsync("/guard-next");
        await Expect(page.Locator("#app[data-nwui-prerender] #guard-page")).ToHaveTextAsync("Next page");
        await Expect(page).ToHaveTitleAsync("Next page");

        await page.GotoAsync("/");
        await Expect(page.Locator("#app[data-nwui-prerender] #guard-page")).ToHaveTextAsync("First page");
        await Expect(page).ToHaveTitleAsync("Primitives");
    }

    [Fact]
    public async Task BeforeUnload_makes_the_browser_ask_while_there_are_unsaved_changes()
    {
        await OpenPrimitivesAsync();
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
}
