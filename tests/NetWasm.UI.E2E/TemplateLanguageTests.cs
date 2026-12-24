using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Template language features in a real browser (the Template language section of samples/Primitives):
/// @switch, &lt;DynamicComponent&gt; with delegate equality compiled by NetWasm, and Use in an event handler.
/// </summary>
[Collection(PrimitivesCollection.Name)]
public sealed class TemplateLanguageTests : PageTest
{
    public TemplateLanguageTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#template-body").WaitForAsync();
    }

    [Fact]
    public async Task Switch_shows_one_case_at_a_time()
    {
        await OpenAsync();
        var shown = Page.Locator("#tpl-switch");
        await Expect(shown).ToHaveTextAsync("zero");

        await Page.ClickAsync("#tpl-next");
        await Expect(shown).ToHaveTextAsync("one or two (1)");
        await Page.ClickAsync("#tpl-next");
        await Expect(shown).ToHaveTextAsync("one or two (2)");
        await Page.ClickAsync("#tpl-next");
        await Expect(shown).ToHaveTextAsync("other");
        await Expect(shown.Locator("span")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Dynamic_keeps_its_component_until_the_factory_changes()
    {
        await OpenAsync();
        var pane = Page.Locator("#template-body .tpl-pane");
        await Expect(pane).ToHaveAttributeAsync("data-label", "even");
        await Expect(pane).ToHaveClassAsync("tpl-pane-body tpl-pane");

        // The pane's own state: two clicks.
        await pane.Locator(".tpl-count").ClickAsync();
        await pane.Locator(".tpl-count").ClickAsync();
        await Expect(pane.Locator(".tpl-count")).ToHaveTextAsync("2");

        // Re-running the factory expression yields an equal delegate (same method, same target): the pane stays.
        await Page.ClickAsync("#tpl-unrelated");
        await Expect(Page.Locator("#tpl-unrelated")).ToHaveTextAsync("Unrelated 1");
        await Expect(pane.Locator(".tpl-count")).ToHaveTextAsync("2");

        // A different method: a new component, with fresh state.
        await Page.ClickAsync("#tpl-next");
        await Expect(pane).ToHaveAttributeAsync("data-label", "odd");
        await Expect(pane.Locator(".tpl-count")).ToHaveTextAsync("0");
        await Expect(Page.Locator("#template-body .tpl-pane-body")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Use_works_in_an_event_handler()
    {
        await OpenAsync();

        await Page.ClickAsync("#tpl-theme");
        await Expect(Page.Locator("#tpl-theme-out")).ToHaveTextAsync("teal");
    }
}
