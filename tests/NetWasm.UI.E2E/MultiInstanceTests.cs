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
    public async Task Turning_off_or_disposing_one_hosts_unload_warning_leaves_the_other_hosts()
    {
        await OpenWidgetsAsync();
        var asks = await Page.EvaluateAsync<bool[]>("""
            async () => {
              const { createDomHost } = await import("/nwui/dom.mjs");
              const asks = () => !dispatchEvent(new Event("beforeunload", { cancelable: true }));
              const [a, b, c] = [0, 1, 2].map(() => createDomHost({ root: document.createElement("div") }));
              for (const host of [a, b, c]) host.setUnloadWarning(true);
              const seen = [asks()];
              a.setUnloadWarning(false);
              seen.push(asks());
              b.dispose();
              seen.push(asks());
              c.setUnloadWarning(false);
              seen.push(asks());
              return seen;
            }
            """);
        Assert.Equal([true, true, true, false], asks);
    }

    [Fact]
    public async Task Disposing_a_host_removes_its_unload_warning()
    {
        await OpenWidgetsAsync();
        var asks = await Page.EvaluateAsync<bool[]>("""
            async () => {
              const { createDomHost } = await import("/nwui/dom.mjs");
              const asks = () => !dispatchEvent(new Event("beforeunload", { cancelable: true }));
              const host = createDomHost({ root: document.createElement("div") });
              host.setUnloadWarning(true);
              const before = asks();
              host.dispose();
              return [before, asks()];
            }
            """);
        Assert.Equal([true, false], asks);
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
}
