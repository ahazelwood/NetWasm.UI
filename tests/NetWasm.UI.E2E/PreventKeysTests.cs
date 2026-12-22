using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// ListenerFlags.PreventDefaultKeys in a real browser (issue #78): the keys a component handles don't scroll the page,
/// and Tab, typing and the other keys keep their default actions.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class PreventKeysTests : PageTest
{
    // Dispatches a cancelable keydown on the element and returns whether a listener prevented its default action.
    private const string Prevented = """
        (el, init) => {
          const e = new KeyboardEvent("keydown", { bubbles: true, cancelable: true, ...init });
          if (init.keyCode) Object.defineProperty(e, "keyCode", { value: init.keyCode });
          return !el.dispatchEvent(e);
        }
        """;

    public PreventKeysTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();

        // Room to scroll either way, without smooth scrolling.
        await Page.EvaluateAsync("() => { document.body.style.paddingBottom = '4000px'; document.documentElement.style.scrollBehavior = 'auto'; }");
    }

    private static Task<bool> PreventedAsync(ILocator element, object init) => element.EvaluateAsync<bool>(Prevented, init);

    // Puts the element in the middle of the viewport, focuses it without scrolling, and returns the scroll position
    // once it has settled (a browser may round a fractional position a frame later).
    private async Task<double> FocusInMiddleAsync(ILocator element)
    {
        await element.EvaluateAsync("e => { e.scrollIntoView({ block: 'center' }); e.focus({ preventScroll: true }); }");
        await Expect(element).ToBeFocusedAsync();
        var y = await ScrollYAsync();
        for (var i = 0; i < 10; i++)
        {
            await Page.WaitForTimeoutAsync(50);
            var now = await ScrollYAsync();
            if (now == y)
            {
                break;
            }

            y = now;
        }

        return y;
    }

    private Task<double> ScrollYAsync() => Page.EvaluateAsync<double>("() => window.scrollY");

    // Waits for the page to scroll away from `from` (a browser may scroll a frame or two after the key). A key scrolls
    // by tens of pixels; a pixel or two is rounding.
    private async Task<bool> ScrollsAwayAsync(double from)
    {
        for (var i = 0; i < 40; i++)
        {
            if (Math.Abs(await ScrollYAsync() - from) > 10)
            {
                return true;
            }

            await Page.WaitForTimeoutAsync(50);
        }

        return false;
    }

    [Fact]
    public async Task Tabs_prevent_their_arrow_keys_home_and_end_and_nothing_else()
    {
        await OpenPrimitivesAsync();
        var tab = Page.Locator("#tabs-demo [role=tab]").Nth(0);

        foreach (var key in new[] { "ArrowLeft", "ArrowRight", "Home", "End" })
        {
            Assert.True(await PreventedAsync(tab, new { key }), key);
        }

        // Held down, every repeat is prevented; with Shift too, since the tabs still move.
        Assert.True(await PreventedAsync(tab, new { key = "ArrowRight", repeat = true }));
        Assert.True(await PreventedAsync(tab, new { key = "ArrowRight", shiftKey = true }));

        // Keys the horizontal tabs don't handle, and shortcuts with Ctrl, Alt or Meta, keep their default actions.
        foreach (var key in new[] { "ArrowUp", "ArrowDown", "Tab", " ", "PageDown", "a", "Enter" })
        {
            Assert.False(await PreventedAsync(tab, new { key }), key);
        }

        Assert.False(await PreventedAsync(tab, new { key = "ArrowLeft", altKey = true }));
        Assert.False(await PreventedAsync(tab, new { key = "Home", ctrlKey = true }));
        Assert.False(await PreventedAsync(tab, new { key = "End", metaKey = true }));
        Assert.False(await PreventedAsync(tab, new { key = "Tab", shiftKey = true }));
    }

    [Fact]
    public async Task A_letter_with_a_modifier_matches_with_or_without_shift()
    {
        // The sample's command menu shortcut: OnDocument with the key list "Ctrl+K Meta+K". KeyboardEvent.key is "k" for
        // Ctrl+K and "K" with Shift (or Caps Lock), and the list matches both.
        await OpenPrimitivesAsync();
        var body = Page.Locator("body");

        Assert.True(await PreventedAsync(body, new { key = "k", ctrlKey = true }));
        Assert.True(await PreventedAsync(body, new { key = "K", ctrlKey = true, shiftKey = true }));
        Assert.True(await PreventedAsync(body, new { key = "k", metaKey = true }));
        Assert.True(await PreventedAsync(body, new { key = "K", metaKey = true, shiftKey = true }));
        Assert.True(await PreventedAsync(body, new { key = "K", ctrlKey = true }));

        // Typing k, other letters and other modifiers keep their default actions.
        Assert.False(await PreventedAsync(body, new { key = "k" }));
        Assert.False(await PreventedAsync(body, new { key = "K", shiftKey = true }));
        Assert.False(await PreventedAsync(body, new { key = "j", ctrlKey = true }));
        Assert.False(await PreventedAsync(body, new { key = "k", ctrlKey = true, altKey = true }));
        Assert.False(await PreventedAsync(body, new { key = "k", ctrlKey = true, metaKey = true }));

        // The handler still got the keys (the synthetic Ctrl+K opened the menu), and a real Ctrl+Shift+K opens it again.
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Command menu", Exact = true });
        await Expect(dialog).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await body.ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await Page.Keyboard.PressAsync("Control+Shift+K");
        await Expect(dialog).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_key_pressed_while_an_input_method_composes_is_never_prevented()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#single-accordion button[aria-expanded]").Nth(0);

        Assert.True(await PreventedAsync(trigger, new { key = "ArrowDown" }));
        Assert.False(await PreventedAsync(trigger, new { key = "ArrowDown", isComposing = true }));
        Assert.False(await PreventedAsync(trigger, new { key = "ArrowDown", keyCode = 229 }));

        var combobox = Page.GetByRole(AriaRole.Combobox, new() { Name = "Language", Exact = true });
        Assert.True(await PreventedAsync(combobox, new { key = "ArrowDown" }));
        Assert.False(await PreventedAsync(combobox, new { key = "ArrowDown", isComposing = true }));
    }

    [Fact]
    public async Task Accordion_arrow_keys_move_focus_without_scrolling_the_page()
    {
        await OpenPrimitivesAsync();
        var triggers = Page.Locator("#single-accordion button[aria-expanded]");

        // What the browser decided for each real key press, after every listener ran.
        await Page.EvaluateAsync("() => { window.__keys = []; addEventListener('keydown', e => __keys.push(e.key + ':' + e.defaultPrevented + (e.repeat ? ':repeat' : ''))); }");
        var y = await FocusInMiddleAsync(triggers.Nth(0));

        // Home on the first trigger keeps the focus where it is, so any scrolling would be the key's own.
        await Page.Keyboard.PressAsync("Home");
        await Expect(triggers.Nth(0)).ToBeFocusedAsync();
        Assert.False(await ScrollsAwayAsync(y), "Home scrolled the page");

        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(triggers.Nth(2)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("End");
        await Page.Keyboard.PressAsync("Home");
        await Expect(triggers.Nth(0)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("ArrowUp");

        // Tab still leaves the accordion's trigger.
        await Page.Keyboard.PressAsync("Tab");
        Assert.False(await triggers.Nth(2).EvaluateAsync<bool>("e => e === document.activeElement"));

        Assert.Equal(
            ["Home:true", "ArrowDown:true", "End:true", "Home:true", "ArrowUp:true", "Tab:false"],
            await Page.EvaluateAsync<string[]>("() => __keys"));
    }

    [Fact]
    public async Task Keys_the_tabs_dont_handle_still_scroll_the_page_and_tab_moves_on()
    {
        await OpenPrimitivesAsync();
        var tabs = Page.Locator("#tabs-demo [role=tab]");
        var y = await FocusInMiddleAsync(tabs.Nth(0));

        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(tabs.Nth(1)).ToBeFocusedAsync();
        Assert.False(await ScrollsAwayAsync(y), "a handled key scrolled the page");

        // Horizontal tabs leave ArrowDown to the browser.
        await Page.Keyboard.PressAsync("ArrowDown");
        Assert.True(await ScrollsAwayAsync(y), "ArrowDown should still scroll the page");

        // Tab goes from the selected tab to its panel.
        await Page.Keyboard.PressAsync("Tab");
        await Expect(Page.Locator("#tabs-demo [role=tabpanel]:visible")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Menu_and_select_triggers_open_on_the_arrows_without_scrolling()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#country-trigger");
        Assert.True(await PreventedAsync(trigger, new { key = "ArrowUp" }));
        Assert.False(await PreventedAsync(trigger, new { key = "Tab" }));
        Assert.False(await PreventedAsync(trigger, new { key = "Home" }));

        var menuTrigger = Page.Locator(".menu-trigger");
        Assert.False(await PreventedAsync(menuTrigger, new { key = "Enter" }));
        Assert.False(await PreventedAsync(menuTrigger, new { key = "ArrowDown", altKey = true }));

        var y = await FocusInMiddleAsync(menuTrigger);
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();
        Assert.False(await ScrollsAwayAsync(y), "a handled key scrolled the page");
    }

    [Fact]
    public async Task Combobox_prevents_only_the_arrows_so_typing_and_caret_keys_work()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Language", Exact = true });
        await input.FocusAsync();
        Assert.True(await PreventedAsync(input, new { key = "ArrowUp" }));
        Assert.True(await PreventedAsync(input, new { key = "ArrowUp", altKey = true }));
        Assert.True(await PreventedAsync(input, new { key = "ArrowDown", altKey = true }));
        await Page.Keyboard.PressAsync("Escape");

        // Ctrl+ArrowDown is left alone (the handler ignores it too), and so are the caret, edit and form keys.
        Assert.False(await PreventedAsync(input, new { key = "ArrowDown", ctrlKey = true }));
        foreach (var key in new[] { "Home", "End", "Enter", "Backspace", "r", "Tab" })
        {
            Assert.False(await PreventedAsync(input, new { key }), key);
        }

        await input.FillAsync("");
        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("rust");
        await Expect(input).ToHaveValueAsync("rust");

        // Home still moves the caret, as the list is closed after Escape.
        await Page.Keyboard.PressAsync("Escape");
        await Page.Keyboard.PressAsync("Home");
        Assert.Equal(0, await input.EvaluateAsync<int>("e => e.selectionStart"));
        await Page.Keyboard.PressAsync("End");
        Assert.Equal(4, await input.EvaluateAsync<int>("e => e.selectionStart"));
    }

    [Fact]
    public async Task Command_input_prevents_its_list_keys_and_types_as_usual()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Commands", Exact = true });
        foreach (var key in new[] { "ArrowDown", "ArrowUp", "Home", "End", "PageUp", "PageDown", "Enter" })
        {
            Assert.True(await PreventedAsync(input, new { key }), key);
        }

        Assert.False(await PreventedAsync(input, new { key = "Home", ctrlKey = true }));
        Assert.False(await PreventedAsync(input, new { key = "Enter", isComposing = true }));

        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("cal");
        await Expect(input).ToHaveValueAsync("cal");
    }

    [Fact]
    public async Task Dom_mjs_splits_key_lists_on_ascii_separators_and_skips_unknown_modifiers()
    {
        // .NET rejects these lists, so only raw ops reach dom.mjs with them: a second host of the repo's dom.mjs, on a
        // detached root, gets one keydown listener per list and reports which keys it prevents.
        await OpenPrimitivesAsync();
        var script = await File.ReadAllTextAsync(Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "dom.mjs"));
        await Page.AddScriptTagAsync(new() { Content = script + "\nglobalThis.__nwuiKeysHost = createDomHost;", Type = "module" });
        await Page.WaitForFunctionAsync("() => typeof globalThis.__nwuiKeysHost === 'function'");

        var lists = new[] { "Bogus\u0085Ctrl+x", "Ctrl+x\uFEFFy", "Bogus+x Ctrl+y", "toString+x\tAlt+z" };
        var prevented = await Page.EvaluateAsync<string[]>("""
            lists => {
              // Ops of src/NetWasm.UI/Dom/Op.cs: CreateElement 1 (id, tag), AppendChild 9 (parent, child), AddListener 13
              // (id, event, handler, flags, then the key list for PreventDefaultKeys, 64), Mount 15 (id, selector; an
              // empty selector mounts into the host's root).
              const bytes = [];
              const i32 = v => bytes.push(v & 255, (v >> 8) & 255, (v >> 16) & 255, (v >> 24) & 255);
              const str = s => { const b = new TextEncoder().encode(s); i32(b.length); bytes.push(...b); };
              bytes.push(1); i32(1); str("div");
              lists.forEach((keys, i) => {
                const id = i + 2;
                bytes.push(1); i32(id); str("div");
                bytes.push(9); i32(1); i32(id);
                bytes.push(13); i32(id); str("keydown"); i32(100 + id); bytes.push(64); str(keys);
              });
              bytes.push(15); i32(1); str("");
              const root = document.createElement("div");
              globalThis.__nwuiKeysHost({ root }).applyBatch(new Uint8Array(bytes));
              const presses = [["x"], ["x", "ctrlKey"], ["y"], ["y", "ctrlKey"], ["z", "altKey"], ["x\uFEFFy", "ctrlKey"]];
              return [...root.firstChild.children].map(el => presses.filter(([key, mod]) => {
                const e = new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true, ...(mod ? { [mod]: true } : {}) });
                return !el.dispatchEvent(e);
              }).map(([key, mod]) => (mod ? mod.replace("Key", "+") : "") + key).join(" "));
            }
            """, lists);

        // An unknown modifier ("Bogus\u0085Ctrl" is one token) skips its key instead of preventing the bare x.
        Assert.Equal("", prevented[0]);
        // U+FEFF doesn't separate keys: the token's key is "x\uFEFFy", and neither x nor y is prevented.
        Assert.Equal("ctrl+x\uFEFFy", prevented[1]);
        // The known keys of a list still work next to a skipped one.
        Assert.Equal("ctrl+y", prevented[2]);
        Assert.Equal("alt+z", prevented[3]);
    }
}
