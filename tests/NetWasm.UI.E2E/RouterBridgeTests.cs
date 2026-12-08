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
    public async Task Debug_warnings_go_to_the_console()
    {
        await OpenAsync("/");
        var warning = Page.WaitForConsoleMessageAsync(new() { Predicate = m => m.Type == "warning" && m.Text == "nwui: test warning" });

        await WithDomAsync<bool>("""dom.consoleWarn("nwui: test warning"); return true;""");

        await warning;
    }
}
