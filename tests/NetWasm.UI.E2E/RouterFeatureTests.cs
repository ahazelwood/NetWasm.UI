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

    private new async Task OpenAsync(string path)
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
    public async Task A_page_without_a_title_gets_the_document_title_back_however_it_was_reached()
    {
        await OpenAsync("/missing");                                  // opened directly: index.html's title
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – Routing");

        await Page.Locator("#nav-about").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("About");

        await Page.Locator("#nav-missing").ClickAsync();              // reached from a titled page: the same
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Not found");
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – Routing");

        await Page.GoBackAsync();
        await Expect(Page).ToHaveTitleAsync("About");
    }

    [Fact]
    public async Task A_prerendered_page_restores_the_documents_own_title_not_its_route_title()
    {
        await OpenAsync("/about");                                    // about.html: <title>About</title>
        await Expect(Page).ToHaveTitleAsync("About");

        await Page.Locator("#nav-missing").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Not found");
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – Routing");
    }

    [Fact]
    public async Task Prerendered_pages_keep_their_own_title_and_the_shell_has_it_bare()
    {
        // The fixture publishes into the same folder each run, so locally this also checks a second publish.
        var about = await (await Page.APIRequest.GetAsync("/about.html")).TextAsync();
        var shell = await (await Page.APIRequest.GetAsync("/404.html")).TextAsync();

        Assert.Contains("<title>About</title><meta name=\"nwui-title\" content=\"NetWasm.UI – Routing\">", about);
        Assert.Contains("<title>NetWasm.UI – Routing</title>", shell);
        Assert.DoesNotContain("nwui-title", shell);
    }

    [Fact]
    public async Task A_title_from_the_route_parameters()
    {
        await OpenAsync("/");
        await Page.Locator("#nav-user").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("User 42");
        await Expect(Page).ToHaveTitleAsync("User 42");
    }

    [Fact]
    public async Task A_page_title_follows_its_signal_and_goes_with_its_page()
    {
        await OpenAsync("/clicks");
        await Expect(Page).ToHaveTitleAsync("Clicks");                // null for now: the route's title

        await Page.Locator("#click").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Clicks: 1");
        await Page.Locator("#click").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Clicks: 2");

        await Page.Locator("#nav-home").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Routing");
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

        await page.GotoAsync("/users/42");                            // a title from the route's parameters
        await Expect(page.Locator("#app[data-nwui-prerender] #page")).ToHaveTextAsync("User 42");
        await Expect(page).ToHaveTitleAsync("User 42");

        await page.GotoAsync("/clicks");                              // a page title with no value yet: the route's
        await Expect(page.Locator("#app[data-nwui-prerender] #page")).ToHaveTextAsync("Clicks");
        await Expect(page).ToHaveTitleAsync("Clicks");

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
    public async Task A_guard_that_gives_up_on_back_puts_the_url_back()
    {
        await OpenAsync("/edit");
        await Page.Locator("#guard-link").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Done");
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.GoBackAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");            // the browser has already moved
        await Page.Locator("#guard-fail").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit/done");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Done");
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);

        // The history is intact: back again, and leaving, reaches the editor.
        await Page.GoBackAsync();
        await Page.Locator("#guard-leave").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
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
    public async Task A_page_reached_with_two_slashes_stays_on_this_site()
    {
        // https://site//edit gives the app path //edit, which matches /edit. Written as a URL alone, //edit?n=1 would
        // name the host "edit": the history refused it with a SecurityError, so the query never changed.
        await Page.GotoAsync(App.BaseUrl + "//edit");
        await Page.Locator("#app:not([data-nwui-prerender]) #page").WaitForAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");

        await Page.Locator("#guard-query").ClickAsync();

        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "//edit?n=1");
        await Expect(Page.Locator("#guard-n")).ToHaveTextAsync("1");
    }

    [Fact]
    public async Task A_link_to_the_current_page_while_a_back_step_waits_puts_the_url_back()
    {
        await OpenAsync("/");
        await Page.Locator("#nav-edit").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
        await Page.Locator("#guard-dirty").CheckAsync();

        await Page.GoBackAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/");          // the browser has moved, the page waits

        await Page.Locator("#nav-edit").ClickAsync();                     // the page already shown
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
        await Expect(Page.Locator("#guard-dirty")).ToBeCheckedAsync();

        // The history is intact: back asks again, and leaving lands on Home.
        await Page.GoBackAsync();
        await Page.Locator("#guard-leave").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Home");
    }

    [Fact]
    public async Task A_refused_step_to_a_fragment_link_puts_the_url_back()
    {
        await OpenAsync("/");
        await Page.Locator("#nav-edit").ClickAsync();                     // not the first entry: a real back step is needed
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
        await Page.Locator("#guard-strict").CheckAsync();

        await Page.Locator("#guard-hash").ClickAsync();                   // a plain <a href="#notes">: no state of ours
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Page.Locator("#guard-stay").ClickAsync();

        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
    }

    [Fact]
    public async Task A_refused_back_step_from_a_fragment_link_stays_there()
    {
        await OpenAsync("/");
        await Page.Locator("#nav-edit").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");
        await Page.Locator("#guard-hash").ClickAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit#notes");
        await Page.Locator("#guard-strict").CheckAsync();

        await Page.GoBackAsync();
        await Expect(Page.Locator("#guard-prompt")).ToBeVisibleAsync();
        await Page.Locator("#guard-stay").ClickAsync();

        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit#notes");
        await Expect(Page.Locator("#guard-prompt")).ToHaveCountAsync(0);  // not asked again for a step never made
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Editor");

        // Back with nothing to ask about: to /edit, then Home.
        await Page.Locator("#guard-strict").UncheckAsync();
        await Page.GoBackAsync();
        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/edit");
        await Page.GoBackAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Home");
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
