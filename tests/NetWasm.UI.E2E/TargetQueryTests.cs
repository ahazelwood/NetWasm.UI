using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>What an event hit, and Caps Lock, in a real browser (the What was hit section of samples/Primitives, built in C#).</summary>
[Collection(AppCollection.Name)]
public sealed class TargetQueryTests : PageTest
{
    public TargetQueryTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private ILocator Log => Page.Locator("#target-log");

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#target-demo").WaitForAsync();
    }

    [Fact]
    public async Task A_press_on_a_control_inside_the_card_is_not_a_drag()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#target-text").ClickAsync();
        await Expect(Log).ToHaveTextAsync("drag\n");         // the card matches .card itself, and isn't inside itself
        await Page.Locator("#target-label").ClickAsync();
        await Expect(Log).ToHaveTextAsync("drag\ncontrol\n");   // <b> in the button
        await Page.Locator("#target-inner").ClickAsync();
        await Expect(Log).ToHaveTextAsync("drag\ncontrol\ncontrol\n");
    }

    [Fact]
    public async Task One_listener_tells_the_row_that_was_clicked()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#target-span").ClickAsync();
        await Expect(Log).ToContainTextAsync("row 7 of target-span");
        await Page.Locator("#target-plain").ClickAsync();
        await Expect(Log).ToContainTextAsync("row none of target-plain");
    }

    [Fact]
    public async Task A_text_node_target_stands_for_its_element()
    {
        await OpenPrimitivesAsync();

        // The browser targets a text node with selectstart; here with an event the demo listens for.
        await Page.Locator("#target-span").EvaluateAsync("el => el.firstChild.dispatchEvent(new MouseEvent('click', { bubbles: true }))");

        await Expect(Log).ToContainTextAsync("row 7 of target-span");
    }

    [Fact]
    public async Task Inside_a_shadow_root_the_target_is_its_host()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#target-host").EvaluateAsync(
            """
            el => {
              const inner = document.createElement("button");
              inner.id = "in-shadow";
              el.attachShadow({ mode: "open" }).append(inner);
              inner.click();
            }
            """);

        await Expect(Log).ToContainTextAsync("host target-host");
    }

    [Fact]
    public async Task An_invalid_selector_throws_in_the_handler_and_the_page_keeps_working()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#target-invalid").ClickAsync();
        await Expect(Log).ToContainTextAsync("invalid threw");
        await Page.Locator("#target-span").ClickAsync();
        await Expect(Log).ToContainTextAsync("row 7 of target-span");
    }

    [Fact]
    public async Task The_password_field_tells_that_Caps_Lock_is_on()
    {
        await OpenPrimitivesAsync();
        var field = Page.Locator("#target-password");
        var hint = Page.Locator("#target-caps");

        // Playwright can't turn Caps Lock on, so the state comes with events built in the page.
        Task KeyAsync(string type, bool capsLock) => field.EvaluateAsync(
            "(el, [type, on]) => el.dispatchEvent(new KeyboardEvent(type, { key: 'a', bubbles: true, modifierCapsLock: on === 'on' }))",
            new[] { type, capsLock ? "on" : "off" });

        await field.FocusAsync();
        await KeyAsync("keydown", true);
        await Expect(hint).ToHaveTextAsync("Caps Lock is on");
        await KeyAsync("keyup", false);
        await Expect(hint).ToHaveTextAsync("");
        await KeyAsync("keyup", true);
        await Expect(hint).ToHaveTextAsync("Caps Lock is on");

        // As autofill sends it: a keydown that is a plain event, with no modifier state to ask for.
        await field.EvaluateAsync("el => el.dispatchEvent(new Event('keydown', { bubbles: true }))");
        await Expect(hint).ToHaveTextAsync("");

        await KeyAsync("keydown", true);
        await field.BlurAsync();
        await Expect(hint).ToHaveTextAsync("");
    }

    [Fact]
    public async Task An_app_that_asks_has_the_module()
    {
        // The counterpart of TargetQueryBundleTests.
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();

        Assert.Contains("targetMatchesWithin", page, StringComparison.Ordinal);
    }
}

/// <summary>An app that never asks what an event hit carries nothing of the module (Counter declares it).</summary>
public sealed class TargetQueryBundleTests : PageTest
{
    public TargetQueryBundleTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task An_app_that_never_asks_does_not_have_the_modules()
    {
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();
        var interop = await (await Page.APIRequest.GetAsync("/browser/interop.json")).TextAsync();

        Assert.DoesNotContain("targetMatches", page, StringComparison.Ordinal);
        Assert.DoesNotContain("CapsLock", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.DoesNotContain(import.GetProperty("module").GetString(), new[] { "nwui.target", "nwui.capslock" });
        }
    }
}
