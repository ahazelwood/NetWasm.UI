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
        await Expect(page).ToHaveTitleAsync("NetWasm.UI – Todos");
        await Expect(page.Locator("nav a.active")).ToHaveTextAsync("Todos");

        await page.GotoAsync("/counter");
        await Expect(page.Locator("#count")).ToHaveTextAsync("0");
        await Expect(page).ToHaveTitleAsync("NetWasm.UI – Counter page");      // the route title, written by the prerenderer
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

        // Route titles: the prerendered page's, then the client's after navigating.
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – Todos");
        await Page.Locator("nav").GetByText("Counter").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – Counter page");
        await Page.GoBackAsync();
        await Expect(Page).ToHaveTitleAsync("NetWasm.UI – Todos");
    }

    [Fact]
    public async Task Hydration_keeps_a_select_the_user_changed_before_the_app_started()
    {
        await Page.SetContentAsync(
            "<div id=\"app\" data-nwui-hydrate><div><select id=\"s\"><option value=\"a\" selected>A</option><option value=\"b\">B</option></select>"
            + "<select id=\"t\"><option value=\"a\" selected>A</option><option value=\"b\">B</option></select></div></div>");
        await Page.SelectOptionAsync("#s", "b");
        await Page.AddScriptTagAsync(new() { Path = Path.Combine(
            AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "build", "hydrate.js") });

        // The client renders the same markup and sets value = "a" on both selects, as a bound value would.
        var values = await Page.EvaluateAsync<string[]>("""
            () => {
                const n = document.createElement("div");
                n.innerHTML = document.getElementById("app").firstChild.innerHTML;
                for (const sel of n.querySelectorAll("select")) sel.__p = { value: "a" };
                const h = { nodes: [], idKey: "__id", key: "__k", rowKey: "__r", propKey: "__p", listeners: new Map(),
                    nodeListeners: new Map(), globals: new Map(), resized: new Map() };
                globalThis.__nwuiHydrate(n, document.getElementById("app"), h);
                return [document.getElementById("s").value, document.getElementById("t").value];
            }
            """);

        Assert.Equal(new[] { "b", "a" }, values);
    }

    [Fact]
    public async Task Hydration_keeps_the_value_and_selection_of_bound_selects()
    {
        // As the server writes them: the bound value and selection are the options marked selected.
        await Page.SetContentAsync(
            "<div id=\"app\" data-nwui-hydrate><div><select id=\"s\"><option value=\"a\">A</option><option value=\"b\" selected>B</option></select>"
            + "<select id=\"m\" multiple><option value=\"a\" selected>A</option><option value=\"b\">B</option><option value=\"c\" selected>C</option></select>"
            + "<select id=\"u\" multiple><option value=\"a\" selected>A</option><option value=\"b\">B</option></select></div></div>");
        await Page.SelectOptionAsync("#u", "b");
        var root = AppServerFixture.FindRepoRoot();
        await Page.AddScriptTagAsync(new() { Path = Path.Combine(root, "src", "NetWasm.UI.Browser", "binding.mjs"), Type = "module" });
        await Page.AddScriptTagAsync(new() { Path = Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "hydrate.js") });

        // The client renders the options without selected attributes and binds the selects as dom.mjs would.
        var values = await Page.EvaluateAsync<string[]>("""
            () => {
                const b = globalThis[Symbol.for("nwui.binding")];
                const reader = values => { let i = 0; return { i32: () => values.length, str: () => values[i++] }; };
                const n = document.createElement("div");
                n.innerHTML = document.getElementById("app").firstChild.innerHTML.replaceAll(" selected=\"\"", "");
                const [s, m, u] = n.querySelectorAll("select");
                s.value = "b";
                s.__p = { value: "b" };
                b.value(s, "b");
                b.select(m, reader(["a", "c"]));
                b.select(u, reader(["a"]));
                b.flush();
                const h = { nodes: [], idKey: "__id", key: "__k", rowKey: "__r", propKey: "__p", listeners: new Map(),
                    nodeListeners: new Map(), globals: new Map(), resized: new Map() };
                globalThis.__nwuiHydrate(n, document.getElementById("app"), h);
                const picked = id => Array.from(document.getElementById(id).selectedOptions, o => o.value).join();
                const before = [document.getElementById("s").value, picked("m"), picked("u")];

                // Options that arrive later show the bound selection again.
                const am = document.getElementById("m");
                am.replaceChildren();
                for (const v of ["a", "b", "c"]) {
                    const o = document.createElement("option");
                    o.value = v;
                    am.appendChild(o);
                    b.touch(o);
                }
                b.flush();
                return [...before, picked("m")];
            }
            """);

        Assert.Equal(new[] { "b", "a,c", "b", "a,c" }, values);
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
