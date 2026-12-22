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
    public async Task Sizes_observed_while_building_are_reported_after_hydration()
    {
        await OpenSsrAsync("/size");
        var box = Page.Locator("#size-box");
        await Expect(Page.Locator("#width")).ToHaveTextAsync("200");
        await Expect(Page.Locator("#second-width")).ToHaveTextAsync("200");

        // Both handlers observe the server's box, which hydration kept.
        await box.EvaluateAsync("e => { e.style.width = '300px'; }");
        await Expect(Page.Locator("#width")).ToHaveTextAsync("300");
        await Expect(Page.Locator("#second-width")).ToHaveTextAsync("300");

        // One of them going leaves the other observing.
        await Page.ClickAsync("#stop-second");
        await Expect(Page.Locator("#stop-second")).ToHaveCountAsync(0);
        await box.EvaluateAsync("e => { e.style.width = '400px'; }");
        await Expect(Page.Locator("#width")).ToHaveTextAsync("400");
        await Expect(Page.Locator("#second-width")).ToHaveTextAsync("300");
        Assert.DoesNotContain(warnings, w => w.Contains("did not match", StringComparison.Ordinal));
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
    public async Task Edits_focus_and_selection_made_before_the_app_starts_survive_hydration()
    {
        // Holds the client's .wasm until the user has worked in the server's form, so the edits precede hydration.
        var release = new TaskCompletionSource();
        await Page.RouteAsync("**/*.wasm", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await Page.AddInitScriptAsync("""
            document.addEventListener("readystatechange", () => {
                if (document.readyState === "interactive") window.__name = document.querySelector("#name");
            });
            """);
        await Page.GotoAsync("/form", new() { WaitUntil = WaitUntilState.Commit });
        await Page.Locator("#name").WaitForAsync();
        Assert.False(await Page.EvaluateAsync<bool>("() => document.documentElement.dataset.ready === 'true'"));

        await Page.UncheckAsync("#subscribe");
        await Page.SelectOptionAsync("#size", "Medium");
        await Page.FillAsync("#name", "Ada Lovelace");
        await Page.EvaluateAsync("() => document.querySelector('#name').setSelectionRange(4, 12)");
        release.SetResult();
        await Page.Locator("html[data-ready=true]").WaitForAsync();

        // The server's input is the app's: it kept the edit, the focus and the selection, and the model has the edits.
        Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('#name') === window.__name"));
        await Expect(Page.Locator("#name")).ToHaveValueAsync("Ada Lovelace");
        await Expect(Page.Locator("#name")).ToBeFocusedAsync();
        Assert.Equal(new[] { 4, 12 }, await Page.EvaluateAsync<int[]>("() => { const n = document.querySelector('#name'); return [n.selectionStart, n.selectionEnd]; }"));
        await Expect(Page.Locator("#subscribe")).Not.ToBeCheckedAsync();
        await Expect(Page.Locator("#size")).ToHaveValueAsync("Medium");
        await Expect(Page.Locator("#echo")).ToHaveTextAsync("Ada Lovelace|False|Medium|cheese,olives|first line/second line");

        // Typing goes on from the selection, into the bound model.
        await Page.Keyboard.TypeAsync("Byron");
        await Expect(Page.Locator("#name")).ToHaveValueAsync("Ada Byron");
        await Expect(Page.Locator("#echo")).ToHaveTextAsync("Ada Byron|False|Medium|cheese,olives|first line/second line");
    }

    [Fact]
    public async Task Client_side_navigation_loads_data_from_the_api()
    {
        await OpenSsrAsync("/");

        await Page.ClickAsync("nav a[href='/quotes']");
        await Expect(Page.Locator("#quotes li")).ToHaveCountAsync(3);
        Assert.Equal(1, await Page.EvaluateAsync<int>("() => window.__apiCalls"));
    }

    [Fact]
    public async Task A_page_has_its_route_title_from_the_server_and_keeps_it_after_hydration()
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/quotes");
        await Expect(page).ToHaveTitleAsync("Quotes");

        await OpenSsrAsync("/quotes");
        await Expect(Page).ToHaveTitleAsync("Quotes");

        // A page without a title gets the shell's back, which the server kept in <meta name="nwui-title">.
        await Page.ClickAsync("nav a[href='/']");
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – SSR");
        Assert.Empty(warnings);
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
public sealed class WasiSsrTests(WasiSsrServerFixture app) : SsrTests(app)
{
    [Fact]
    public async Task Keeps_serving_after_more_requests_than_wasmtime_has_instances()
    {
        // wasmtime serve allows 1000 core instances (about 250 of these components) at once. A handler whose
        // instances never finish, e.g. one that leaves the request undisposed, fails from about request 250 on.
        using var http = new HttpClient();
        for (var i = 0; i < 400; i++)
        {
            using var response = await http.GetAsync(App.BaseUrl + "/api/quotes");
            Assert.True(response.IsSuccessStatusCode, $"request {i}: {(int)response.StatusCode}");
        }
    }
}