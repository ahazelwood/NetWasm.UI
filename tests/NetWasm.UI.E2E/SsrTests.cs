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
    public async Task Hydrated_bound_controls_keep_the_server_values_and_stay_bound()
    {
        // Without JavaScript: the server's HTML carries the bound values.
        await using (var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false }))
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync("/form");
            await Expect(page.Locator("#name")).ToHaveValueAsync("Ada");
            await Expect(page.Locator("#subscribe")).ToBeCheckedAsync();
            await Expect(page.Locator("#size")).ToHaveValueAsync("Large");
            await Expect(page.Locator("#toppings")).ToHaveValuesAsync(new[] { "cheese", "olives" });
            Assert.Equal("first line<br>second line", await page.InnerHTMLAsync("#note"));
        }

        await Page.AddInitScriptAsync("""
            document.addEventListener("readystatechange", () => {
                if (document.readyState === "interactive") {
                    window.__form = { name: document.querySelector("#name"), toppings: document.querySelector("#toppings") };
                }
            });
            """);
        await OpenSsrAsync("/form");

        // The app adopted the server's controls and kept their values: nothing was rebuilt or reset.
        Assert.True(await Page.EvaluateAsync<bool>(
            "() => document.querySelector('#name') === window.__form.name && document.querySelector('#toppings') === window.__form.toppings"));
        await Expect(Page.Locator("#name")).ToHaveValueAsync("Ada");
        await Expect(Page.Locator("#subscribe")).ToBeCheckedAsync();
        await Expect(Page.Locator("#size")).ToHaveValueAsync("Large");
        await Expect(Page.Locator("#toppings")).ToHaveValuesAsync(new[] { "cheese", "olives" });
        await Expect(Page.Locator("#echo")).ToHaveTextAsync("Ada|True|Large|cheese,olives|first line/second line");

        // The adopted controls are bound: what the user changes reaches the model.
        await Page.FillAsync("#name", "Grace");
        await Page.UncheckAsync("#subscribe");
        await Page.SelectOptionAsync("#size", "Small");
        await Page.SelectOptionAsync("#toppings", new[] { "ham", "olives" });
        await Expect(Page.Locator("#echo")).ToHaveTextAsync("Grace|False|Small|ham,olives|first line/second line");

        // A bound file input too.
        await Expect(Page.Locator("#photo-name")).ToHaveTextAsync("none");
        await Page.SetInputFilesAsync("#photo", new FilePayload { Name = "cat.png", MimeType = "image/png", Buffer = new byte[] { 1, 2, 3 } });
        await Expect(Page.Locator("#photo-name")).ToHaveTextAsync("cat.png");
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

    private const string SharedMatch = "1: Programs must be written for people to read. — Harold Abelson";

    [Fact]
    public async Task Readers_of_one_query_share_one_server_load_and_one_transferred_result()
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
        var page = await context.NewPageAsync();

        await page.GotoAsync("/shared");
        await Expect(page.Locator("#first")).ToHaveTextAsync(SharedMatch);
        await Expect(page.Locator("#second")).ToHaveTextAsync(SharedMatch);
        var state = await page.Locator("script#nwui-state").TextContentAsync() ?? "";
        Assert.Equal(1, state.Split("\"$:").Length - 1);
    }

    [Fact]
    public async Task Hydrated_queries_start_with_the_transferred_result()
    {
        await OpenSsrAsync("/shared");

        await Expect(Page.Locator("#first")).ToHaveTextAsync(SharedMatch);
        await Expect(Page.Locator("#second")).ToHaveTextAsync(SharedMatch);
        Assert.Equal(0, await Page.EvaluateAsync<int>("() => window.__apiCalls"));
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Client_side_navigation_loads_a_shared_query_once()
    {
        await OpenSsrAsync("/");

        await Page.ClickAsync("nav a[href='/shared']");
        await Expect(Page.Locator("#first")).ToHaveTextAsync(SharedMatch);
        await Expect(Page.Locator("#second")).ToHaveTextAsync(SharedMatch);
        Assert.Equal(1, await Page.EvaluateAsync<int>("() => window.__apiCalls"));
    }
}

/// <summary>Server rendering in ASP.NET Core (<c>MapNetWasmUI(root)</c>).</summary>
[Collection(SsrCollection.Name)]
public sealed class AspNetCoreSsrTests(SsrServerFixture app) : SsrTests(app);

/// <summary>Server rendering in a NetWasm wasi:http component under wasmtime.</summary>
[Collection(WasiSsrCollection.Name)]
public sealed class WasiSsrTests(WasiSsrServerFixture app) : SsrTests(app);