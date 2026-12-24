using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Pointer capture and the caret in a real browser (the "Pointer and caret" section of samples/Primitives, built in C#).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class PointerSelectionTests : PageTest
{
    public PointerSelectionTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private ILocator Log => Page.Locator("#pointer-selection-log");

    private ILocator Thumb => Page.Locator("#ptr-thumb");

    private ILocator Position => Page.Locator("#ptr-value");

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#pointer-selection-demo").WaitForAsync();
        await Thumb.ScrollIntoViewIfNeededAsync();
    }

    // Presses the mouse on the thumb and returns where.
    private async Task<(float X, float Y)> PressThumbAsync()
    {
        var box = (await Thumb.BoundingBoxAsync())!;
        var (x, y) = (box.X + 10, box.Y + 10);
        await Page.Mouse.MoveAsync(x, y);
        await Page.Mouse.DownAsync();
        await Expect(Log).ToContainTextAsync("down");
        return (x, y);
    }

    [Fact]
    public async Task A_captured_pointer_keeps_moving_the_thumb_outside_it()
    {
        await OpenPrimitivesAsync();
        var (_, y) = await PressThumbAsync();

        // Far below the track, over other elements: without the capture they would get the moves.
        await Page.Mouse.MoveAsync(120, y + 150);
        await Expect(Position).ToHaveTextAsync("120");
        await Page.Mouse.MoveAsync(90, y + 200);
        await Expect(Position).ToHaveTextAsync("90");

        await Page.Mouse.UpAsync();
        await Expect(Log).ToContainTextAsync("lost at thumb");
        await Page.Mouse.MoveAsync(40, y);
        await Expect(Position).ToHaveTextAsync("90");
    }

    [Fact]
    public async Task A_second_pointer_does_not_move_the_thumb_or_end_the_drag()
    {
        await OpenPrimitivesAsync();
        var (_, y) = await PressThumbAsync();
        await Page.Mouse.MoveAsync(100, y);
        await Expect(Position).ToHaveTextAsync("100");

        // Another finger's events, built in the page: only Chromium can be driven with a real second pointer.
        await Thumb.EvaluateAsync(
            """
            el => {
              for (const type of ["pointerdown", "pointermove", "pointerup", "lostpointercapture"])
                el.dispatchEvent(new PointerEvent(type, { pointerId: 4242, pointerType: "touch", clientX: 5, bubbles: true, cancelable: true }));
            }
            """);
        await Expect(Position).ToHaveTextAsync("100");
        await Expect(Log).Not.ToContainTextAsync("lost");

        await Page.Mouse.MoveAsync(130, y);
        await Expect(Position).ToHaveTextAsync("130");
        await Page.Mouse.UpAsync();
        await Expect(Log).ToContainTextAsync("lost at thumb");
    }

    [Fact]
    public async Task Releasing_the_capture_ends_the_drag_while_the_button_is_still_down()
    {
        await OpenPrimitivesAsync();
        var (_, y) = await PressThumbAsync();
        await Page.Mouse.MoveAsync(100, y);
        await Expect(Position).ToHaveTextAsync("100");

        await Thumb.PressAsync("Escape");
        // The browser fires lostpointercapture before the pointer's next event.
        await Page.Mouse.MoveAsync(150, y + 1);

        await Expect(Log).ToContainTextAsync("lost at thumb");
        await Expect(Position).ToHaveTextAsync("100");
        await Page.Mouse.UpAsync();
    }

    [Fact]
    public async Task Removing_the_element_that_holds_the_pointer_tells_the_document()
    {
        await OpenPrimitivesAsync();
        var (_, y) = await PressThumbAsync();
        await Page.Mouse.MoveAsync(100, y);   // the capture takes effect at the pointer's next event
        await Expect(Position).ToHaveTextAsync("100");

        // Not with the mouse, which is held down on the thumb.
        await Page.Locator("#ptr-remove").DispatchEventAsync("click");
        await Expect(Thumb).ToHaveCountAsync(0);
        await Page.Mouse.MoveAsync(150, y + 50);

        await Expect(Log).ToContainTextAsync("lost at document");
        await Page.Mouse.UpAsync();
        await Expect(Position).ToHaveTextAsync("100");
        await Expect(Log).Not.ToContainTextAsync("up at");
    }

    [Fact]
    public async Task An_element_removed_before_its_capture_took_effect_still_ends_the_drag_once()
    {
        await OpenPrimitivesAsync();
        // Removed by the press itself, once the thumb's handler has asked for the capture. Not from the test afterwards:
        // the browser sends a move of its own when the layout changes, and on a slow machine that came first.
        await Page.EvaluateAsync(
            "() => document.addEventListener('pointerdown', () => document.querySelector('#ptr-remove').click(), { once: true })");
        var (_, y) = await PressThumbAsync();
        await Expect(Thumb).ToHaveCountAsync(0);
        await Page.Mouse.MoveAsync(150, y + 50);
        await Page.Mouse.UpAsync();

        // Chromium and Firefox send no lostpointercapture for a capture that never took effect, so the pointer's own end
        // ends the drag. WebKit does send it, to the document, and the pointerup after it must not end the drag again.
        var end = AppServerFixture.BrowserName == "webkit" ? "lost" : "up";
        await Expect(Log).ToHaveTextAsync(new System.Text.RegularExpressions.Regex($@"^\s*down\s+{end} at document\s*$"));
        await Expect(Position).ToHaveTextAsync("0");
    }

    [Fact]
    public async Task Capturing_a_pointer_that_is_gone_is_reported_and_the_page_goes_on()
    {
        AllowConsoleError("setPointerCapture() failed");
        await OpenPrimitivesAsync();
        await PressThumbAsync();
        await Page.Mouse.UpAsync();
        await Expect(Log).ToContainTextAsync("lost at thumb");

        await Page.Locator("#ptr-stale").ClickAsync();

        await PressThumbAsync();
        await Page.Mouse.UpAsync();
        await Expect(Log).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("down\\s+lost at thumb\\s+down\\s+lost at thumb"));
    }

    [Fact]
    public async Task The_pointer_is_read_during_the_handler_only()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#ptr-late").ClickAsync();

        // The E2E apps are Debug builds, which throw; a Release build gives -1.
        await Expect(Log).ToContainTextAsync("late pointer threw");
    }

    [Fact]
    public async Task A_click_from_the_keyboard_has_no_pointer()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#ptr-click").FocusAsync();

        await Page.Keyboard.PressAsync("Enter");

        await Expect(Log).ToContainTextAsync("click pointer=none");
    }

    [Fact]
    public async Task Backspace_removes_a_chip_only_with_the_caret_at_the_start()
    {
        await OpenPrimitivesAsync();
        var input = Page.Locator("#sel-chip-input");
        var chips = Page.Locator("#sel-chips");
        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("abc");

        await Page.Keyboard.PressAsync("Backspace");
        await Expect(input).ToHaveValueAsync("ab");
        await Expect(chips).ToHaveTextAsync("red,green");

        // Text selected from the start: Backspace deletes it, and no chip.
        await input.EvaluateAsync("el => el.setSelectionRange(0, 1)");
        await Page.Keyboard.PressAsync("Backspace");
        await Expect(input).ToHaveValueAsync("b");
        await Expect(chips).ToHaveTextAsync("red,green");

        await input.EvaluateAsync("el => el.setSelectionRange(0, 0)");
        await Page.Keyboard.PressAsync("Backspace");
        await Expect(input).ToHaveValueAsync("b");
        await Expect(chips).ToHaveTextAsync("red");
    }

    private Task<int> CaretAsync(string selector) => Page.Locator(selector).EvaluateAsync<int>("el => el.selectionStart");

    [Fact]
    public async Task A_masked_field_keeps_the_caret_where_the_user_types()
    {
        await OpenPrimitivesAsync();
        var card = Page.Locator("#sel-card");
        await card.FocusAsync();
        await Page.Keyboard.TypeAsync("12345678");
        await Expect(card).ToHaveValueAsync("1234 5678");
        Assert.Equal(9, await CaretAsync("#sel-card"));

        // In the middle, where a value written by code would send the caret to the end.
        await card.EvaluateAsync("el => el.setSelectionRange(2, 2)");
        await Page.Keyboard.TypeAsync("9");
        await Expect(card).ToHaveValueAsync("1293 4567 8");
        Assert.Equal(3, await CaretAsync("#sel-card"));

        // A letter is taken out again, though the formatted value didn't change.
        await Page.Keyboard.TypeAsync("x");
        await Expect(card).ToHaveValueAsync("1293 4567 8");
        Assert.Equal(3, await CaretAsync("#sel-card"));
    }

    [Fact]
    public async Task Selections_are_read_as_the_browser_has_them()
    {
        await OpenPrimitivesAsync();
        // The emoji is two UTF-16 code units, as in a C# string.
        await Page.Locator("#sel-notes").FillAsync("a\U0001F600bc");
        await Page.Locator("#sel-notes").EvaluateAsync("el => el.setSelectionRange(3, 5)");

        await Page.Locator("#sel-read").ClickAsync();
        await Expect(Log).ToContainTextAsync("number=none notes=3-5 button=none");

        await Page.Locator("#sel-read-late").ClickAsync();
        await Expect(Log).ToContainTextAsync("late notes=3-5");

        await Page.Locator("#sel-set-notes").ClickAsync();
        await Page.Locator("#sel-read").ClickAsync();
        await Expect(Log).ToContainTextAsync("notes=2-5");
    }

    [Fact]
    public async Task Setting_a_selection_on_a_number_field_is_reported_and_the_page_goes_on()
    {
        AllowConsoleError("setSelectionRange() failed");
        await OpenPrimitivesAsync();

        await Page.Locator("#sel-set-number").ClickAsync();

        await Expect(Log).ToContainTextAsync("set number");
        await Expect(Page.Locator("#sel-number")).ToHaveValueAsync("42");
    }

    [Fact]
    public async Task An_app_that_uses_them_bundles_both_modules()
    {
        // The counterpart of PointerSelectionBundleTests.
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();

        Assert.Contains("eventPointerId", page, StringComparison.Ordinal);
        Assert.Contains("selectionEdge", page, StringComparison.Ordinal);
    }
}

/// <summary>An app that uses neither carries nothing of either module (Counter declares both).</summary>
public sealed class PointerSelectionBundleTests : PageTest
{
    public PointerSelectionBundleTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task An_app_that_uses_neither_has_neither_module()
    {
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();
        var interop = await (await Page.APIRequest.GetAsync("/browser/interop.json")).TextAsync();

        Assert.DoesNotContain("eventPointerId", page, StringComparison.Ordinal);
        Assert.DoesNotContain("selectionEdge", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.DoesNotContain(import.GetProperty("module").GetString(), new[] { "nwui.pointer", "nwui.selection" });
        }
    }
}
