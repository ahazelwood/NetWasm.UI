using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Lazy routes and views in a real browser (samples/LazyRouting, built with NetWasm code splitting): each lazy page's
/// code is a piece, <c>LazyRouting.&lt;piece&gt;.lazy.wasm</c>, fetched the first time the page is shown.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class LazyRouteTests : PageTest
{
    private readonly List<string> pieces = new();

    public LazyRouteTests(LazyRoutingServerFixture app) : base(app)
    {
    }

    private async Task StartAtAsync(string path)
    {
        Page.Request += (_, r) =>
        {
            if (r.Url.EndsWith(".lazy.wasm", StringComparison.Ordinal))
            {
                lock (pieces)
                {
                    pieces.Add(r.Url[(r.Url.LastIndexOf('/') + 1)..]);
                }
            }
        };
        await Page.GotoAsync(path);
        await Page.Locator("#page").WaitForAsync();
    }

    private string[] Pieces()
    {
        lock (pieces)
        {
            return pieces.ToArray();
        }
    }

    /// <summary>Delays the piece's response, so the fallback stays up long enough to see.</summary>
    private Task DelayAsync(string piece, int ms = 600) =>
        Page.RouteAsync("**/LazyRouting." + piece + ".lazy.wasm", async route =>
        {
            await Task.Delay(ms);
            await route.ContinueAsync();
        });

    /// <summary>Clicks <paramref name="selector"/> from the page's own script and reads the page in the same turn.</summary>
    private Task<string> ClickAndReadAsync(string selector) =>
        Page.EvaluateAsync<string>(
            "s => { document.querySelector(s).click(); " +
            "return (document.querySelector('#loading') ? 'loading|' : '') + (document.querySelector('#page')?.textContent ?? ''); }",
            selector);

    [Fact]
    public async Task Startup_fetches_no_piece_and_the_page_preloads_none()
    {
        await StartAtAsync("/");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Home");

        Assert.Empty(Pieces());
        Assert.Equal(0, await Page.Locator("link[rel=preload][href$='.lazy.wasm']").CountAsync());
        Assert.True(await Page.Locator("link[rel=preload][href$='LazyRouting.wasm']").CountAsync() == 1);
    }

    [Fact]
    public async Task First_visit_shows_the_fallback_then_the_page_and_a_second_visit_builds_at_once()
    {
        await StartAtAsync("/");
        await DelayAsync("settings");

        await Page.Locator("#nav-settings").ClickAsync();
        await Expect(Page.Locator("#loading")).ToHaveTextAsync("Loading…");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Settings");
        await Expect(Page.Locator("#loading")).ToHaveCountAsync(0);
        await Expect(Page).ToHaveTitleAsync("Settings");
        Assert.Equal(["LazyRouting.settings.lazy.wasm"], Pieces());

        // Code from the piece reacts to input: its effects and handlers run.
        await Page.Locator("#email").FillAsync("not an address");
        await Expect(Page.Locator("#valid")).ToHaveTextAsync("invalid");

        await Page.Locator("#nav-home").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Home");
        Assert.Equal("Settings", await ClickAndReadAsync("#nav-settings"));
        Assert.Single(Pieces());
    }

    [Fact]
    public async Task Hovering_a_link_preloads_its_piece_so_the_click_builds_at_once()
    {
        await StartAtAsync("/");

        var loaded = Page.WaitForResponseAsync("**/LazyRouting.reports.lazy.wasm");
        await Page.Locator("#nav-reports").HoverAsync();
        await loaded;

        // The host compiles and links the piece once it has the bytes; give it a moment before the click.
        await Page.WaitForTimeoutAsync(500);
        Assert.Equal("Reports", await ClickAndReadAsync("#nav-reports"));
        await Expect(Page.Locator("#sales li").First).ToHaveTextAsync("North: 3,340.75 (avg 49.9, top P2)");
        Assert.Equal(["LazyRouting.reports.lazy.wasm"], Pieces());
    }

    [Fact]
    public async Task Focus_preloads_a_piece_too()
    {
        await StartAtAsync("/");

        var loaded = Page.WaitForResponseAsync("**/LazyRouting.reports.lazy.wasm");
        await Page.Locator("#nav-reports").FocusAsync();
        await loaded;
        Assert.Equal(["LazyRouting.reports.lazy.wasm"], Pieces());
    }

    [Fact]
    public async Task A_failed_piece_reaches_the_error_boundary_and_retry_loads_it()
    {
        AllowConsoleError("500");
        await StartAtAsync("/");
        var failed = false;
        await Page.RouteAsync("**/LazyRouting.user.lazy.wasm", async route =>
        {
            if (!failed)
            {
                failed = true;
                await route.FulfillAsync(new() { Status = 500, Body = "unavailable" });
                return;
            }

            await route.ContinueAsync();
        });

        await Page.Locator("#nav-user").ClickAsync();
        await Expect(Page.Locator("#error")).ToContainTextAsync("Could not load the page");

        await Page.Locator("#retry").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("User 42");
        await Expect(Page.Locator("#joined")).ToHaveTextAsync("Joined Wednesday, 12 February 2020");
        await Expect(Page).ToHaveTitleAsync("User 42");
        Assert.Equal(["LazyRouting.user.lazy.wasm", "LazyRouting.user.lazy.wasm"], Pieces());
    }

    [Fact]
    public async Task A_failed_piece_makes_retry_reload_the_page_when_another_version_is_online()
    {
        // As after a deployment that kept no older version: the server has another one.
        AllowConsoleError("integrity");
        await StartAtAsync("/");
        var served = 0;
        await Page.RouteAsync("**/LazyRouting.user.lazy.wasm", async route =>
        {
            if (Interlocked.Increment(ref served) == 1)
            {
                await route.FulfillAsync(new() { Status = 200, ContentType = "application/wasm", BodyBytes = [0, 97, 115, 109, 1, 0, 0, 0] });
                return;
            }

            await route.ContinueAsync();
        });

        await Page.Locator("#nav-user").ClickAsync();
        await Expect(Page.Locator("#error")).ToContainTextAsync("failed its integrity check");

        // The same version is online: the piece loads again, in the same page.
        await Page.EvaluateAsync("() => { window.beforeRetry = true; }");
        await Page.Locator("#retry").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("User 42");
        Assert.True(await Page.EvaluateAsync<bool>("() => window.beforeRetry === true"));

        // Another one is: the page loads again.
        await Page.GotoAsync("/");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Home");
        await Page.RouteAsync("**/nwui.version.txt", route => route.FulfillAsync(new() { Body = "0123456789abcdef\n" }));
        Interlocked.Exchange(ref served, 0);
        await Page.Locator("#nav-user").ClickAsync();
        await Expect(Page.Locator("#error")).ToContainTextAsync("failed its integrity check");
        await Page.EvaluateAsync("() => { window.beforeRetry = true; }");
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Page.Load += (_, _) => reloaded.TrySetResult();
        await Page.Locator("#retry").ClickAsync();
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await Expect(Page.Locator("#page")).ToHaveTextAsync("User 42");
        Assert.False(await Page.EvaluateAsync<bool>("() => window.beforeRetry === true"));     // a new page, not a Reset
        Assert.Equal("/users/42", new Uri(Page.Url).AbsolutePath);
    }

    [Theory]
    [InlineData("/users/abc")]
    [InlineData("/users/-1")]
    [InlineData("/users/99999999")]
    public async Task A_user_id_that_is_not_a_user_shows_not_found(string path)
    {
        await StartAtAsync(path);
        await Expect(Page.Locator("#page")).ToHaveTextAsync("User not found");
        await Expect(Page).ToHaveTitleAsync("User not found");
        await Expect(Page.Locator("#error")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_lazy_layout_opened_directly_shows_its_nested_routes()
    {
        await StartAtAsync("/docs/intro");
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Introduction");
        await Expect(Page).ToHaveTitleAsync("Introduction");

        Assert.Equal("API", await ClickAndReadAsync("#nav-api"));    // in the loaded piece: at once
        await Expect(Page).ToHaveTitleAsync("Docs");
        Assert.Equal(["LazyRouting.docs.lazy.wasm"], Pieces());
    }

    [Fact]
    public async Task A_lazy_view_in_a_template_loads_when_shown()
    {
        await StartAtAsync("/");
        await DelayAsync("help");
        Assert.Empty(Pieces());

        await Page.Locator("#show-help").ClickAsync();
        await Expect(Page.Locator("#help-loading")).ToHaveTextAsync("Loading help…");
        await Expect(Page.Locator("#help")).ToHaveTextAsync("Lazy views load their code the first time they show.");
        Assert.Equal(["LazyRouting.help.lazy.wasm"], Pieces());
    }
}
