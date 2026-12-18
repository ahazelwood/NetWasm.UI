using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>@on event names written in another case, in a real browser (the Event names section of samples/Primitives).</summary>
[Collection(PrimitivesCollection.Name)]
public sealed class EventNameTests : PageTest
{
    public EventNameTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
    }

    [Fact]
    public async Task Mixed_case_click_handler_fires()
    {
        await OpenPrimitivesAsync();

        await Page.ClickAsync("#mixed-case");
        await Page.ClickAsync("#mixed-case");
        await Expect(Page.Locator("#clicks")).ToHaveTextAsync("2");
    }
}
