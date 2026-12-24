using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Html.Portal in a real browser: content renders under the target, stays reactive and leaves with its owner.</summary>
[Collection(PrimitivesCollection.Name)]
public sealed class PortalTests : PageTest
{
    public PortalTests(PrimitivesServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task Portal_renders_under_its_target_stays_reactive_and_leaves_with_its_owner()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        var hosts = Page.Locator("[data-nwui-portal]");
        var card = Page.Locator("#portal-target > [data-nwui-portal] > .portal-card");
        await Expect(hosts).ToHaveCountAsync(0);

        // The card is placed in a clipped box but renders under #portal-target, so it is not clipped.
        await Page.ClickAsync("#portal-toggle");
        await Expect(card).ToHaveCountAsync(1);
        await Expect(hosts).ToHaveCountAsync(1);
        await Expect(Page.Locator("#portal-source *")).ToHaveCountAsync(0);
        await Expect(card).ToBeVisibleAsync();
        Assert.Equal("contents", await hosts.EvaluateAsync<string>("e => getComputedStyle(e).display"));

        // Handlers and bindings inside the portal work, and updates reach both sides.
        await Page.ClickAsync("#portal-increment");
        await Page.ClickAsync("#portal-increment");
        await Expect(Page.Locator("#portal-count")).ToHaveTextAsync("2");
        await Page.FillAsync("#portal-note", "hi");
        await Expect(Page.Locator("#portal-echo")).ToHaveTextAsync("hi");
        await Expect(Page.Locator("#portal-outside")).ToHaveTextAsync("2 · hi");

        // Disposing the owner (the @if branch) removes the content from the target.
        await Page.ClickAsync("#portal-toggle");
        await Expect(hosts).ToHaveCountAsync(0);
        await Expect(Page.Locator("#portal-target *")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#portal-count")).ToHaveCountAsync(0);

        // Showing it again mounts one fresh copy with one handler: a click counts once.
        await Page.ClickAsync("#portal-toggle");
        await Expect(card).ToHaveCountAsync(1);
        await Expect(Page.Locator("#portal-count")).ToHaveTextAsync("2");
        await Expect(Page.Locator("#portal-note")).ToHaveValueAsync("hi");
        await Page.ClickAsync("#portal-increment");
        await Expect(Page.Locator("#portal-count")).ToHaveTextAsync("3");
        await Expect(Page.Locator("#portal-outside")).ToHaveTextAsync("3 · hi");
    }
}
