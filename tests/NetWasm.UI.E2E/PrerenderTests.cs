using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// samples/Counter is published with NetWasmUIPrerender: /, /counter and /todos are in their HTML before the
/// Wasm loads. Without NetWasmUIHydrate the app replaces that markup when it starts; with it, the page loads
/// nwui.hydrate.js and the app adopts the prerendered nodes instead of building them again.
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
    public async Task Without_NetWasmUIHydrate_the_app_replaces_the_prerendered_markup()
    {
        var requests = new List<string>();
        Page.Request += (_, r) => requests.Add(r.Url);
        await Page.AddInitScriptAsync(RememberPrerenderedNodes);
        await OpenAsync("/todos");
        await Expect(Page.Locator("li.todo")).ToHaveCountAsync(3);
        Assert.DoesNotContain("nwui:hydrate", await Page.ContentAsync());
        Assert.DoesNotContain(requests, u => u.Contains("nwui.hydrate.js", StringComparison.Ordinal));
        Assert.True(await Page.EvaluateAsync<bool>(
            "() => window.__prerendered.todo !== null && window.__prerendered.todo !== document.querySelector('li.todo')"));

        await Page.FillAsync("#new-todo", "Replaced");
        await Page.ClickAsync("#todos button[type=submit]");
        await Expect(Page.Locator("li.todo")).ToHaveCountAsync(4);
    }

    [Fact]
    public async Task With_NetWasmUIHydrate_the_app_hydrates_the_prerendered_markup()
    {
        // The page as prerender.mjs --hydrate writes it: the script tag before </body>, and the file next to the page.
        var script = File.ReadAllText(Path.Combine(
            AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "build", "hydrate.js"));
        await Page.RouteAsync("**/nwui.hydrate.js", route => route.FulfillAsync(new()
        {
            Body = script,
            ContentType = "text/javascript",
        }));
        await Page.RouteAsync("**/todos", async route =>
        {
            var response = await route.FetchAsync();
            var html = (await response.TextAsync()).Replace(
                "</body>", "<!--nwui:hydrate--><script src=\"/nwui.hydrate.js\"></script><!--/nwui:hydrate--></body>",
                StringComparison.Ordinal);
            await route.FulfillAsync(new() { Response = response, Body = html });
        });

        var warnings = new List<string>();
        Page.Console += (_, m) =>
        {
            if (m.Type == "warning")
            {
                warnings.Add(m.Text);
            }
        };
        await Page.AddInitScriptAsync(RememberPrerenderedNodes);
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

    // Runs before the app's module: remembers prerendered nodes.
    private const string RememberPrerenderedNodes = """
        document.addEventListener("readystatechange", () => {
            if (document.readyState === "interactive") {
                window.__prerendered = { todo: document.querySelector("li.todo"), nav: document.querySelector("nav") };
            }
        });
        """;
}
