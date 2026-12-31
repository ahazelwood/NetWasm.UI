using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>The files <c>dotnet publish</c> compressed for <c>MapNetWasmUI</c>, in a browser.</summary>
[Collection(SsrCollection.Name)]
public sealed class PublishedClientTests(PublishedSsrServerFixture app) : PageTest(app)
{
    [Fact]
    public async Task The_app_starts_from_its_precompressed_files()
    {
        var responses = new List<IResponse>();
        Page.Response += (_, response) => responses.Add(response);

        await Page.GotoAsync("/counter");
        await Page.Locator("html[data-ready=true]").WaitForAsync();

        // The server has no compression middleware, so a compressed response is one of the published files.
        var files = responses.Where(r => r.Url.Contains("/browser/", StringComparison.Ordinal)).ToList();
        Assert.Contains(files, r => r.Url.EndsWith(".wasm", StringComparison.Ordinal));
        foreach (var file in files)
        {
            // samples/Ssr publishes versioned files, which browsers keep.
            Assert.Matches("/v/[0-9a-f]{16}/browser/", file.Url);
            Assert.Contains("immutable", await file.HeaderValueAsync("cache-control"));

            // Not every browser accepts Brotli over plain http, even from localhost. Chromium does.
            var accept = await file.Request.HeaderValueAsync("accept-encoding") ?? "";
            var brotli = AppServerFixture.BrowserName == "chromium" || accept.Contains("br", StringComparison.Ordinal);
            Assert.Equal((file.Url, brotli ? "br" : null), (file.Url, await file.HeaderValueAsync("content-encoding")));
        }

        await Page.ClickAsync("#inc");
        await Expect(Page.Locator("#count")).ToHaveTextAsync("1");
    }
}
