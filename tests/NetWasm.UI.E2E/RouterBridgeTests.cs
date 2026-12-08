using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// The router's bridge to the browser in dom.mjs, including the paths no sample takes: a custom history passed to
/// createDomHost, with or without the optional methods.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RouterBridgeTests : PageTest
{
    public RouterBridgeTests(RoutingServerFixture app) : base(app)
    {
    }

    private async Task OpenAsync(string path)
    {
        await Page.GotoAsync(path);
        await Page.Locator("#app:not([data-nwui-prerender]) #page").WaitForAsync();      // the app, not the prerendered page
    }

    // Imports the repo's dom.mjs (published apps bundle it, without exporting createDomHost) and runs `body` with
    // `dom` (the module) and `fake(extra)`, which makes a custom history with the required methods plus `extra`.
    private async Task<T> WithDomAsync<T>(string body)
    {
        var script = await File.ReadAllTextAsync(Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "dom.mjs"));
        await Page.RouteAsync("**/__test/dom.mjs", route => route.FulfillAsync(new() { Body = script, ContentType = "text/javascript" }));
        return await Page.EvaluateAsync<T>($$"""
        async () => {
            const dom = await import("/__test/dom.mjs");
            const fake = extra => Object.assign({
                currentPath: () => "/",
                navigate() {},
                onPopState() { return { dispose() {} }; },
            }, extra);
            const root = () => document.body.appendChild(document.createElement("div"));
            {{body}}
        }
        """);
    }

    [Fact]
    public async Task A_custom_history_can_take_titles_over_or_leave_them_to_the_document()
    {
        await OpenAsync("/");

        var result = await WithDomAsync<string[]>("""
            const taken = [];
            dom.createDomHost({ root: root(), history: fake({ setTitle: t => taken.push(t) }) }).setTitle("Taken");
            const before = document.title;
            dom.createDomHost({ root: root(), history: fake({}) }).setTitle("Plain");
            return [taken.join(","), before, document.title];
            """);

        Assert.Equal("Taken", result[0]);               // the custom history's setTitle, not the document's
        Assert.NotEqual("Taken", result[1]);
        Assert.Equal("Plain", result[2]);               // without setTitle, the document's title
    }

    [Fact]
    public async Task Null_gives_the_document_its_own_title_back_and_reaches_a_custom_history()
    {
        await OpenAsync("/");

        var result = await WithDomAsync<string[]>("""
            const taken = [];
            dom.createDomHost({ root: root(), history: fake({ setTitle: t => taken.push(String(t)) }) }).setTitle(null);

            // A page of its own: the title it had before the first route title comes back.
            const plain = document.implementation.createHTMLDocument("Own");
            const host = dom.createDomHost({ root: plain, history: fake({}) });
            host.setTitle("First");
            const first = plain.title;
            host.setTitle("Second");
            host.setTitle(null);
            const own = plain.title;

            // A prerendered page: its <title> is a route's, and its own is in <meta name="nwui-title">.
            const prerendered = document.implementation.createHTMLDocument("About");
            const meta = prerendered.createElement("meta");
            meta.name = "nwui-title";
            meta.content = "Shell";
            prerendered.head.append(meta);
            const host2 = dom.createDomHost({ root: prerendered, history: fake({}) });
            host2.setTitle("Next");
            host2.setTitle(null);

            return [taken.join(","), first, own, prerendered.title];
            """);

        Assert.Equal("null", result[0]);
        Assert.Equal("First", result[1]);
        Assert.Equal("Own", result[2]);
        Assert.Equal("Shell", result[3]);
    }

    [Fact]
    public async Task Debug_warnings_go_to_the_console()
    {
        await OpenAsync("/");
        var warning = Page.WaitForConsoleMessageAsync(new() { Predicate = m => m.Type == "warning" && m.Text == "nwui: test warning" });

        await WithDomAsync<bool>("""dom.consoleWarn("nwui: test warning"); return true;""");

        await warning;
    }

    [Fact]
    public async Task A_custom_history_without_positions_reports_none_and_ignores_go()
    {
        await OpenAsync("/");

        var result = await WithDomAsync<int[]>("""
            const moved = [];
            const full = dom.createDomHost({ root: root(), history: fake({ position: () => 7, go: d => moved.push(d) }) });
            const bare = dom.createDomHost({ root: root(), history: fake({}) });
            full.historyGo(-2);
            bare.historyGo(-2);                             // no go(): nothing to call
            return [full.historyPosition(), bare.historyPosition(), moved.length, moved[0]];
            """);

        Assert.Equal([7, -1, 1, -2], result);           // -1: the router then puts a refused step back with a replace
    }

    [Fact]
    public async Task BeforeUnload_stops_asking_once_there_is_nothing_to_lose()
    {
        await OpenAsync("/edit");
        var dialogs = new List<string>();
        Page.Dialog += async (_, dialog) =>
        {
            dialogs.Add(dialog.Type);
            await dialog.DismissAsync();
        };

        await Page.Locator("#guard-dirty").CheckAsync();
        await Page.Locator("#guard-dirty").UncheckAsync();   // the beforeunload listener is removed again
        await Page.CloseAsync(new() { RunBeforeUnload = true });
        await Task.Delay(500);

        Assert.Empty(dialogs);
    }

    [Fact]
    public async Task Reload_scrolls_back_to_the_top()
    {
        await OpenAsync("/edit");
        var build = await Page.Locator("#guard-build").TextContentAsync();
        await Page.EvaluateAsync("() => { document.body.style.minHeight = '5000px'; window.scrollTo(0, 2000); }");
        Assert.True(await Page.EvaluateAsync<double>("() => window.scrollY") > 0);

        // A plain click from script: Playwright's own click would scroll the link into view first.
        await Page.EvaluateAsync("() => document.getElementById('guard-reload').click()");

        await Expect(Page.Locator("#guard-build")).Not.ToHaveTextAsync(build!);
        await Page.WaitForFunctionAsync("() => window.scrollY === 0");
    }
}
