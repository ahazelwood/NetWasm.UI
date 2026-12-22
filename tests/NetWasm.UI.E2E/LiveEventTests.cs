using System.Text.Json;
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
        await Expect(Log).ToContainTextAsync("paste text=xyz first2=xy prevented=True");
        await Expect(field).ToHaveValueAsync("");

        await PasteAsync("hello");
        await Expect(Log).ToContainTextAsync("paste text=hello first2=he prevented=False");
        await Expect(field).ToHaveValueAsync("hello");
    }

    [Fact]
    public async Task Enter_is_prevented_by_the_handler_while_Tab_keeps_moving_focus()
    {
        await OpenPrimitivesAsync();
        var field = Page.Locator("#live-key");
        await field.FocusAsync();

        await Page.Keyboard.PressAsync("Enter");
        await Expect(Log).ToContainTextAsync("key key=Enter prevented=True");

        await Page.Keyboard.PressAsync("Tab");
        await Expect(Log).ToContainTextAsync("key key=Tab prevented=False");
        await Expect(Page.Locator("#live-after")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task A_handler_that_awaits_cannot_cancel_after_the_await()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#live-await").ClickAsync();

        // The E2E apps are Debug builds, which throw; a Release build returns false.
        await Expect(Log).ToContainTextAsync("await=threw");
    }

    [Fact]
    public async Task A_passive_listener_cannot_cancel_and_the_checkbox_still_toggles()
    {
        // Chromium reports the ignored call; that is the browser keeping the listener's promise.
        AllowConsoleError("passive event listener");
        await OpenPrimitivesAsync();

        await Page.Locator("#live-passive").ClickAsync();

        await Expect(Log).ToContainTextAsync("passive prevented=False");
        await Expect(Page.Locator("#live-passive")).ToBeCheckedAsync();
    }

    [Fact]
    public async Task An_event_queued_while_a_batch_is_applied_cannot_cancel_the_event_around_it()
    {
        await OpenPrimitivesAsync();

        // The click's handler moves focus; the focus event fires while that batch is applied, so it is queued and
        // handled within the click's dispatch. Its PreventDefault() must not reach the click, which still toggles.
        await Page.Locator("#live-queue").ClickAsync();

        await Expect(Log).ToContainTextAsync("queued prevented=False");
        await Expect(Page.Locator("#live-queue")).ToBeCheckedAsync();
        await Expect(Page.Locator("#live-queued-field")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Enter_is_not_prevented_while_an_input_method_composes_text()
    {
        await OpenPrimitivesAsync();

        // A keydown that is part of a composition: cancelling it would stop the input method from committing.
        var notPrevented = await Page.Locator("#live-key").EvaluateAsync<bool>(
            "el => el.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', isComposing: true, bubbles: true, cancelable: true }))");

        Assert.True(notPrevented);
        await Expect(Log).ToContainTextAsync("key key=Enter prevented=False");
    }

    [Fact]
    public async Task An_app_that_calls_a_member_bundles_the_events_module()
    {
        // The counterpart of LiveEventBundleTests: this sample calls the members, so the module is there.
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();

        Assert.Contains("eventPreventDefault", page, StringComparison.Ordinal);
    }
}

/// <summary>An app that never calls a live-event member carries none of the events module (Counter declares it).</summary>
public sealed class LiveEventBundleTests : PageTest
{
    public LiveEventBundleTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task An_app_that_never_calls_a_member_has_no_events_module()
    {
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();
        var interop = await (await Page.APIRequest.GetAsync("/browser/interop.json")).TextAsync();

        Assert.Contains("__nwuiEvent", page, StringComparison.Ordinal); // dom.mjs's part, the event being handled
        Assert.DoesNotContain("eventPreventDefault", page, StringComparison.Ordinal);
        Assert.DoesNotContain("clipboardData", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.NotEqual("nwui.events", import.GetProperty("module").GetString());
        }
    }
}
