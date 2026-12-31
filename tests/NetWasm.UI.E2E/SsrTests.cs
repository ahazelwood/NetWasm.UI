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

    [Theory]
    [InlineData("UTC", "2025-07-01 00:30", "strong", 0)]
    [InlineData("America/New_York", "2025-06-30 20:30", "em", 1)]
    public async Task Hydration_shows_the_users_time_and_warns_only_about_elements_that_differ(
        string zone, string time, string part, int warned)
    {
        await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, TimezoneId = zone });
        var page = await context.NewPageAsync();
        var said = new List<string>();
        page.Console += (_, m) =>
        {
            if (m.Type == "warning")
            {
                said.Add(m.Text);
            }
        };
        await page.AddInitScriptAsync("""
            document.addEventListener("readystatechange", () => {
                if (document.readyState !== "interactive") return;
                const p = document.querySelector("#moment");
                window.__server = { p, text: p.textContent, part: document.querySelector("#part").innerHTML };
            });
            """);

        await page.GotoAsync("/time");
        await page.Locator("html[data-ready=true]").WaitForAsync();

        Assert.Equal("2025-07-01 00:30", await page.EvaluateAsync<string>("() => window.__server.text"));
        Assert.Equal("<strong>Morning</strong>", await page.EvaluateAsync<string>("() => window.__server.part"));
        await Expect(page.Locator("#moment")).ToHaveTextAsync(time);
        await Expect(page.Locator("#part > *")).ToHaveCountAsync(1);
        await Expect(page.Locator("#part > " + part)).ToHaveCountAsync(1);
        // The page kept the server's paragraph and changed its text.
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('#moment') === window.__server.p"));
        Assert.Equal(warned, said.Count);
        Assert.All(said, w => Assert.StartsWith("NetWasm.UI: 1 prerendered or server-rendered node(s) did not match", w));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Bound_selects_show_their_option_from_the_start(bool rendered)
    {
        if (rendered)
        {
            await using var context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl, JavaScriptEnabled = false });
            var page = await context.NewPageAsync();
            await page.GotoAsync("/selects");
            await Expect(page.Locator("#fixed")).ToHaveValueAsync("b");
            await Expect(page.Locator("#rows")).ToHaveValueAsync("b");
            await OpenSsrAsync("/selects");
        }
        else
        {
            await OpenSsrAsync("/");
            await Page.ClickAsync("nav a[href='/selects']");
        }

        await Expect(Page.Locator("#fixed")).ToHaveValueAsync("b");
        await Expect(Page.Locator("#rows")).ToHaveValueAsync("b");
        await Page.ClickAsync("#load");
        await Expect(Page.Locator("#late")).ToHaveValueAsync("b");
        await Expect(Page.Locator("#kind")).ToHaveTextAsync("b");

        await Page.SelectOptionAsync("#late", "a");
        await Expect(Page.Locator("#fixed")).ToHaveValueAsync("a");
        await Expect(Page.Locator("#rows")).ToHaveValueAsync("a");
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_select_with_an_empty_value_and_no_empty_option_writes_its_first_enabled_option(bool rendered)
    {
        await OpenSsrAsync(rendered ? "/selects" : "/");
        if (!rendered)
        {
            await Page.ClickAsync("nav a[href='/selects']");
        }

        await Expect(Page.Locator("#first-value")).ToHaveTextAsync("a");
        await Expect(Page.Locator("#first")).ToHaveValueAsync("a");

        // Options that arrive later.
        await Expect(Page.Locator("#first-late-value")).ToHaveTextAsync("");
        await Page.ClickAsync("#load");
        await Expect(Page.Locator("#first-late-value")).ToHaveTextAsync("a");
        await Expect(Page.Locator("#first-late")).ToHaveValueAsync("a");

        // The user's choice, then a value the app clears.
        await Page.SelectOptionAsync("#first", "b");
        await Expect(Page.Locator("#first-value")).ToHaveTextAsync("b");
        await Page.ClickAsync("#clear");
        await Expect(Page.Locator("#first-value")).ToHaveTextAsync("a");
        await Expect(Page.Locator("#first")).ToHaveValueAsync("a");

        // Everything else keeps its value: one no option has, a placeholder, a list box, a select the app handles.
        await Expect(Page.Locator("#unknown-value")).ToHaveTextAsync("gone");
        await Expect(Page.Locator("#unknown")).ToHaveJSPropertyAsync("selectedIndex", -1);
        await Expect(Page.Locator("#placeholder")).ToHaveJSPropertyAsync("selectedIndex", 0);
        await Expect(Page.Locator("#list")).ToHaveJSPropertyAsync("selectedIndex", -1);
        await Expect(Page.Locator("#untouched-value")).ToHaveTextAsync("[] 0");

        // An app that sets it back to empty is asked once.
        await Expect(Page.Locator("#refused-value")).ToHaveTextAsync("[] 1");
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task A_choice_made_before_the_app_starts_wins_over_an_empty_value()
    {
        // Holds the client's .wasm until the user has chosen, so the choice precedes hydration.
        var release = new TaskCompletionSource();
        await Page.RouteAsync("**/*.wasm", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await Page.GotoAsync("/selects", new() { WaitUntil = WaitUntilState.Commit });
        await Page.SelectOptionAsync("#first", "b");
        Assert.False(await Page.EvaluateAsync<bool>("() => document.documentElement.dataset.ready === 'true'"));
        release.SetResult();
        await Page.Locator("html[data-ready=true]").WaitForAsync();

        await Expect(Page.Locator("#first-value")).ToHaveTextAsync("b");
        await Expect(Page.Locator("#first")).ToHaveValueAsync("b");
    }

    [Fact]
    public async Task Inputs_nobody_touched_get_no_events_from_hydration()
    {
        // Their value differs from their value attribute all the same: "on", "50" or "#000000".
        await Page.GotoAsync("/form");
        await Page.Locator("html[data-ready=true]").WaitForAsync();
        await Page.CheckAsync("#own-radio");
        await Expect(Page.Locator("#edits")).ToHaveTextAsync("radio input on;radio change on;");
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
        await Page.CheckAsync("#own-checkbox");
        await Page.FillAsync("#own-range", "80");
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

        // Only the edited ones of the inputs that aren't bound got events.
        await Expect(Page.Locator("#own-range")).ToHaveValueAsync("80");
        await Expect(Page.Locator("#edits")).ToHaveTextAsync("range input 80;range change 80;checkbox input on;checkbox change on;");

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

    [Fact]
    public async Task Server_functions_negotiate_the_format_and_guard_their_arguments()
    {
        using var http = new HttpClient();

        using (var json = await http.GetAsync(App.BaseUrl + "/api/quotes/search?term=read"))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, json.StatusCode);
            Assert.Equal("application/json", json.Content.Headers.ContentType?.MediaType);
            Assert.StartsWith("[\"", await json.Content.ReadAsStringAsync());
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, App.BaseUrl + "/api/quotes"))
        {
            request.Headers.Accept.ParseAdd("application/vnd.msgpack");
            using var msgpack = await http.SendAsync(request);
            Assert.Equal(System.Net.HttpStatusCode.OK, msgpack.StatusCode);
            Assert.Equal("application/vnd.msgpack", msgpack.Content.Headers.ContentType?.MediaType);
            var body = await msgpack.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(body);
            Assert.True((body[0] & 0xF0) == 0x90 || body[0] == 0xDC, "a MessagePack array");
        }

        using (var tooLong = await http.GetAsync(App.BaseUrl + "/api/quotes/search?term=" + new string('x', 41)))
        {
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, tooLong.StatusCode);
            Assert.Contains("\"InvalidArgument\"", await tooLong.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task A_quote_that_is_already_there_is_refused_and_both_lists_still_show()
    {
        AllowConsoleError("400"); // the browser logs the refused request
        await OpenSsrAsync("/quotes");
        var quote = await Page.Locator("#quotes li").First.TextContentAsync();

        await Page.FillAsync("#quote-text", quote!);
        await Page.ClickAsync("#add-quote button");
        await Expect(Page.Locator("#add-quote .error")).ToHaveTextAsync("That quote is already in the list.");
        await Expect(Page.Locator("#quotes li")).ToHaveCountAsync(3);

        await Page.ClickAsync("#stream");
        await Expect(Page.Locator("#stream-status")).ToHaveTextAsync("Done", new() { Timeout = 15_000 });
        await Expect(Page.Locator("#streamed li")).ToHaveCountAsync(3);
    }

    [Fact]
    public async Task A_streaming_query_shows_each_item_as_it_arrives()
    {
        await OpenSsrAsync("/quotes");

        // The page itself notes when it shows the first quote and when it is done: the stream lasts about a second, so
        // on a slow machine a look from here can come after its end.
        await Page.EvaluateAsync("""
            () => {
                const seen = window.__stream = {};
                new MutationObserver(() => {
                    const status = document.querySelector("#stream-status").textContent;
                    if (status === "Streaming…" && document.querySelector("#streamed li")) seen.first ??= performance.now();
                    if (status === "Done") seen.done ??= performance.now();
                }).observe(document.querySelector("#stream-status").parentElement, { subtree: true, childList: true, characterData: true });
            }
            """);

        await Page.ClickAsync("#stream");
        await Expect(Page.Locator("#stream-status")).ToHaveTextAsync("Done", new() { Timeout = 15_000 });

        // The first quote shows while the server is still producing the others, one every 400 ms. A stream that arrives
        // all at once shows it just before the end, or not at all (-1).
        var ahead = await Page.EvaluateAsync<double>("() => window.__stream.done - (window.__stream.first ?? window.__stream.done + 1)");
        Assert.True(ahead >= 200, $"the first quote showed {ahead} ms before the end");
        Assert.True(await Page.Locator("#streamed li").CountAsync() >= 3);
        Assert.Equal(await Page.Locator("#quotes li").First.TextContentAsync(), await Page.Locator("#streamed li").First.TextContentAsync());
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("application/x-ndjson")]
    [InlineData("application/vnd.msgpack")]
    public async Task A_streaming_query_sends_each_item_as_it_is_produced(string accept)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, App.BaseUrl + "/api/fn/quotes.stream.v1");
        request.Headers.Accept.ParseAdd(accept);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(accept, response.Content.Headers.ContentType?.MediaType);

        // The server writes a quote every 400 ms; the first one arrives long before the last.
        await using var body = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[64 * 1024];
        var read = await body.ReadAsync(buffer);
        var first = clock.ElapsedMilliseconds;
        var total = read;
        while (read > 0)
        {
            read = await body.ReadAsync(buffer.AsMemory(total));
            total += read;
        }

        var last = clock.ElapsedMilliseconds;
        Assert.True(last - first >= 600, $"first bytes at {first} ms, end at {last} ms");
        var bytes = buffer.AsSpan(0, total);
        if (accept == "application/x-ndjson")
        {
            var lines = System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\n').Split('\n');
            Assert.True(lines.Length >= 4, string.Join("\n", lines));
            Assert.StartsWith("{\"item\":\"", lines[0]);
            Assert.Equal("{\"end\":true}", lines[^1]);
        }
        else
        {
            Assert.Equal(new byte[] { 0x92, 0x00 }, bytes[..2].ToArray());
            Assert.Equal(new byte[] { 0x91, 0x02 }, bytes[^2..].ToArray());
        }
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

    [Fact]
    public async Task Browsers_keep_the_files_of_a_version_and_ask_again_for_pages()
    {
        using var http = new HttpClient();
        using var page = await http.GetAsync(App.BaseUrl + "/");
        Assert.True(page.Headers.CacheControl is { Private: true, NoCache: true });
        // A page too, although its address looks like that of a version's file: it must not reach a shared cache.
        using var disguised = await http.GetAsync(App.BaseUrl + "/v/0123456789abcdef/account");
        Assert.Equal("text/html", disguised.Content.Headers.ContentType!.MediaType);
        Assert.True(disguised.Headers.CacheControl is { Private: true, NoCache: true, Public: false, MaxAge: null });

        var script = System.Text.RegularExpressions.Regex.Match(await page.Content.ReadAsStringAsync(), "/v/[0-9a-f]{16}/app\\.mjs").Value;
        using var file = await http.GetAsync(App.BaseUrl + script);
        Assert.Contains("immutable", file.Headers.CacheControl!.ToString());
        using var root = await http.GetAsync(App.BaseUrl + "/app.mjs");
        Assert.Equal("no-cache", root.Headers.CacheControl!.ToString());
        using var recover = await http.GetAsync(App.BaseUrl + "/nwui.recover.js");
        Assert.Equal("public, max-age=86400", recover.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task Server_function_routes_answer_other_methods_with_405()
    {
        using var http = new HttpClient();
        using var post = await http.PostAsync(App.BaseUrl + "/api/quotes", new StringContent(""));
        Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, post.StatusCode);
        Assert.Contains("GET", post.Content.Headers.Allow);
    }
}
