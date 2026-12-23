using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Two instances of the same module, each with its own <c>createDomHost({ root })</c>.</summary>
[Collection(AppCollection.Name)]
public sealed class MultiInstanceTests : PageTest
{
    public MultiInstanceTests(WidgetsServerFixture app) : base(app)
    {
    }

    private async Task OpenWidgetsAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("body[data-ready=true]").WaitForAsync();
    }

    [Fact]
    public async Task Instances_render_and_dispatch_independently()
    {
        await OpenWidgetsAsync();
        var first = Page.Locator("#first");
        var second = Page.Locator("#second");
        await Expect(first.Locator(".label")).ToHaveTextAsync("First");
        await Expect(second.Locator(".label")).ToHaveTextAsync("Second");

        await first.Locator(".inc").ClickAsync();
        await first.Locator(".inc").ClickAsync();
        await second.Locator(".inc").ClickAsync();

        await Expect(first.Locator(".count")).ToHaveTextAsync("2");
        await Expect(second.Locator(".count")).ToHaveTextAsync("1");
    }

    [Fact]
    public async Task Closing_one_instance_leaves_the_other_working()
    {
        await OpenWidgetsAsync();
        await Page.ClickAsync("#close-second");
        await Expect(Page.Locator("#second .widget")).ToHaveCountAsync(0);

        var first = Page.Locator("#first");
        await first.Locator(".inc").ClickAsync();
        await Expect(first.Locator(".count")).ToHaveTextAsync("1");
    }

    [Fact]
    public async Task Disposing_a_host_removes_its_popstate_listener_and_leaves_the_other_hosts()
    {
        await OpenWidgetsAsync();
        var calls = await Page.EvaluateAsync<int[]>("""
            async () => {
              const { createDomHost } = await import("/nwui/dom.mjs");
              const calls = [0, 0];
              const hosts = calls.map((_, i) => {
                const host = createDomHost({ root: document.createElement("div") });
                host.onPopState(() => calls[i]++);
                return host;
              });
              dispatchEvent(new PopStateEvent("popstate"));
              hosts[0].dispose();
              dispatchEvent(new PopStateEvent("popstate"));
              hosts[1].dispose();
              return calls;
            }
            """);
        Assert.Equal([1, 2], calls);
    }

    [Fact]
    public async Task Disposing_a_host_disposes_every_subscription_to_its_own_history_once()
    {
        await OpenWidgetsAsync();
        var disposed = await Page.EvaluateAsync<int[]>("""
            async () => {
              const { createDomHost } = await import("/nwui/dom.mjs");
              const disposed = [];
              const history = {
                currentPath: () => "/",
                navigate() {},
                onPopState() { const i = disposed.push(0) - 1; return { dispose() { disposed[i]++; } }; },
              };
              const host = createDomHost({ root: document.createElement("div"), history });
              host.onPopState(() => {});
              host.onPopState(() => {});
              host.dispose();
              host.dispose();
              return disposed;
            }
            """);
        Assert.Equal([1, 1], disposed);
    }
}
