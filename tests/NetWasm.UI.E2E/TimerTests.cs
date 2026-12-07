using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Html.After and DomEvent.PointerType in a real browser (the Hover delay section of samples/Primitives).</summary>
[Collection(AppCollection.Name)]
public sealed class TimerTests : PageTest
{
    public TimerTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app:not([data-nwui-prerender]) main h1").WaitForAsync();      // the app, not the prerendered page
    }

    [Fact]
    public async Task Mouse_hover_opens_after_the_delay_and_leaving_closes()
    {
        await OpenPrimitivesAsync();
        var state = Page.Locator("#hover-state");

        await Page.Locator("#hover-target").HoverAsync();

        await Expect(Page.Locator("#pointer-type")).ToHaveTextAsync("mouse");
        await Expect(state).ToHaveTextAsync("open");

        await Page.Mouse.MoveAsync(0, 0);
        await Expect(state).ToHaveTextAsync("closed");
    }

    [Fact]
    public async Task Leaving_before_the_delay_cancels_the_timer()
    {
        await OpenPrimitivesAsync();
        var target = Page.Locator("#hover-target");

        await target.DispatchEventAsync("pointerenter", new { pointerType = "pen" });
        await target.DispatchEventAsync("pointerleave", new { pointerType = "pen" });
        await Expect(Page.Locator("#pointer-type")).ToHaveTextAsync("pen");
        await Page.WaitForTimeoutAsync(1000);

        await Expect(Page.Locator("#hover-state")).ToHaveTextAsync("closed");
    }

    [Fact]
    public async Task Touch_pointers_are_reported_and_do_not_start_the_timer()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#hover-target").DispatchEventAsync("pointerenter", new { pointerType = "touch" });
        await Expect(Page.Locator("#pointer-type")).ToHaveTextAsync("touch");
        await Page.WaitForTimeoutAsync(1000);

        await Expect(Page.Locator("#hover-state")).ToHaveTextAsync("closed");
    }
}
