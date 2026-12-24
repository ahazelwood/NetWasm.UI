using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Reading and setting the caret in a real browser (the Caret and selection section of samples/Primitives, built in C#).</summary>
[Collection(AppCollection.Name)]
public sealed class CaretTests : PageTest
{
    public CaretTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private ILocator Log => Page.Locator("#caret-log");

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#caret-demo").WaitForAsync();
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
        await Expect(Log).ToContainTextAsync("number=none notes=3-5 span=none");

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
    public async Task An_app_that_reads_a_selection_bundles_the_module()
    {
        // The counterpart of CaretBundleTests.
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();

        Assert.Contains("selectionEdge", page, StringComparison.Ordinal);
    }
}

/// <summary>An app that reads no selection carries nothing of the module (Counter declares it).</summary>
public sealed class CaretBundleTests : PageTest
{
    public CaretBundleTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task An_app_that_reads_no_selection_does_not_have_the_module()
    {
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();
        var interop = await (await Page.APIRequest.GetAsync("/browser/interop.json")).TextAsync();

        Assert.DoesNotContain("selectionEdge", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.NotEqual("nwui.selection", import.GetProperty("module").GetString());
        }
    }
}
