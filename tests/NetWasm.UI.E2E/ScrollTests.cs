using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Scrolling in a real browser (the Scrolling section of samples/Primitives): positions with events, and in code.</summary>
[Collection(AppCollection.Name)]
public sealed class ScrollTests : PageTest
{
    public ScrollTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#scroll-demo").WaitForAsync();
    }

    [Fact]
    public async Task A_scroll_listener_gets_the_position_with_the_event()
    {
        await OpenPrimitivesAsync();

        // A scroll the page makes, as a user's would: the listener gets where the box is and what is left below.
        await Page.Locator("#scroll-box").EvaluateAsync("e => { e.scrollTop = 250; }");

        // 1000 px of content in a 100 px box scrolled to 250: 650 left.
        await Expect(Page.Locator("#scroll-position")).ToHaveTextAsync("250 650");
    }

    [Fact]
    public async Task ScrollTo_and_ScrollBy_move_the_element_and_its_listener_sees_it()
    {
        await OpenPrimitivesAsync();
        var box = Page.Locator("#scroll-box");

        await Page.ClickAsync("#scroll-to");
        await Expect(Page.Locator("#scroll-position")).ToHaveTextAsync("300 600");
        Assert.Equal(300, await box.EvaluateAsync<double>("e => e.scrollTop"));

        // Relative: from where it is.
        await Page.ClickAsync("#scroll-by");
        await Expect(Page.Locator("#scroll-position")).ToHaveTextAsync("200 700");
        Assert.Equal(200, await box.EvaluateAsync<double>("e => e.scrollTop"));
    }
}
