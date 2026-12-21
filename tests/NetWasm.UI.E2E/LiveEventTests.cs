using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Handlers that act on the live event in a real browser (the Live event section of samples/Primitives, built in C#):
/// DomEvent.PreventDefault() from the handler, and members that read the event while it is being dispatched.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class LiveEventTests : PageTest
{
    public LiveEventTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private ILocator Log => Page.Locator("#live-log");

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#live-demo").WaitForAsync();
    }

    // Dispatches a cancelable drag event carrying one item of the given type on the element, and returns whether a
    // listener prevented its default action. The DataTransfer is built in the page: it can't cross from .NET.
    private Task<bool> DragAsync(string selector, string type, string data, string eventName) =>
        Page.Locator(selector).EvaluateAsync<bool>(
            """
            (el, [type, data, name]) => {
              const dt = new DataTransfer();
              dt.setData(type, data);
              return !el.dispatchEvent(new DragEvent(name, { bubbles: true, cancelable: true, dataTransfer: dt }));
            }
            """,
            new[] { type, data, eventName });

    [Fact]
    public async Task A_click_handler_that_prevents_the_default_keeps_a_checkbox_unchecked()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#live-check").ClickAsync();

        await Expect(Log).ToContainTextAsync("check prevented=True");
        await Expect(Page.Locator("#live-check")).Not.ToBeCheckedAsync();
    }

    [Fact]
    public async Task An_event_kept_past_its_handler_cannot_act_on_a_later_event()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#live-check").ClickAsync();
        await Expect(Log).ToContainTextAsync("check prevented=True");

        // The click on the button is a later dispatch: the kept checkbox event is stale there. The E2E apps are Debug
        // builds (the dev server), which throw for that mistake; a Release build returns false.
        await Page.Locator("#live-kept").ClickAsync();

        await Expect(Log).ToContainTextAsync("kept=threw");
    }

    [Fact]
    public async Task A_dragover_is_prevented_only_for_the_zones_own_type()
    {
        await OpenPrimitivesAsync();

        Assert.True(await DragAsync("#live-drop", "application/x-row", "row-7", "dragover"));
        await Expect(Log).ToContainTextAsync("dragover types=application/x-row prevented=True");

        Assert.False(await DragAsync("#live-drop", "text/plain", "hello", "dragover"));
        await Expect(Log).ToContainTextAsync("dragover types=text/plain prevented=False");
    }

    [Fact]
    public async Task A_drop_hands_its_text_to_the_handler()
    {
        await OpenPrimitivesAsync();

        Assert.True(await DragAsync("#live-drop", "text/plain", "row-7", "drop"));

        await Expect(Log).ToContainTextAsync("drop text=row-7 prevented=True");
    }

    // Copies text from a scratch field the test adds, then pastes into the demo's field with the keyboard: a real,
    // trusted paste in every engine (Firefox ignores clipboardData on a paste event built in script).
    private async Task PasteAsync(string text)
    {
        var modifier = OperatingSystem.IsMacOS() ? "Meta" : "Control";
        await Page.EvaluateAsync(
            """
            text => {
              let t = document.getElementById("copy-source");
              if (!t) { t = document.createElement("textarea"); t.id = "copy-source"; document.body.append(t); }
              t.value = text;
              t.focus();
              t.select();
            }
            """,
            text);
        await Page.Keyboard.PressAsync(modifier + "+KeyC");
        await Page.Locator("#live-paste").FocusAsync();
        await Page.Keyboard.PressAsync(modifier + "+KeyV");
    }

    [Fact]
    public async Task A_paste_is_read_and_prevented_only_when_the_handler_takes_it()
    {
        await OpenPrimitivesAsync();
        var field = Page.Locator("#live-paste");

        await PasteAsync("xyz");
        await Expect(Log).ToContainTextAsync("paste text=xyz first2=xy trusted=True prevented=True");
        await Expect(field).ToHaveValueAsync("");

        await PasteAsync("hello");
        await Expect(Log).ToContainTextAsync("paste text=hello first2=he trusted=True prevented=False");
        await Expect(field).ToHaveValueAsync("hello");
    }

    [Fact]
    public async Task A_scroll_handler_reads_the_targets_position_and_sizes()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#live-scroll").EvaluateAsync("e => { e.scrollTop = 100; }");

        await Expect(Log).ToContainTextAsync("scroll top=100 height=300 client=60");
    }

    [Fact]
    public async Task Enter_is_prevented_by_the_handler_while_Tab_keeps_moving_focus()
    {
        await OpenPrimitivesAsync();
        var field = Page.Locator("#live-key");
        await field.FocusAsync();

        await Page.Keyboard.PressAsync("Enter");
        await Expect(Log).ToContainTextAsync("key key=Enter code=Enter prevented=True");

        await Page.Keyboard.PressAsync("Tab");
        await Expect(Log).ToContainTextAsync("key key=Tab code=Tab prevented=False");
        await Expect(Page.Locator("#live-after")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Code_names_the_physical_key_next_to_the_character_it_types()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#live-key").FocusAsync();

        await Page.Keyboard.PressAsync("Shift+KeyA");

        await Expect(Log).ToContainTextAsync("key key=A code=KeyA prevented=False");
    }
}
