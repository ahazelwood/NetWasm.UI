using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>@bind on radio buttons in a real browser (the Radio group section of samples/Primitives).</summary>
[Collection(AppCollection.Name)]
public sealed class RadioBindTests : PageTest
{
    public RadioBindTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app:not([data-nwui-prerender]) main h1").WaitForAsync();      // the app, not the prerendered page
    }

    [Fact]
    public async Task Radio_buttons_keep_their_values_and_the_selected_one_sets_the_signal()
    {
        await OpenPrimitivesAsync();
        var small = Page.Locator("#size-s");
        var medium = Page.Locator("#size-m");
        var large = Page.Locator("#size-l");

        Assert.Equal(["S", "M", "L"], new[] { await small.InputValueAsync(), await medium.InputValueAsync(), await large.InputValueAsync() });
        await Expect(medium).ToBeCheckedAsync();
        await Expect(Page.Locator("#size-picked")).ToHaveTextAsync("M");

        await small.CheckAsync();
        await Expect(Page.Locator("#size-picked")).ToHaveTextAsync("S");
        await Expect(medium).Not.ToBeCheckedAsync();

        // A label click selects its button too; the button whose value is an expression writes that value.
        await Page.Locator("#radio-demo").GetByText("Large").ClickAsync();
        await Expect(Page.Locator("#size-picked")).ToHaveTextAsync("L");
        await Expect(small).Not.ToBeCheckedAsync();

        // Selecting never rewrites the buttons' values.
        Assert.Equal(["S", "M", "L"], new[] { await small.InputValueAsync(), await medium.InputValueAsync(), await large.InputValueAsync() });
    }

    [Fact]
    public async Task Setting_the_signal_from_code_checks_the_matching_radio_button()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#size-l").CheckAsync();
        await Expect(Page.Locator("#size-picked")).ToHaveTextAsync("L");

        await Page.ClickAsync("#size-reset");

        await Expect(Page.Locator("#size-m")).ToBeCheckedAsync();
        await Expect(Page.Locator("#size-l")).Not.ToBeCheckedAsync();
        await Expect(Page.Locator("#size-picked")).ToHaveTextAsync("M");
    }
}
