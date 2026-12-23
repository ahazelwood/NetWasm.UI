using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// <c>RouterOptions.Focus</c> and <c>Announce</c> in a real browser (samples/Routing, whose <c>FocusTarget</c> is
/// <c>[data-focus-target]</c>): where focus goes after a navigation, what the live region reads, and what is left alone.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RouterFocusTests : PageTest
{
    public RouterFocusTests(RoutingServerFixture app) : base(app)
    {
    }

    private ILocator Region => Page.Locator("[data-nwui-announcer]");

    private new async Task OpenAsync(string path)
    {
        await Page.GotoAsync(path);
        await Page.Locator("#app:not([data-nwui-prerender]) #page").WaitForAsync();      // the app, not the prerendered page
    }

    // The shell's <main> becomes a <div>; the rendered nodes move along, so the app keeps rendering into it.
    private Task RemoveMainAsync() => Page.EvaluateAsync(@"() => {
        const main = document.querySelector('main');
        const div = document.createElement('div');
        div.append(...main.childNodes);
        main.replaceWith(div);
    }");

    private Task<string> ActiveAsync() =>
        Page.EvaluateAsync<string>("() => document.activeElement.tagName + '#' + document.activeElement.id");

    [Fact]
    public async Task The_first_page_keeps_the_browsers_focus_and_announces_nothing()
    {
        await OpenAsync("/");

        Assert.Equal("BODY#", await ActiveAsync());
        await Expect(Region).ToHaveCountAsync(0);                   // the region comes with the first announcement
    }

    [Fact]
    public async Task A_link_click_focuses_main_and_announces_the_title()
    {
        await OpenAsync("/");

        await Page.Locator("#nav-intro").ClickAsync();

        await Expect(Page.Locator("#page")).ToHaveTextAsync("Introduction");
        await Expect(Page.Locator("main")).ToBeFocusedAsync();
        await Expect(Page.Locator("main")).ToHaveAttributeAsync("tabindex", "-1");
        await Expect(Region).ToHaveTextAsync("Introduction");
        Assert.Equal(await Page.TitleAsync(), await Region.TextContentAsync());
        await Expect(Region).ToHaveAttributeAsync("aria-live", "polite");
    }

    // The sample starts with BrowserApp.Start(root, services, routerOptions): the page injects the service, and the
    // options are in effect for the same navigation.
    [Fact]
    public async Task Services_passed_with_router_options_reach_Inject()
    {
        await OpenAsync("/");
        await Expect(Page.Locator("#site")).ToHaveTextAsync("Routing sample");

        await Page.Locator("#nav-about").ClickAsync();

        await Expect(Page.Locator("main")).ToBeFocusedAsync();
        await Expect(Region).ToHaveTextAsync("About");
        await Expect(Page.Locator("#site")).ToHaveTextAsync("Routing sample");
    }

    [Fact]
    public async Task Back_and_forward_focus_and_announce_too()
    {
        await OpenAsync("/");
        await Page.Locator("#nav-about").ClickAsync();
        await Expect(Region).ToHaveTextAsync("About");
        await Page.Locator("#nav-intro").ClickAsync();
        await Expect(Region).ToHaveTextAsync("Introduction");
        await Page.Locator("#nav-intro").FocusAsync();

        await Page.GoBackAsync();

        await Expect(Page.Locator("#page")).ToHaveTextAsync("About");
        await Expect(Page.Locator("main")).ToBeFocusedAsync();
        await Expect(Region).ToHaveTextAsync("About");
    }

    [Fact]
    public async Task A_query_only_change_leaves_focus_and_the_region_alone()
    {
        await OpenAsync("/");
        await Page.Locator("#nav-about").ClickAsync();
        await Expect(Region).ToHaveTextAsync("About");

        await Page.Locator("#about-tab").FocusAsync();
        await Page.Keyboard.PressAsync("Enter");                      // as a keyboard user follows the link

        await Expect(Page).ToHaveURLAsync(App.BaseUrl + "/about?tab=2");
        await Expect(Page.Locator("#about-tab")).ToBeFocusedAsync();
        Assert.Equal("A#about-tab", await ActiveAsync());
        await Expect(Region).ToHaveTextAsync("About");
    }

    [Fact]
    public async Task The_apps_selector_wins_over_main_and_a_tabindex_of_its_own_is_kept()
    {
        await OpenAsync("/");

        await Page.Locator("#nav-heading").ClickAsync();

        await Expect(Page.Locator("#page[data-focus-target]")).ToBeFocusedAsync();
        await Expect(Page.Locator("#page")).ToHaveAttributeAsync("tabindex", "0");
        await Expect(Region).ToHaveTextAsync("Heading");
    }

    [Fact]
    public async Task Without_main_the_first_heading_gets_focus_even_an_h2_before_the_h1()
    {
        await OpenAsync("/");
        await RemoveMainAsync();

        await Page.Locator("#nav-headings").ClickAsync();

        await Expect(Page.Locator("#page")).ToHaveTextAsync("Headings");
        await Expect(Page.Locator("#sub")).ToBeFocusedAsync();
        await Expect(Page.Locator("#sub")).ToHaveAttributeAsync("tabindex", "-1");
        await Expect(Region).ToHaveTextAsync("Headings");
    }

    [Fact]
    public async Task Without_main_or_a_heading_focus_stays_and_the_title_is_still_announced()
    {
        await OpenAsync("/");
        await RemoveMainAsync();
        await Page.Locator("#nav-plain").FocusAsync();

        await Page.Keyboard.PressAsync("Enter");

        await Expect(Page.Locator("#page")).ToHaveTextAsync("No heading here");
        await Expect(Region).ToHaveTextAsync("Plain");
        await Expect(Page.Locator("#nav-plain")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Focusing_does_not_scroll()
    {
        await OpenAsync("/tall/1");
        await Page.Locator("#tall-next").ScrollIntoViewIfNeededAsync();
        var before = await Page.EvaluateAsync<double>("() => window.scrollY");
        Assert.True(before > 1000, $"scrolled to {before}");

        // A path with a #fragment keeps the scroll position, so the router doesn't scroll and only focus could.
        await Page.Locator("#tall-next").ClickAsync();

        await Expect(Page.Locator("#page")).ToHaveTextAsync("Tall 2");
        await Expect(Page.Locator("main")).ToBeFocusedAsync();
        await Expect(Region).ToHaveTextAsync("Tall");
        var after = await Page.EvaluateAsync<double>("() => window.scrollY");
        Assert.InRange(after, before - 1, before + 1);
    }
}

/// <summary>Without the options (samples/Counter), a navigation leaves focus where it was and adds no live region.</summary>
[Collection(AppCollection.Name)]
public sealed class RouterFocusOffTests : PageTest
{
    public RouterFocusOffTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task Without_the_options_nothing_changes()
    {
        await OpenAsync("/settings");
        await Expect(Page.Locator("#settings-page")).ToHaveTextAsync("Pick a section.");

        var profile = Page.Locator(".subnav").GetByText("Profile");
        await profile.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");

        await Expect(Page.Locator("#settings-page")).ToHaveTextAsync("Profile settings.");
        await Expect(profile).ToBeFocusedAsync();
        await Expect(Page.Locator("[data-nwui-announcer]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("main[tabindex], h1[tabindex]")).ToHaveCountAsync(0);
    }
}
