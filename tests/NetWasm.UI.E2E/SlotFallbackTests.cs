using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Slot fallback content in a real browser (the Template language section of samples/Primitives): shown for an
/// unset slot, and for a passed slot that renders nothing until a button fills it.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SlotFallbackTests : PageTest
{
    public SlotFallbackTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#template-body").WaitForAsync();
    }

    [Fact]
    public async Task Slot_fallback_content_shows_only_for_an_unset_slot()
    {
        await OpenAsync();

        await Expect(Page.Locator("#tpl-card-given header")).ToHaveTextAsync("Given header");
        await Expect(Page.Locator("#tpl-card-default header")).ToHaveTextAsync("Default header");
    }

    [Fact]
    public async Task Slot_fallback_content_shows_while_a_passed_slot_renders_nothing()
    {
        await OpenAsync();
        var header = Page.Locator("#tpl-card-later header");
        await Expect(header).ToHaveTextAsync("Default header");

        await Page.ClickAsync("#tpl-later");
        await Expect(header).ToHaveTextAsync("Later header");

        await Page.ClickAsync("#tpl-later");
        await Expect(header).ToHaveTextAsync("Default header");
    }
}
