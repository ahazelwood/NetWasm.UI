using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// A [Computed] property in a real browser (the Computed properties section of samples/Primitives): the generated getter
/// caches the value until what it reads changes, and a read after the component is removed still gives the current value.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ComputedTests : PageTest
{
    public ComputedTests(PrimitivesServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task A_computed_property_caches_until_its_source_changes_and_a_read_after_removal_is_current()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#computed-demo").WaitForAsync();
        await Expect(Page.Locator("#computed-shown")).ToHaveTextAsync("2");

        // The change makes the cache stale: the first read works the formula out, the second finds the cache.
        await Page.ClickAsync("#computed-change-read");
        await Expect(Page.Locator("#computed-readout")).ToHaveTextAsync("4 4 1");
        await Expect(Page.Locator("#computed-shown")).ToHaveTextAsync("4");

        // Removed, the component's cache is disposed: each read works the formula out and sees the change, not the last
        // cached 4.
        await Page.ClickAsync("#computed-remove");
        await Expect(Page.Locator("#computed-removed")).ToBeVisibleAsync();
        await Page.ClickAsync("#computed-change-read");
        await Expect(Page.Locator("#computed-readout")).ToHaveTextAsync("6 6 2");
    }
}
