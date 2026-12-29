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
        await Expect(Log).ToContainTextAsync("paste text=xyz first2=xy trusted=True prevented=True");
        await Expect(field).ToHaveValueAsync("");

        await PasteAsync("hello");
        await Expect(Log).ToContainTextAsync("paste text=hello first2=he trusted=True prevented=False");
        await Expect(field).ToHaveValueAsync("hello");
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
        await Expect(Log).ToContainTextAsync("key key=Enter code= prevented=False");
    }

    // An element's six scroll numbers as the browser has them, in the order the demo logs them.
    private const string ScrollNumbers =
        "s => [s.scrollLeft, s.scrollTop, s.scrollWidth, s.scrollHeight, s.clientWidth, s.clientHeight].join(' ')";

    [Fact]
    public async Task A_scroll_handler_reads_the_targets_position_and_gets_the_same_with_the_event()
    {
        await OpenPrimitivesAsync();
        var box = Page.Locator("#live-scroll");

        await box.EvaluateAsync("e => { e.scrollTo(30, 100); }");

        // Six different numbers, so two of them swapped can't pass; and none of them from the page.
        var expected = await box.EvaluateAsync<string>(ScrollNumbers);
        Assert.StartsWith("30 100 250 300 ", expected, StringComparison.Ordinal);
        await Expect(Log).ToContainTextAsync($"scroll {expected} same=True"); // whether it can be prevented differs: Firefox marks it cancelable
    }

    [Fact]
    public async Task A_wheel_from_a_child_has_the_childs_TargetScroll_and_the_boxs_Scroll()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#live-scroll").EvaluateAsync("e => { e.scrollTo(0, 100); }");

        await Page.Locator("#live-scroll-child").EvaluateAsync(
            "e => e.dispatchEvent(new WheelEvent('wheel', { bubbles: true, deltaX: 1.5, deltaY: -3, deltaMode: 1 }))");

        await Expect(Log).ToContainTextAsync("wheel 1.5,-3 mode=1 child top=0 box top=100");
    }

    [Fact]
    public async Task An_event_on_the_document_or_window_reads_the_pages_position()
    {
        await OpenPrimitivesAsync();

        // Read before each event: the line the first one logs makes the page taller.
        var expected = await Page.EvaluateAsync<string[]>(
            $$"""
            () => {
              const page = () => ({{ScrollNumbers}})(document.scrollingElement);
              window.scrollTo(0, 120);
              const first = page();
              document.dispatchEvent(new Event("live-page"));
              const second = page();
              window.dispatchEvent(new Event("live-page-window"));
              return [first, second];
            }
            """);

        Assert.StartsWith("0 120 ", expected[0], StringComparison.Ordinal);
        await Expect(Log).ToContainTextAsync("document " + expected[0]);
        await Expect(Log).ToContainTextAsync("window " + expected[1]);
    }

    [Fact]
    public async Task A_click_in_a_scrolled_page_reads_its_offset_and_page_coordinates()
    {
        await OpenPrimitivesAsync();
        var target = Page.Locator("#live-point");
        await target.EvaluateAsync(
            """
            e => {
              e.scrollIntoView({ block: "center" });
              e.addEventListener("click", c => { window.seenPoint = `${c.offsetX},${c.offsetY} page ${c.pageX},${c.pageY}`; });
            }
            """);

        await target.ClickAsync(new() { Position = new() { X = 12, Y = 7 } });

        // The browser's own numbers: they can be fractional, and differ between engines.
        var expected = await Page.EvaluateAsync<string>("() => window.seenPoint");
        await Expect(Log).ToContainTextAsync("point " + expected);
    }

    [Fact]
    public async Task Touch_handlers_read_every_finger_and_the_ones_that_changed()
    {
        await OpenPrimitivesAsync();

        // Desktop engines differ in whether page script can build a Touch, so the lists are set on a plain event.
        await Page.Locator("#live-touch").EvaluateAsync(
            """
            e => {
              const a = { identifier: 3, clientX: 1.5, clientY: 2, pageX: 11.5, pageY: 12 };
              const b = { identifier: 4, clientX: 5, clientY: 6, pageX: 15, pageY: 16.25 };
              const fire = (type, touches, changedTouches) =>
                e.dispatchEvent(Object.assign(new Event(type, { bubbles: true }), { touches, changedTouches }));
              fire("touchstart", [a, b], [b]);
              fire("touchend", [a], [b]);
            }
            """);

        await Expect(Log).ToContainTextAsync("touchstart all=3@1.5,2/11.5,12 4@5,6/15,16.25 changed=4@5,6/15,16.25");
        await Expect(Log).ToContainTextAsync("touchend all=3@1.5,2/11.5,12 changed=4@5,6/15,16.25");
    }

    [Fact]
    public async Task Code_names_the_physical_key_next_to_the_character_it_types()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#live-key").FocusAsync();

        await Page.Keyboard.PressAsync("Shift+KeyA");

        await Expect(Log).ToContainTextAsync("key key=A code=KeyA prevented=False");
    }

    [Fact]
    public async Task A_code_that_is_not_text_reads_as_empty()
    {
        await OpenPrimitivesAsync();

        // What page script or a browser extension may dispatch: .NET takes only a string.
        await Page.Locator("#live-key").EvaluateAsync(
            "el => el.dispatchEvent(Object.assign(new Event('keydown', { bubbles: true }), { key: 'q', code: 7 }))");

        await Expect(Log).ToContainTextAsync("key key=q code= prevented=False");
    }

    [Fact]
    public async Task A_scripted_paste_is_not_trusted()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#live-paste").EvaluateAsync(
            "el => el.dispatchEvent(new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: new DataTransfer() }))");

        await Expect(Log).ToContainTextAsync("trusted=False");
    }

    [Fact]
    public async Task A_key_list_leaves_out_the_keys_of_a_composition()
    {
        await OpenPrimitivesAsync();

        // The Enter that commits the text: with isComposing, and with only the key code 229 as in Safari.
        await Page.Locator("#live-keys").EvaluateAsync(
            """
            el => {
              for (const init of [{ isComposing: true }, { keyCode: 229 }])
                el.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true, ...init }));
            }
            """);
        await Page.Locator("#live-keys").PressAsync("a");
        await Page.Locator("#live-keys").PressAsync("Enter");

        // The last key arrived, and it is the only one.
        await Expect(Log).ToHaveTextAsync("keys Enter");
    }

    [Fact]
    public async Task An_app_that_calls_a_member_bundles_the_events_module()
    {
        // The counterpart of LiveEventBundleTests: this sample calls the members, so the module is there.
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();

        Assert.Contains("eventPreventDefault", page, StringComparison.Ordinal);
        Assert.Contains("eventNumbers", page, StringComparison.Ordinal);
        Assert.Contains("eventComposes", page, StringComparison.Ordinal);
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
        Assert.DoesNotContain("eventNumbers", page, StringComparison.Ordinal);
        Assert.DoesNotContain("eventComposes", page, StringComparison.Ordinal);
        Assert.DoesNotContain("changedTouches", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.DoesNotContain(import.GetProperty("module").GetString(), new[] { "nwui.events", "nwui.eventdata" });
        }
    }
}
