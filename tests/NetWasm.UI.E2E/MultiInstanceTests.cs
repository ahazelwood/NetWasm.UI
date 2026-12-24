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

    // The runtime removes both listeners as an app stops and closes; dispose() removes them too.
    [Theory]
    [InlineData("app host")]
    [InlineData("host app")]
    [InlineData("host")]
    public async Task A_host_with_an_unload_warning_and_a_history_subscription_removes_each_listener_once(string order)
    {
        await OpenWidgetsAsync();
        var seen = await Page.EvaluateAsync<int[]>("""
            async order => {
              const { createDomHost } = await import("/nwui/dom.mjs");
              // Counts the removals that take a listener off the window; removing one that is gone does nothing.
              const added = new Set(), removed = { beforeunload: 0, popstate: 0 };
              const add = window.addEventListener, remove = window.removeEventListener;
              window.addEventListener = function (type, fn, ...rest) {
                if (type in removed) added.add(fn);
                return add.call(this, type, fn, ...rest);
              };
              window.removeEventListener = function (type, fn, ...rest) {
                if (added.delete(fn)) removed[type]++;
                return remove.call(this, type, fn, ...rest);
              };
              const calls = [0, 0];
              const [first, second] = calls.map((_, i) => {
                const host = createDomHost({ root: document.createElement("div") });
                host.setUnloadWarning(true);
                const subscription = host.onPopState(() => calls[i]++);
                return {
                  app() { host.setUnloadWarning(false); subscription.dispose(); },
                  host() { host.dispose(); },
                };
              });
              const look = () => {
                calls.fill(0);
                dispatchEvent(new PopStateEvent("popstate"));
                const asks = !dispatchEvent(new Event("beforeunload", { cancelable: true }));
                return [removed.beforeunload, removed.popstate, asks ? 1 : 0, ...calls];
              };
              const seen = look();
              for (const side of order.split(" ")) first[side]();
              seen.push(...look());
              for (const side of order.split(" ")) second[side]();
              seen.push(...look());
              window.addEventListener = add;
              window.removeEventListener = remove;
              return seen;
            }
            """, order);
        // Removed beforeunload and popstate listeners, whether the page asks, and each host's popstate calls.
        Assert.Equal(
            [
                0, 0, 1, 1, 1,
                1, 1, 1, 0, 1, // the first host is gone, the second keeps both of its listeners
                2, 2, 0, 0, 0,
            ], seen);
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

    [Fact]
    public async Task A_subscription_disposed_before_its_host_is_not_disposed_again()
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
              const first = host.onPopState(() => {});
              host.onPopState(() => {});
              first.dispose();
              first.dispose();
              host.dispose();
              return disposed;
            }
            """);
        Assert.Equal([1, 1], disposed);
    }

    [Fact]
    public async Task A_history_that_returns_no_subscription_does_not_break_dispose()
    {
        await OpenWidgetsAsync();
        var returned = await Page.EvaluateAsync<int[]>("""
            async () => {
              const { createDomHost } = await import("/nwui/dom.mjs");
              const results = [undefined, null, {}];
              const history = { currentPath: () => "/", navigate() {}, onPopState: i => results[i] };
              const host = createDomHost({ root: document.createElement("div"), history });
              const same = results.map((r, i) => host.onPopState(i) === r ? 1 : 0);
              host.dispose();
              return same;
            }
            """);
        Assert.Equal([1, 1, 1], returned);
    }

    [Theory]
    [InlineData("stop close dispose")]
    [InlineData("stop dispose close")]
    [InlineData("dispose close")]
    [InlineData("stop dispose")]
    public async Task An_apps_history_subscription_is_disposed_once_in_any_shutdown_order(string order)
    {
        await OpenWidgetsAsync();
        var calls = await Page.EvaluateAsync<int[]>("""
            async order => {
              const { open } = await import("/browser/Widgets.mjs");
              const { createDomHost } = await import("/nwui/dom.mjs");
              let subscribed = 0, disposed = 0;
              const history = {
                currentPath: () => "/",
                navigate() {},
                onPopState() { subscribed++; return { dispose() { disposed++; } }; },
              };
              const host = createDomHost({ root: document.createElement("div"), history });
              const app = await open({ modules: { "nwui.dom": host } });
              app.start("Third");
              const steps = { stop: () => app.stop(), close: () => app.close(), dispose: () => host.dispose() };
              for (const step of order.split(" ")) await steps[step]();
              return [subscribed, disposed];
            }
            """, order);
        Assert.Equal([1, 1], calls);
    }

    [Fact]
    public async Task Shutting_down_an_app_leaves_another_app_subscribed_to_their_shared_history()
    {
        await OpenWidgetsAsync();
        var left = await Page.EvaluateAsync<int[]>("""
            async () => {
              const { open } = await import("/browser/Widgets.mjs");
              const { createDomHost } = await import("/nwui/dom.mjs");
              const handlers = [];
              // As in many small event emitters, disposing twice removes the last handler: indexOf gives -1.
              const history = {
                currentPath: () => "/",
                navigate() {},
                onPopState(fn) { handlers.push(fn); return { dispose() { handlers.splice(handlers.indexOf(fn), 1); } }; },
              };
              const apps = [];
              for (const label of ["Third", "Fourth"]) {
                const host = createDomHost({ root: document.createElement("div"), history });
                const app = await open({ modules: { "nwui.dom": host } });
                app.start(label);
                apps.push({ async shutDown() { app.stop(); await app.close(); host.dispose(); } });
              }
              const second = handlers[1], left = [handlers.length];
              await apps[0].shutDown();
              left.push(handlers.length, handlers[0] === second ? 1 : 0);
              await apps[1].shutDown();
              left.push(handlers.length);
              return left;
            }
            """);
        Assert.Equal([2, 1, 1, 0], left);
    }
}
