using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Component contracts in a real browser (the Template language section of samples/Primitives): a declared event
/// raised by a child component reaches the parent's @on… handler.
/// </summary>
[Collection(PrimitivesCollection.Name)]
public sealed class ComponentContractTests : PageTest
{
    public ComponentContractTests(PrimitivesServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task A_declared_event_reaches_the_parent()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#template-body").WaitForAsync();
        await Expect(Page.Locator("#tpl-rated")).ToHaveTextAsync("0");

        await Page.Locator(".tpl-star[data-n='3']").ClickAsync();
        await Expect(Page.Locator("#tpl-rated")).ToHaveTextAsync("3");
    }
}
