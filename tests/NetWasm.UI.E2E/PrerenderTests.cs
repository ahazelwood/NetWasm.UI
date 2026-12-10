using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// samples/Counter is published with NetWasmUIPrerender: /, /counter and /todos are in their HTML before the
/// Wasm loads, and the app hydrates that markup when it starts: it adopts the prerendered nodes instead of building them again.
/// </summary>
public sealed class PrerenderTests : PageTest
{
    public PrerenderTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task Pages_have_their_content_without_javascript()
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
        var page = await context.NewPageAsync();

        await page.GotoAsync("/todos");
        await Expect(page.Locator("#app[data-nwui-prerender] li.todo")).ToHaveCountAsync(3);
        await Expect(page.Locator("nav a.active")).ToHaveTextAsync("Todos");

        await page.GotoAsync("/counter");
        await Expect(page.Locator("#count")).ToHaveTextAsync("0");
        await Expect(page.Locator("#reset")).ToBeDisabledAsync();

        // A path that is not prerendered gets the bare page.
        await page.GotoAsync("/greet/world");
        await Expect(page.Locator("#app")).ToBeEmptyAsync();
    }

    [Fact]
    public async Task The_app_hydrates_the_prerendered_markup()
    {
        var warnings = new List<string>();
        Page.Console += (_, m) =>
        {
            if (m.Type == "warning")
            {
                warnings.Add(m.Text);
            }
        };
        // Runs before the app's module: remembers prerendered nodes.
        await Page.AddInitScriptAsync("""
            document.addEventListener("readystatechange", () => {
                if (document.readyState === "interactive") {
                    window.__prerendered = { todo: document.querySelector("li.todo"), nav: document.querySelector("nav") };
                }
            });
            """);
        await OpenAsync("/todos");
        await Expect(Page.Locator("li.todo")).ToHaveCountAsync(3);
        Assert.DoesNotContain("nwui:prerender", await Page.InnerHTMLAsync("#app"));
        Assert.True(await Page.EvaluateAsync<bool>(
            "() => window.__prerendered.todo !== null && window.__prerendered.todo === document.querySelector('li.todo')"
            + " && window.__prerendered.nav === document.querySelector('nav')"));
        Assert.DoesNotContain(warnings, w => w.Contains("did not match", StringComparison.Ordinal));

        // The adopted nodes are live: listeners and bindings work.
        await Page.FillAsync("#new-todo", "Prerendered");
        await Page.ClickAsync("#todos button[type=submit]");
        await Expect(Page.Locator("li.todo")).ToHaveCountAsync(4);
    }
}
