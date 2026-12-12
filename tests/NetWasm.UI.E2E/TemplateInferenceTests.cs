using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Generic type inference in a real browser: samples/Primitives writes <c>&lt;ItemSelect Items="@Fruits" …&gt;</c>
/// without <c>TItem</c>, so the tag is built by a generated generic method that NetWasm compiles.
/// </summary>
[Collection(PrimitivesCollection.Name)]
public sealed class TemplateInferenceTests : PageTest
{
    public TemplateInferenceTests(PrimitivesServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task An_inferred_generic_select_still_selects()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        await Expect(Page.Locator("#select-state")).ToHaveTextAsync("Selected: none");

        await Page.Locator("#select-demo [aria-label='Fruit']").ClickAsync();
        // The select's own listbox: the page's model binding demos have native selects with a Banana option too.
        await Page.GetByLabel("Pick a fruit").GetByRole(AriaRole.Option, new() { Name = "Banana" }).ClickAsync();

        await Expect(Page.Locator("#select-state")).ToHaveTextAsync("Selected: Banana");
    }
}
