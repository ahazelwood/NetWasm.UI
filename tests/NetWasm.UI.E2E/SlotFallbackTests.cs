using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Slot fallback content in a real browser (the Template language section of samples/Primitives): shown for an
/// unset slot, and for a passed slot that renders nothing until a button fills it.
/// </summary>
[Collection(PrimitivesCollection.Name)]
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

    [Fact]
    public async Task Slot_fallback_content_shows_while_the_slot_content_plays_its_exit_animation()
    {
        await OpenAsync();
        var header = Page.Locator("#tpl-card-exit header");
        var leaving = header.Locator(".tpl-exit");
        await Expect(leaving).ToHaveTextAsync("Leaving header");
        await Expect(header.Locator("i")).ToHaveCountAsync(0);

        await Page.ClickAsync("#tpl-exit");

        // The fallback shows while the old header is still there, fading out (data-state="closed", 1.5 s) ...
        await Expect(header.Locator("i")).ToHaveTextAsync("Default header");
        await Expect(leaving).ToHaveAttributeAsync("data-state", "closed");
        // ... and stays once the animation has removed it.
        await Expect(leaving).ToHaveCountAsync(0);
        await Expect(header).ToHaveTextAsync("Default header");

        await Page.ClickAsync("#tpl-exit");
        await Expect(header).ToHaveTextAsync("Leaving header");
    }

    [Fact]
    public async Task Dom_mjs_has_content_answers_the_shared_cases_as_FakeDomHost_does()
    {
        await OpenAsync();
        // A second host of the same dom.mjs, on detached nodes, so the app's own host isn't touched.
        var script = File.ReadAllText(Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "dom.mjs"));
        await Page.AddScriptTagAsync(new() { Content = script + "\nglobalThis.__nwuiHasContentHost = createDomHost;", Type = "module" });
        await Page.WaitForFunctionAsync("() => typeof globalThis.__nwuiHasContentHost === 'function'");

        var wrong = new List<string>();
        foreach (var c in NetWasm.UI.Tests.HasContentCases.All)
        {
            var actual = await Page.EvaluateAsync<bool>(
                "([ops, start, end]) => { const host = globalThis.__nwuiHasContentHost({ root: document.createElement('div') }); host.applyBatch(new Uint8Array(ops)); return host.hasContent(start, end); }",
                new object[] { c.Ops.Select(b => (int)b).ToArray(), c.Start, c.End });
            if (actual != c.Expected)
            {
                wrong.Add(c.Name);
            }
        }

        Assert.Empty(wrong);
    }
}
