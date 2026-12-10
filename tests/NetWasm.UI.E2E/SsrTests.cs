using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// samples/Ssr: a server renders each page to HTML (with the quotes as transfer state) and the browser app hydrates
/// it, adopting the server's DOM instead of building it again. Runs against both servers below.
/// </summary>
public abstract class SsrTests : PageTest
{
    // Runs before the page's module scripts: remembers server-rendered nodes, and counts requests to the quotes API.
    private const string Probe = """
        window.__apiCalls = 0;
        const fetch0 = window.fetch;
        window.fetch = (input, init) => {
            if (String(input?.url ?? input).includes("/api/quotes")) window.__apiCalls++;
            return fetch0(input, init);
        };
        document.addEventListener("readystatechange", () => {
            if (document.readyState === "interactive") {
                window.__server = { li: document.querySelector("#quotes li"), button: document.querySelector("#inc") };
            }
        });
        """;

    private readonly List<string> warnings = new();

    protected SsrTests(AppServerFixture app) : base(app)
    {
    }

    private async Task OpenSsrAsync(string path)
    {
        Page.Console += (_, m) =>
        {
            if (m.Type == "warning")
            {
                warnings.Add(m.Text);
            }
        };
        await Page.AddInitScriptAsync(Probe);
        await Page.GotoAsync(path);
        await Page.Locator("html[data-ready=true]").WaitForAsync();
    }

    [Fact]
    public async Task Pages_have_their_content_and_data_without_javascript()
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
        var page = await context.NewPageAsync();

        await page.GotoAsync("/quotes");
        await Expect(page.Locator("#app[data-nwui-hydrate] #quotes li")).ToHaveCountAsync(3);
        await Expect(page.Locator("nav a.active")).ToHaveTextAsync("Quotes");
        await Expect(page.Locator("script#nwui-state")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task The_app_adopts_the_server_dom_and_the_transferred_data()
    {
        await OpenSsrAsync("/quotes");

        await Expect(Page.Locator("#quotes li")).ToHaveCountAsync(3);
        Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('#quotes li') === window.__server.li"));
        Assert.Equal(0, await Page.EvaluateAsync<int>("() => window.__apiCalls"));
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Hydrated_elements_handle_events()
    {
        await OpenSsrAsync("/counter");

        Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('#inc') === window.__server.button"));
        await Page.ClickAsync("#inc");
        await Page.ClickAsync("#inc");
        await Expect(Page.Locator("#count")).ToHaveTextAsync("2");
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Client_side_navigation_loads_data_from_the_api()
    {
        await OpenSsrAsync("/");

        await Page.ClickAsync("nav a[href='/quotes']");
        await Expect(Page.Locator("#quotes li")).ToHaveCountAsync(3);
        Assert.Equal(1, await Page.EvaluateAsync<int>("() => window.__apiCalls"));
    }
}

/// <summary>Server rendering in ASP.NET Core (<c>MapNetWasmUI(root)</c>).</summary>
[Collection(SsrCollection.Name)]
public sealed class AspNetCoreSsrTests(SsrServerFixture app) : SsrTests(app);

/// <summary>Server rendering in a NetWasm wasi:http component under wasmtime.</summary>
[Collection(WasiSsrCollection.Name)]
public sealed class WasiSsrTests(WasiSsrServerFixture app) : SsrTests(app);