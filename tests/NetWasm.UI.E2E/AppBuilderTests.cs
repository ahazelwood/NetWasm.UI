using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// samples/AppBuilder: one <c>NetWasmApp</c> with two roots (#app, prerendered and hydrated, and #badge, mounted
/// fresh) sharing a <c>CartStore</c> singleton across roots and pages, then stopped and started again.
/// </summary>
public sealed class AppBuilderTests : PageTest
{
    public AppBuilderTests(AppBuilderServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task Two_roots_and_their_pages_share_one_singleton_and_the_prerendered_root_is_hydrated()
    {
        await Page.AddInitScriptAsync("""
            document.addEventListener("readystatechange", () => {
                if (document.readyState === "interactive") {
                    window.__prerendered = { nav: document.querySelector("#app nav"), add: document.querySelector("#add") };
                }
            });
            """);
        await OpenAsync("/");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 0");
        Assert.True(await Page.EvaluateAsync<bool>(
            "() => window.__prerendered.add !== null && window.__prerendered.add === document.querySelector('#add')"
            + " && window.__prerendered.nav === document.querySelector('#app nav')"));

        await Page.ClickAsync("#add");
        await Page.ClickAsync("#add");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 2");

        await Page.ClickAsync("#nav-cart");
        await Expect(Page.Locator("#cart-count")).ToHaveTextAsync("2 items");
        await Page.GoBackAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Products");
        await Page.ClickAsync("#add");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 3");
    }

    [Fact]
    public async Task A_page_without_a_hydration_marker_is_rendered_by_the_app()
    {
        var shell = await (await Page.APIRequest.GetAsync("/404.html")).TextAsync();
        Assert.DoesNotContain("data-nwui-prerender", shell);

        await OpenAsync("/missing");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Not found");
        await Page.ClickAsync("#nav-home");
        await Page.ClickAsync("#add");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 1");
    }

    [Fact]
    public async Task Stop_unmounts_and_disposes_and_a_new_app_starts_with_new_singletons()
    {
        await OpenAsync("/");
        await Page.ClickAsync("#add");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 1");

        Assert.Equal(1, await Page.EvaluateAsync<int>("() => nwuiApp.stop()"));
        await Expect(Page.Locator("#app > *")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#badge > *")).ToHaveCountAsync(0);
        Assert.Equal(1, await Page.EvaluateAsync<int>("() => nwuiApp.stop()")); // a second Stop does nothing

        // The stopped app's router no longer listens: history moves without errors.
        await Page.EvaluateAsync("() => { history.pushState(null, '', '/cart'); history.back(); }");

        await Page.EvaluateAsync("() => nwuiApp.start()");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 0");
        await Page.ClickAsync("#nav-cart");
        await Expect(Page.Locator("#cart-count")).ToHaveTextAsync("0 items");
        await Page.GoBackAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Products");
        await Page.ClickAsync("#add");
        await Expect(Page.Locator("#badge-count")).ToHaveTextAsync("Cart: 1");
    }
}
