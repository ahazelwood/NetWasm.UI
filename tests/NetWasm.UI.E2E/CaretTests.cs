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
    public async Task The_direction_is_read_and_set()
    {
        await OpenPrimitivesAsync();
        var notes = Page.Locator("#sel-notes");
        await notes.FillAsync("abcdef");
        await notes.EvaluateAsync("el => el.setSelectionRange(1, 3, 'backward')");
        await Page.Locator("#sel-read").ClickAsync();
        await Expect(Log).ToContainTextAsync("notes=1-3<");

        await Page.Locator("#sel-turn").ClickAsync();

        Assert.Equal("1 3 forward", await notes.EvaluateAsync<string>("el => [el.selectionStart, el.selectionEnd, el.selectionDirection].join(' ')"));
        await Page.Locator("#sel-turn").ClickAsync();
        Assert.Equal("backward", await notes.EvaluateAsync<string>("el => el.selectionDirection"));
    }

    // Not with the mouse: pressing a button can change the page's selection.
    private async Task<string> ReadTextSelectionAsync()
    {
        await Page.Locator("#sel-text-read").DispatchEventAsync("click");
        // From the last entry on: a selection across blocks has line breaks of its own.
        var log = (await Log.TextContentAsync())!;
        return log[log.LastIndexOf("quote=", StringComparison.Ordinal)..].TrimEnd();
    }

    // Selects in the page: from an offset in the text of one element to an offset in the text of another.
    private Task SelectAsync(string from, int start, string to, int end) => Page.EvaluateAsync(
        """
        ([from, start, to, end]) => {
          const text = selector => document.createTreeWalker(document.querySelector(selector), NodeFilter.SHOW_TEXT).nextNode();
          getSelection().setBaseAndExtent(text(from), start, text(to), end);
        }
        """, new object[] { from, start, to, end });

    [Fact]
    public async Task The_pages_text_selection_is_read_across_and_beyond_an_element()
    {
        await OpenPrimitivesAsync();
        await Page.EvaluateAsync("() => getSelection().removeAllRanges()");
        Assert.Equal("quote=none next=none editor=none text=[]", await ReadTextSelectionAsync());

        // "Select any part of this.": from inside the first text into the <b>, then the other way round.
        await SelectAsync("#sel-quote", 2, "#sel-quote b", 3);
        Assert.Equal("quote=2-10 next=none editor=none text=[lect any]", await ReadTextSelectionAsync());
        await SelectAsync("#sel-quote b", 3, "#sel-quote", 2);
        Assert.Equal("quote=2-10< next=none editor=none text=[lect any]", await ReadTextSelectionAsync());

        // It starts in the quote and ends in the next paragraph: each gives its own part. Not in the editor: WebKit cuts a
        // selection from outside an editable element off before it.
        await SelectAsync("#sel-quote b", 4, "#sel-next", 4);
        Assert.StartsWith("quote=11-24 next=0-4 editor=none text=[part of this.", await ReadTextSelectionAsync(), StringComparison.Ordinal);

        // Up to the very start of the element after the quote, as a triple click does in some browsers.
        await Page.EvaluateAsync("() => getSelection().setBaseAndExtent(document.querySelector('#sel-quote'), 0, document.querySelector('#sel-quote').nextElementSibling, 0)");
        Assert.StartsWith("quote=0-24 ", await ReadTextSelectionAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_is_selected_and_the_caret_of_an_editor_is_moved()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#sel-text-set").DispatchEventAsync("click");
        Assert.Equal("ct any", await Page.EvaluateAsync<string>("() => getSelection().toString()"));
        Assert.StartsWith("quote=4-10< ", await ReadTextSelectionAsync(), StringComparison.Ordinal);

        await Page.Locator("#sel-editor-end").DispatchEventAsync("click");
        await Page.Keyboard.TypeAsync("!");
        await Expect(Page.Locator("#sel-editor")).ToHaveTextAsync("edit me!");
        Assert.StartsWith("quote=none next=none editor=8-8 ", await ReadTextSelectionAsync(), StringComparison.Ordinal);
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

        Assert.Contains("readSelection", page, StringComparison.Ordinal);
        Assert.Contains("readTextSelection", page, StringComparison.Ordinal);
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

        Assert.DoesNotContain("readSelection", page, StringComparison.Ordinal);
        Assert.DoesNotContain("readTextSelection", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.DoesNotContain(import.GetProperty("module").GetString(), new[] { "nwui.selection", "nwui.textselection" });
        }
    }
}
