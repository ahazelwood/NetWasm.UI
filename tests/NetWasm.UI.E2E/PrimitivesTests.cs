using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Element calls, document listeners, DOM reads, popovers and generic components in a real browser.</summary>
[Collection(AppCollection.Name)]
public sealed class PrimitivesTests : PageTest
{
    public PrimitivesTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
    }

    [Fact]
    public async Task Rows_and_blocks_inside_svg_are_drawn_as_svg_elements()
    {
        await OpenPrimitivesAsync();
        const string Namespaces = "sel => [...document.querySelectorAll(sel)].map(e => e.namespaceURI)";
        const string Svg = "http://www.w3.org/2000/svg";

        Assert.Equal([Svg, Svg, Svg], await Page.EvaluateAsync<string[]>(Namespaces, "#chart rect.bar"));
        Assert.True(await Page.Locator("#chart rect.bar").First.EvaluateAsync<bool>("e => e.getBBox().height > 0"));
        Assert.Equal(["http://www.w3.org/1999/xhtml"], await Page.EvaluateAsync<string[]>(Namespaces, "#chart-note"));

        await Page.ClickAsync("#add-bar");
        await Page.ClickAsync("#toggle-average");
        await Expect(Page.Locator("#chart rect.bar")).ToHaveCountAsync(4);
        await Expect(Page.Locator("#chart-note")).ToHaveTextAsync("4 bars");
        Assert.Equal([Svg, Svg, Svg, Svg], await Page.EvaluateAsync<string[]>(Namespaces, "#chart rect.bar"));
        Assert.Equal([Svg], await Page.EvaluateAsync<string[]>(Namespaces, "#average"));
        Assert.True(await Page.Locator("#average").EvaluateAsync<bool>("e => e.getBBox().width > 0"));

        // A row's handler and its bound class work on SVG elements.
        await Page.Locator("#chart rect.bar").Nth(2).DispatchEventAsync("click");
        await Expect(Page.Locator("#selected-bar")).ToHaveTextAsync("bar 3");
        await Expect(Page.Locator("#chart rect.selected")).ToHaveCountAsync(1);
        Assert.Equal("bar selected", await Page.Locator("#chart rect.bar").Nth(2).GetAttributeAsync("class"));
    }

    [Fact]
    public async Task Library_stylesheet_asset_is_linked_before_the_app_styles_and_applied()
    {
        await OpenPrimitivesAsync();
        var order = await Page.EvaluateAsync<string[]>(
            "() => [...document.head.querySelectorAll('link[rel=stylesheet], style')].map(e => e.tagName === 'LINK' ? e.getAttribute('href') : 'style')");
        Assert.Equal(["/_content/Primitives.Theme/theme.css", "style"], order);

        await Page.ClickAsync("#popover-trigger");
        var shadow = await Page.Locator("[data-panel=details]").EvaluateAsync<string>("e => getComputedStyle(e).boxShadow");
        Assert.NotEqual("none", shadow);
    }

    [Fact]
    public async Task Capture_listener_runs_before_a_target_that_stops_propagation()
    {
        await OpenPrimitivesAsync();
        await Page.ClickAsync("#capture-inner");
        await Expect(Page.Locator("#capture-log")).ToHaveTextAsync("outer inner");
    }

    [Fact]
    public async Task Dialog_opens_modally_and_closes_on_escape()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#open-dialog");
        var dialog = Page.Locator("#profile-dialog dialog");
        await Expect(dialog).Not.ToBeVisibleAsync();

        await trigger.ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        Assert.True(await dialog.EvaluateAsync<bool>("d => d.open && d.matches(':modal')"));
        await Expect(Page.Locator("#dialog-state")).ToHaveTextAsync("open");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(dialog).ToHaveAccessibleNameAsync("Edit profile");
        await Expect(Page.Locator("#dialog-name")).ToBeFocusedAsync();
        Assert.Equal("hidden", await Page.EvaluateAsync<string>("() => getComputedStyle(document.documentElement).overflow"));

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#dialog-state")).ToHaveTextAsync("closed");
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");

        await trigger.ClickAsync();
        await dialog.Locator(".dialog-close").ClickAsync();
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#dialog-state")).ToHaveTextAsync("closed");
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(Page.Locator("#dialog-log")).ToHaveTextAsync("open close open close");
    }

    // The browser sends "close" in a later task than close(), so clicking both in one task reopens the dialog before the
    // event of the first close arrives. The timeout runs after that event, when the library has handled it.
    [Theory]
    [InlineData("#profile-dialog dialog", "#open-dialog", "#profile-dialog .dialog-close", "#open-dialog")]
    [InlineData("#profile-dialog dialog", "#open-dialog", "#profile-dialog .dialog-close", "#open-dialog-from-code")]
    [InlineData("dialog[role=alertdialog]", "#open-alert", "#alert-cancel", "#open-alert")]
    [InlineData("dialog.ui-command-dialog", "#open-command-dialog", "dialog.ui-command-dialog [role=option]", "#open-command-dialog")]
    public async Task Dialog_reopened_before_the_close_event_arrives_stays_open(string selector, string open, string close, string reopen)
    {
        await OpenPrimitivesAsync();
        var dialog = Page.Locator(selector);
        await Page.ClickAsync(open);
        await Expect(dialog).ToBeVisibleAsync();

        var log = await Page.EvaluateAsync<string[]>(
            """
            async ([selector, close, reopen]) => {
              const dialog = document.querySelector(selector), log = [];
              const closed = new Promise(done => dialog.addEventListener('close', done, { once: true }));
              document.querySelector(close).click();
              log.push(dialog.open ? 'open' : 'closed');
              document.querySelector(reopen).click();
              log.push(dialog.open ? 'open' : 'closed');
              await closed;
              await new Promise(done => setTimeout(done, 50));
              log.push(dialog.open ? 'open' : 'closed');
              return log;
            }
            """,
            new[] { selector, close, reopen });
        Assert.Equal(["closed", "open", "open"], log);
        await Expect(dialog).ToHaveAttributeAsync("data-state", "open");

        // The next close is the user's, and the dialog follows it.
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(dialog).ToHaveAttributeAsync("data-state", "closed");
    }

    [Fact]
    public async Task Dialog_follows_a_close_the_browser_made_each_time()
    {
        await OpenPrimitivesAsync();
        var dialog = Page.Locator("#profile-dialog dialog");
        var state = Page.Locator("#dialog-state");
        for (var i = 0; i < 2; i++)
        {
            await Page.ClickAsync("#open-dialog");
            await Expect(dialog).ToBeVisibleAsync();
            await dialog.EvaluateAsync(
                "d => { const form = d.appendChild(document.createElement('form')); form.method = 'dialog'; form.requestSubmit(); form.remove(); }");
            await Expect(dialog).ToBeHiddenAsync();
            await Expect(state).ToHaveTextAsync("closed");
            await Expect(Page.Locator("#open-dialog")).ToBeFocusedAsync();
        }

        // Opened by a script, not by a user action: Chrome closes it on a repeated Escape even when cancel is prevented.
        for (var i = 0; i < 2; i++)
        {
            await Page.EvaluateAsync("() => document.querySelector('#open-dialog').click()");
            await Expect(dialog).ToBeVisibleAsync();
            await Page.Keyboard.PressAsync("Escape");
            await Expect(dialog).ToBeHiddenAsync();
            await Expect(state).ToHaveTextAsync("closed");
        }

        await Expect(Page.Locator("#dialog-log")).ToHaveTextAsync("open close open close open close open close");
    }

    [Fact]
    public async Task Dialog_closes_on_a_backdrop_click_but_not_a_click_inside()
    {
        await OpenPrimitivesAsync();
        var dialog = Page.Locator("#profile-dialog dialog");
        await Page.ClickAsync("#open-dialog");
        await Expect(dialog).ToBeVisibleAsync();

        await dialog.ClickAsync(new() { Position = new() { X = 4, Y = 4 } });
        await Expect(dialog).ToBeVisibleAsync();

        await Page.Mouse.ClickAsync(5, 5);
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#dialog-state")).ToHaveTextAsync("closed");

        // Opening from code shows it modally, and doesn't report a user change.
        await Page.ClickAsync("#open-dialog-from-code");
        await Expect(dialog).ToBeVisibleAsync();
        Assert.True(await dialog.EvaluateAsync<bool>("d => d.matches(':modal')"));
        await Expect(Page.Locator("#dialog-log")).ToHaveTextAsync("open close");
    }

    [Fact]
    public async Task AlertDialog_focuses_cancel_ignores_the_backdrop_and_closes_on_action()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#open-alert");
        var dialog = Page.Locator("dialog[role=alertdialog]");

        await trigger.ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog).ToHaveAccessibleNameAsync("Delete the file?");
        await Expect(dialog).ToHaveAccessibleDescriptionAsync("This cannot be undone.");
        await Expect(Page.Locator("#alert-cancel")).ToBeFocusedAsync();

        await Page.Mouse.ClickAsync(5, 5);
        await Expect(dialog).ToBeVisibleAsync();

        await Page.ClickAsync("#alert-cancel");
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#alert-log")).ToHaveTextAsync("");
        await Expect(trigger).ToBeFocusedAsync();

        await trigger.ClickAsync();
        await Page.ClickAsync("#alert-action");
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#alert-log")).ToHaveTextAsync("deleted");
    }

    [Fact]
    public async Task Popover_opens_in_the_top_layer_next_to_its_trigger_and_light_dismisses()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#popover-trigger");
        var panel = Page.Locator("[data-panel=details]");
        await Expect(panel).ToBeHiddenAsync();
        Assert.Equal(await panel.GetAttributeAsync("id"), await trigger.GetAttributeAsync("popovertarget"));

        await trigger.ClickAsync();
        await Expect(panel).ToBeVisibleAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(panel).ToHaveAttributeAsync("data-state", "open");
        await Expect(panel).ToHaveAttributeAsync("data-side", "bottom");
        await Expect(Page.Locator("#popover-state")).ToHaveTextAsync("open");
        Assert.True(await panel.EvaluateAsync<bool>("p => p.matches(':popover-open')"));
        await Expect(Page.Locator("#popover-inner")).ToBeFocusedAsync();
        var box = await trigger.BoundingBoxAsync();
        var panelBox = await panel.BoundingBoxAsync();
        Assert.True(panelBox!.Y >= box!.Y + box.Height, "the panel is placed below the trigger");

        await Page.ClickAsync("#popover-inner");
        await Expect(panel).ToBeVisibleAsync();

        await Page.ClickAsync("h1");
        await Expect(panel).ToBeHiddenAsync();
        await Expect(Page.Locator("#popover-state")).ToHaveTextAsync("closed");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");

        await trigger.ClickAsync();
        await Expect(panel).ToBeVisibleAsync();
        await trigger.ClickAsync();
        await Expect(panel).ToBeHiddenAsync();
        await Expect(Page.Locator("#popover-state")).ToHaveTextAsync("closed");

        await trigger.ClickAsync();
        await Page.ClickAsync("#popover-inner");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(panel).ToBeHiddenAsync();
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(Page.Locator("#popover-state")).ToHaveTextAsync("closed");

        await trigger.ClickAsync();
        await Page.ClickAsync("#popover-close");
        await Expect(panel).ToBeHiddenAsync();
        await Expect(trigger).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Popover_is_placed_before_it_is_painted()
    {
        await OpenPrimitivesAsync();

        // Shown, measured and moved in the same task as the click: no frame paints it at the top-left corner.
        var result = await Page.EvaluateAsync<string>("""
            () => {
                const t = document.querySelector('#popover-trigger');
                const p = document.querySelector('[data-panel=details]');
                t.click();
                const open = p.matches(':popover-open');
                const below = p.getBoundingClientRect().top >= t.getBoundingClientRect().bottom;
                return open + ' ' + below + ' ' + p.style.top;
            }
            """);
        Assert.StartsWith("true true ", result);
        Assert.NotEqual("true true 0px", result);
    }

    [Fact]
    public async Task Popover_flips_to_the_top_near_the_bottom_edge_and_follows_scrolling()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#flip-trigger");
        var panel = Page.Locator("[data-panel=flip]");

        // Room to scroll, then the trigger 60px above the bottom of the window: too little room below the panel.
        await Page.EvaluateAsync("() => document.body.style.paddingBottom = '100vh'");
        await trigger.EvaluateAsync("t => window.scrollBy(0, t.getBoundingClientRect().bottom - innerHeight + 60)");
        await trigger.ClickAsync();
        await Expect(panel).ToBeVisibleAsync();
        await Expect(panel).ToHaveAttributeAsync("data-side", "top");
        var box = await trigger.BoundingBoxAsync();
        var panelBox = await panel.BoundingBoxAsync();
        Assert.True(panelBox!.Y + panelBox.Height <= box!.Y + 0.5, "the panel flipped above the trigger");

        // Scrolling up moves the trigger 30px down the window; the panel moves with it.
        await Page.EvaluateAsync("() => window.scrollBy(0, -30)");
        for (var i = 0; i < 50 && Math.Abs((await panel.BoundingBoxAsync())!.Y - panelBox.Y) < 1; i++)
        {
            await Task.Delay(100);
        }

        var moved = await trigger.BoundingBoxAsync();
        var movedPanel = await panel.BoundingBoxAsync();
        Assert.True(Math.Abs(moved!.Y - box.Y - 30) <= 1, "the trigger moved down");
        Assert.True(Math.Abs(movedPanel!.Y - panelBox.Y - 30) <= 1, "the panel followed the trigger");
        Assert.True(Math.Abs(movedPanel.X - moved.X) <= 1, "the panel stays aligned to the trigger's start");
        await Expect(panel).ToHaveAttributeAsync("data-side", "top");
    }

    [Fact]
    public async Task Nested_popovers_stay_open_together_and_close_from_the_inside_out()
    {
        await OpenPrimitivesAsync();
        var parent = Page.Locator("[data-panel=details]");
        var child = Page.Locator("[data-panel=nested]");

        await Page.ClickAsync("#popover-trigger");
        await Page.ClickAsync("#nested-trigger");
        await Expect(child).ToBeVisibleAsync();
        await Expect(parent).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-inner")).ToBeFocusedAsync();
        await Expect(child).ToHaveAttributeAsync("data-side", "right");

        // A click in the child is not a click outside the parent.
        await Page.ClickAsync("#nested-inner");
        await Expect(child).ToBeVisibleAsync();
        await Expect(parent).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(child).ToBeHiddenAsync();
        await Expect(parent).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-trigger")).ToBeFocusedAsync();
        await Expect(Page.Locator("#nested-trigger")).ToHaveAttributeAsync("aria-expanded", "false");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(parent).ToBeHiddenAsync();
        await Expect(Page.Locator("#popover-trigger")).ToBeFocusedAsync();

        // A click outside closes both, and both write their state back.
        await Page.ClickAsync("#popover-trigger");
        await Page.ClickAsync("#nested-trigger");
        await Expect(child).ToBeVisibleAsync();
        await Page.ClickAsync("h1");
        await Expect(child).ToBeHiddenAsync();
        await Expect(parent).ToBeHiddenAsync();
        await Expect(Page.Locator("#nested-trigger")).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(Page.Locator("#popover-state")).ToHaveTextAsync("closed");
    }

    /// <summary>Opens the nested-overlays demo at the bottom of the page.</summary>
    async Task ShowNestedAsync()
    {
        await OpenPrimitivesAsync();
        await Page.ClickAsync("#show-nested");
        await Expect(Page.Locator("#open-nested-dialog")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Escape_closes_a_tooltip_in_a_dialog_before_the_dialog()
    {
        await ShowNestedAsync();
        var dialog = Page.Locator("#nested-dialog dialog");
        var tip = Page.Locator("[data-tip=nested-dialog]");

        await Page.ClickAsync("#open-nested-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await Page.Locator("#nested-dialog-help").FocusAsync();
        await Expect(tip).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(tip).ToBeHiddenAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-dialog-state")).ToHaveTextAsync("open");
        await Expect(Page.Locator("#nested-dialog-help")).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-dialog-state")).ToHaveTextAsync("closed");
        await Expect(Page.Locator("#open-nested-dialog")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Escape_closes_a_select_in_a_dialog_before_the_dialog()
    {
        if (AppServerFixture.BrowserName == "webkit")
        {
            // WebKit reports a ResizeObserver loop when a select list opens inside a modal dialog.
            AllowPageError("ResizeObserver loop");
        }

        await ShowNestedAsync();
        var dialog = Page.Locator("#nested-dialog dialog");
        var trigger = Page.Locator("#nested-theme");
        var list = Page.Locator("[data-list=nested-theme]");

        await Page.ClickAsync("#open-nested-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await trigger.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(list).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(list).ToBeHiddenAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-dialog-state")).ToHaveTextAsync("open");
        await Expect(trigger).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-dialog-state")).ToHaveTextAsync("closed");
    }

    [Fact]
    public async Task A_select_option_of_plain_text_is_its_text_for_typeahead_and_the_trigger()
    {
        if (AppServerFixture.BrowserName == "webkit")
        {
            // WebKit reports a ResizeObserver loop when a select list opens inside a modal dialog.
            AllowPageError("ResizeObserver loop");
        }

        // <SelectItem Value="dark">Dark</SelectItem>, without TextValue (#83): the trigger shows "Dark", not "dark".
        await ShowNestedAsync();
        var trigger = Page.Locator("#nested-theme");
        var list = Page.Locator("[data-list=nested-theme]");
        await Page.ClickAsync("#open-nested-dialog");
        await trigger.FocusAsync();

        await Page.Keyboard.PressAsync("d");
        await Expect(trigger).ToHaveTextAsync("Dark");
        await Expect(list).ToBeHiddenAsync();

        await Page.Keyboard.PressAsync("Enter");
        await Expect(list).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(600);   // the typeahead buffer times out
        await Page.Keyboard.PressAsync("l");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(list).ToBeHiddenAsync();
        await Expect(trigger).ToHaveTextAsync("Light");
    }

    [Fact]
    public async Task Escape_closes_a_combobox_list_in_a_dialog_then_clears_then_closes_the_dialog()
    {
        if (AppServerFixture.BrowserName == "webkit")
        {
            // WebKit reports a ResizeObserver loop when a combobox list opens inside a modal dialog (also before #89).
            AllowPageError("ResizeObserver loop");
        }

        await ShowNestedAsync();
        var dialog = Page.Locator("#nested-dialog dialog");
        var input = Page.Locator("input.nested-font");
        var list = Page.Locator("[data-list=nested-font]");

        await Page.ClickAsync("#open-nested-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("se");
        await Expect(list).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(list).ToBeHiddenAsync();
        await Expect(input).ToHaveValueAsync("se");
        await Expect(dialog).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(input).ToHaveValueAsync("");
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-dialog-state")).ToHaveTextAsync("open");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-dialog-state")).ToHaveTextAsync("closed");
    }

    [Fact]
    public async Task Escape_closes_a_tooltip_in_a_popover_before_the_popover()
    {
        await ShowNestedAsync();
        var panel = Page.Locator("[data-panel=share]");
        var tip = Page.Locator("[data-tip=nested-popover]");

        await Page.ClickAsync("#open-nested-popover");
        await Expect(panel).ToBeVisibleAsync();
        await Page.Locator("#nested-popover-copy").FocusAsync();
        await Expect(tip).ToBeVisibleAsync();
        Assert.Equal("auto", await tip.GetAttributeAsync("popover"));

        await Page.Keyboard.PressAsync("Escape");
        await Expect(tip).ToBeHiddenAsync();
        await Expect(panel).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-popover-state")).ToHaveTextAsync("open");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(panel).ToBeHiddenAsync();
        await Expect(Page.Locator("#nested-popover-state")).ToHaveTextAsync("closed");
    }

    [Fact]
    public async Task A_tooltip_portaled_out_of_a_popover_keeps_the_popover_open()
    {
        await ShowNestedAsync();
        var panel = Page.Locator("[data-panel=share]");
        var tip = Page.Locator("#nested-portal-target [data-tip=nested-portal]");

        await Page.ClickAsync("#open-nested-popover");
        await Expect(panel).ToBeVisibleAsync();

        // The popover focuses the copy button, whose tooltip opens on top; with focus on the panel the popover is the top.
        await panel.FocusAsync();
        await Expect(Page.Locator("[data-tip=nested-popover]")).ToBeHiddenAsync();

        // Shown as popover="auto" outside the share popover, the tooltip would make the browser close it.
        await Page.HoverAsync("#nested-popover-qr");
        await Expect(tip).ToBeVisibleAsync();
        Assert.Equal("manual", await tip.GetAttributeAsync("popover"));
        await Expect(panel).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-popover-state")).ToHaveTextAsync("open");

        await Page.Locator("#nested-popover-qr").FocusAsync();
        await Expect(tip).ToBeVisibleAsync();
        await Expect(panel).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-popover-state")).ToHaveTextAsync("open");
    }

    // #91: after a keyed @foreach is reversed and an @if adds an item, the keys follow the order shown. beta is disabled.
    private async Task ReorderAsync()
    {
        await OpenPrimitivesAsync();
        await Page.ClickAsync("#order-show");
        await Page.ClickAsync("#order-reverse");
        await Page.ClickAsync("#order-insert");
    }

    private async Task<string[]> PressAsync(string key, int times, Func<Task<string?>> current)
    {
        var seen = new List<string>();
        for (var i = 0; i < times; i++)
        {
            await Page.Keyboard.PressAsync(key);
            seen.Add(await current() ?? "");
        }

        return seen.ToArray();
    }

    private Task<string?> FocusedTextAsync() =>
        Page.EvaluateAsync<string?>("() => document.activeElement?.textContent?.trim()");

    // A keyed move keeps focus on the row it moves. Reversing [alpha, beta, gamma] swaps alpha and gamma, so the focused
    // alpha tab is detached and put back; with insertBefore that blurred it to <body>. The same element stays focused,
    // not a re-created one, and reversing back moves it again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_focused_row_keeps_focus_when_a_keyed_list_moves_it(bool withoutMoveBefore)
    {
        if (withoutMoveBefore)
        {
            // A browser without Element.moveBefore: insertBefore blurs, and the focus is put back on the same element.
            await Page.AddInitScriptAsync("delete Element.prototype.moveBefore; delete Document.prototype.moveBefore;");
        }

        await OpenPrimitivesAsync();
        if (withoutMoveBefore)
        {
            Assert.False(await Page.EvaluateAsync<bool>("() => typeof document.body.moveBefore === 'function'"));
        }
        await Page.ClickAsync("#order-show");
        var tabs = Page.Locator("#order-tabs [role=tab]");
        await Expect(tabs).ToHaveTextAsync(["alpha", "beta", "gamma", "last"]);
        await tabs.First.FocusAsync();
        await Page.EvaluateAsync("() => { window.focusedTab = document.activeElement; }");

        // click() from script, so the button does not take focus itself.
        await Page.EvaluateAsync("() => document.getElementById('order-reverse').click()");
        await Expect(tabs).ToHaveTextAsync(["gamma", "beta", "alpha", "last"]);
        Assert.True(await Page.EvaluateAsync<bool>("() => document.activeElement === window.focusedTab"));

        await Page.EvaluateAsync("() => document.getElementById('order-reverse').click()");
        await Expect(tabs).ToHaveTextAsync(["alpha", "beta", "gamma", "last"]);
        Assert.True(await Page.EvaluateAsync<bool>("() => document.activeElement === window.focusedTab"));
        Assert.Equal("alpha", await FocusedTextAsync());
    }

    [Fact]
    public async Task Tabs_keys_follow_the_order_shown_after_a_reorder_and_an_insert()
    {
        await ReorderAsync();
        var tabs = Page.Locator("#order-tabs [role=tab]");
        await Expect(tabs).ToHaveTextAsync(["gamma", "beta", "alpha", "extra", "last"]);

        await Page.Locator("#order-tabs [aria-selected=true]").FocusAsync();   // alpha, the first enabled tab built
        Assert.Equal(["extra", "last", "gamma", "alpha"], await PressAsync("ArrowRight", 4, FocusedTextAsync));
        Assert.Equal(["gamma", "last"], await PressAsync("ArrowLeft", 2, FocusedTextAsync));
        await Page.Keyboard.PressAsync("Home");
        Assert.Equal("gamma", await FocusedTextAsync());
    }

    [Fact]
    public async Task Accordion_keys_follow_the_order_shown_after_a_reorder_and_an_insert()
    {
        await ReorderAsync();
        var triggers = Page.Locator("#order-accordion button");
        await Expect(triggers).ToHaveTextAsync(["gamma", "beta", "alpha", "extra", "last"]);

        await triggers.First.FocusAsync();
        Assert.Equal(["alpha", "extra", "last", "gamma"], await PressAsync("ArrowRight", 4, FocusedTextAsync));   // beta is disabled
        Assert.Equal(["last", "extra", "alpha"], await PressAsync("ArrowLeft", 3, FocusedTextAsync));
        await Page.Keyboard.PressAsync("Home");
        Assert.Equal("gamma", await FocusedTextAsync());
    }

    // The key is the browser's: the component neither acts on it nor cancels it. A history entry of the same page is
    // there to go back to, so a browser that acts on the synthetic key stays on the page.
    [Theory]
    [InlineData("#order-tabs [aria-selected=true]", "Alt+ArrowLeft")]
    [InlineData("#order-tabs [aria-selected=true]", "Control+ArrowRight")]
    [InlineData("#order-accordion button:text-is('alpha')", "Alt+ArrowLeft")]
    [InlineData("#order-accordion button:text-is('alpha')", "Control+ArrowRight")]
    public async Task Tabs_and_accordion_leave_an_arrow_key_with_alt_or_ctrl_to_the_browser(string selector, string shortcut)
    {
        await ReorderAsync();
        await Page.Locator(selector).FocusAsync();
        await Page.EvaluateAsync("""
            () => {
                history.pushState(null, "", "#pushed");
                window.prevented = [];
                document.addEventListener("keydown", e => { if (e.key.startsWith("Arrow")) window.prevented.push(e.defaultPrevented); });
            }
            """);

        await Page.Keyboard.PressAsync(shortcut);
        Assert.Equal("alpha", await FocusedTextAsync());
        await Expect(Page.Locator("#order-tabs [aria-selected=true]")).ToHaveTextAsync("alpha");

        await Page.Keyboard.PressAsync("ArrowRight");   // the same key without the modifier moves, and is cancelled
        Assert.Equal("extra", await FocusedTextAsync());
        var prevented = await Page.EvaluateAsync<bool[]>("() => window.prevented");
        Assert.Equal([false, true], prevented);
    }

    [Fact]
    public async Task Menu_keys_follow_the_order_shown_after_a_reorder_and_an_insert()
    {
        await ReorderAsync();
        await Page.Locator("[data-test=order-menu-trigger]").FocusAsync();
        await Page.Keyboard.PressAsync("ArrowDown");   // opens on the first item shown

        await Expect(Page.Locator("#order-demo [role=menuitem][data-name=gamma]")).ToBeFocusedAsync();
        Assert.Equal(["alpha", "extra", "last", "gamma"], await PressAsync("ArrowDown", 4, FocusedTextAsync));
        Assert.Equal(["last"], await PressAsync("ArrowUp", 1, FocusedTextAsync));
        await Page.Keyboard.PressAsync("a");   // typeahead from last, in the order shown, wraps to alpha
        Assert.Equal("alpha", await FocusedTextAsync());
        await Page.Keyboard.PressAsync("Escape");
    }

    [Fact]
    public async Task Select_keys_follow_the_order_shown_after_a_reorder_and_an_insert()
    {
        await ReorderAsync();
        await Page.Locator("#order-select-trigger").FocusAsync();
        await Page.Keyboard.PressAsync("ArrowDown");   // opens on the first enabled option shown

        await Expect(Page.Locator("#order-demo [role=option][data-highlighted]")).ToHaveTextAsync("gamma");
        Assert.Equal(["alpha", "extra", "last", "last"], await PressAsync("ArrowDown", 4, FocusedTextAsync));
        await Page.Keyboard.PressAsync("Home");
        Assert.Equal("gamma", await FocusedTextAsync());
        await Page.Keyboard.PressAsync("Escape");
    }

    [Fact]
    public async Task Escape_closes_a_menu_in_a_popover_before_the_popover()
    {
        await ShowNestedAsync();
        var panel = Page.Locator("[data-panel=share]");
        var menu = Page.Locator("[data-menu=nested]");
        var trigger = Page.Locator(".nested-send");

        await Page.ClickAsync("#open-nested-popover");
        await Expect(panel).ToBeVisibleAsync();
        await trigger.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(menu).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-mail")).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(panel).ToBeVisibleAsync();
        await Expect(Page.Locator("#nested-popover-state")).ToHaveTextAsync("open");
        await Expect(trigger).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(panel).ToBeHiddenAsync();
        await Expect(Page.Locator("#nested-popover-state")).ToHaveTextAsync("closed");
        await Expect(Page.Locator("#open-nested-popover")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Tooltip_opens_on_hover_after_the_delay_and_closes_when_the_pointer_leaves()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#tooltip-add");
        var tip = Page.Locator("[data-tip=add]");
        await Expect(tip).ToBeHiddenAsync();
        Assert.Null(await trigger.GetAttributeAsync("aria-describedby"));

        await trigger.HoverAsync();
        await Task.Delay(250);
        Assert.False(await tip.IsVisibleAsync(), "the tooltip waits for the 500ms delay");

        await Expect(tip).ToBeVisibleAsync();
        await Expect(tip).ToHaveAttributeAsync("data-state", "delayed-open");
        await Expect(tip).ToHaveAttributeAsync("role", "tooltip");
        await Expect(tip).ToHaveAttributeAsync("data-side", "top");
        await Expect(Page.Locator("#tooltip-state")).ToHaveTextAsync("open");
        Assert.Equal(await tip.GetAttributeAsync("id"), await trigger.GetAttributeAsync("aria-describedby"));
        Assert.True(await tip.EvaluateAsync<bool>("p => p.matches(':popover-open')"));
        var box = await trigger.BoundingBoxAsync();
        var tipBox = await tip.BoundingBoxAsync();
        Assert.True(tipBox!.Y + tipBox.Height <= box!.Y + 0.5, "the tooltip is placed above the trigger");
        await Expect(trigger).Not.ToBeFocusedAsync();

        await Page.HoverAsync("h1");
        await Expect(tip).ToBeHiddenAsync();
        await Expect(Page.Locator("#tooltip-state")).ToHaveTextAsync("closed");
        Assert.Null(await trigger.GetAttributeAsync("aria-describedby"));
    }

    [Fact]
    public async Task Tooltip_stays_open_while_the_pointer_is_on_its_content()
    {
        await OpenPrimitivesAsync();
        var tip = Page.Locator("[data-tip=add]");
        await Page.HoverAsync("#tooltip-add");
        await Expect(tip).ToBeVisibleAsync();

        // Straight from the trigger onto the text, as when selecting or magnifying it.
        await tip.HoverAsync();
        await Task.Delay(400);
        Assert.True(await tip.IsVisibleAsync(), "the tooltip is hoverable");

        await Page.HoverAsync("h1");
        await Expect(tip).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Tooltip_skips_the_delay_when_moving_to_the_next_trigger()
    {
        await OpenPrimitivesAsync();
        var add = Page.Locator("[data-tip=add]");
        var remove = Page.Locator("[data-tip=remove]");
        await Page.HoverAsync("#tooltip-add");
        await Expect(add).ToBeVisibleAsync();

        await Page.HoverAsync("#tooltip-remove");
        await Expect(remove).ToBeVisibleAsync();
        await Expect(remove).ToHaveAttributeAsync("data-state", "instant-open");
        await Expect(remove).ToHaveAttributeAsync("data-side", "bottom");
        await Expect(add).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Tooltip_opens_on_keyboard_focus_and_closes_on_escape_and_blur()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#tooltip-add");
        var tip = Page.Locator("[data-tip=add]");

        await trigger.FocusAsync();
        await Expect(tip).ToBeVisibleAsync();
        await Expect(tip).ToHaveAttributeAsync("data-state", "instant-open");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(tip).ToBeHiddenAsync();
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(Page.Locator("#tooltip-state")).ToHaveTextAsync("closed");

        // Tab on to the next trigger: its tooltip opens, the first stays closed.
        await Page.Keyboard.PressAsync("Tab");
        await Expect(Page.Locator("#tooltip-remove")).ToBeFocusedAsync();
        await Expect(Page.Locator("[data-tip=remove]")).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Shift+Tab");
        await Expect(tip).ToBeVisibleAsync();
        await Expect(Page.Locator("[data-tip=remove]")).ToBeHiddenAsync();

        await trigger.BlurAsync();
        await Expect(tip).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Tooltip_does_not_open_on_touch_or_on_a_click()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#tooltip-add");
        var tip = Page.Locator("[data-tip=add]");

        await trigger.DispatchEventAsync("pointerenter", new { pointerType = "touch" });
        await Task.Delay(800);
        Assert.False(await tip.IsVisibleAsync(), "touch does not open the tooltip");

        // A click focuses the button (in Chromium and Firefox), but that focus is not from the keyboard, and the
        // click closes a tooltip that hovering opened.
        await trigger.ClickAsync();
        await Task.Delay(800);
        Assert.False(await tip.IsVisibleAsync(), "a click does not leave the tooltip open");
    }

    [Fact]
    public async Task Menu_typeahead_reads_deeply_nested_text_and_skips_aria_hidden_in_any_case()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator(".menu-trigger");
        await trigger.EvaluateAsync("t => t.scrollIntoView({ block: 'start' })");
        await trigger.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();

        // Before the first key of this opening, which reads the rich items' text: "Deep " 5,000 elements down, in front of
        // "200%" (display:none so layout never walks it), and a label hidden with aria-hidden="TRUE" in front of "Word wrap".
        // Firefox crashes its tab on a tree 10,000 deep, with no key pressed and no app code running, so this stays at 5,000.
        await Page.EvaluateAsync("""
            () => {
                const root = document.createElement("span");
                root.style.display = "none";
                let at = root;
                for (let i = 0; i < 5000; i++) at = at.appendChild(document.createElement("span"));
                at.textContent = "Deep ";
                const zoom = document.getElementById("menu-zoom-200");
                zoom.insertBefore(root, zoom.firstChild);
                const quiet = document.createElement("span");
                quiet.setAttribute("aria-hidden", "TRUE");
                quiet.textContent = "Quiet ";
                const wrap = document.getElementById("menu-wrap");
                wrap.insertBefore(quiet, wrap.firstChild);
            }
            """);

        await Page.Keyboard.PressAsync("d");
        await Expect(Page.Locator("#menu-zoom-200")).ToBeFocusedAsync();
        await Page.WaitForTimeoutAsync(600);   // the typeahead buffer times out
        await Page.Keyboard.PressAsync("q");   // no item's text starts with "Quiet"
        await Expect(Page.Locator("#menu-zoom-200")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(trigger).ToBeFocusedAsync();
    }

    // Playwright's Press knows only US-layout keys ("Unknown key" for д), and Type sends a character outside that layout
    // as text input with no keydown. So the keydown, with the key a Russian or Greek layout reports, is dispatched on the
    // focused item, where the menu's delegated keydown listener sees it like a real key press.
    private Task PressOnFocusedAsync(string key) => Page.EvaluateAsync(
        "k => document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }))", key);

    [Fact]
    public async Task Menu_typeahead_ignores_case_in_other_scripts_in_the_browser()
    {
        // The unit tests prove the case-insensitive match on desktop .NET; this proves it in the Wasm build, whose
        // globalization data could differ. Lower-case keys find capitalized Cyrillic text and the other way round
        // for Greek, so neither direction is a plain ASCII fold.
        await OpenPrimitivesAsync();
        var trigger = Page.Locator(".menu-trigger");
        await trigger.EvaluateAsync("t => t.scrollIntoView({ block: 'start' })");
        await trigger.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();

        // Before the first key of this opening, which reads the rich items' text: "Дом " in front of "Word wrap" and
        // "ωμέγα " in front of "200%".
        await Page.EvaluateAsync("""
            () => {
                const put = (id, text) => {
                    const item = document.getElementById(id);
                    const span = document.createElement("span");
                    span.textContent = text;
                    item.insertBefore(span, item.firstChild);
                };
                put("menu-wrap", "Дом ");
                put("menu-zoom-200", "ωμέγα ");
            }
            """);

        await PressOnFocusedAsync("д");
        await Expect(Page.Locator("#menu-wrap")).ToBeFocusedAsync();
        await Page.WaitForTimeoutAsync(600);   // the typeahead buffer times out
        await PressOnFocusedAsync("Ω");
        await Expect(Page.Locator("#menu-zoom-200")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(trigger).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Menu_opens_from_the_keyboard_moves_focus_and_selects()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator(".menu-trigger");
        var menu = Page.Locator("[role=menu]");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-haspopup", "menu");

        // Room below the trigger for the whole menu.
        await trigger.EvaluateAsync("t => t.scrollIntoView({ block: 'start' })");
        await trigger.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(menu).ToBeVisibleAsync();
        await Expect(menu).ToHaveAttributeAsync("data-side", "bottom");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();
        var box = await trigger.BoundingBoxAsync();
        var menuBox = await menu.BoundingBoxAsync();
        Assert.True(menuBox!.Y >= box!.Y + box.Height, "the menu is placed below the trigger");

        // The disabled "Open…" is skipped; End and Home jump; the arrows wrap.
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(Page.Locator("#menu-save")).ToBeFocusedAsync();
        await Expect(Page.Locator("#menu-save")).ToHaveAttributeAsync("data-highlighted", "");
        await Page.Keyboard.PressAsync("End");
        await Expect(Page.Locator("#menu-zoom-200")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Home");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();

        // Typeahead by the items' text, without TextValue (#83). "1" finds "100%", which is checked: its "●" indicator
        // is aria-hidden, so it is not part of the text. "w" finds the checkbox item's text, around its hidden "✓".
        await Page.Keyboard.PressAsync("1");
        await Expect(Page.Locator("#menu-zoom-100")).ToBeFocusedAsync();
        await Page.WaitForTimeoutAsync(600);   // the typeahead buffer times out
        await Page.Keyboard.PressAsync("w");
        await Expect(Page.Locator("#menu-wrap")).ToBeFocusedAsync();
        await Page.WaitForTimeoutAsync(600);
        await Page.Keyboard.PressAsync("s");
        await Expect(Page.Locator("#menu-save")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("h");
        await Expect(Page.Locator("#menu-share")).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Enter");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(Page.Locator("#menu-log")).ToHaveTextAsync("share");

        // ArrowUp on the trigger opens on the last item; Escape closes and restores focus.
        await Page.Keyboard.PressAsync("ArrowUp");
        await Expect(Page.Locator("#menu-zoom-200")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");

        // Tab closes the menu too.
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(Page.Locator("#menu-new")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Tab");
        await Expect(menu).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Menu_checkbox_and_radio_items_toggle_and_a_click_outside_closes()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator(".menu-trigger");
        var menu = Page.Locator("[role=menu]");
        var wrap = Page.Locator("#menu-wrap");

        await trigger.ClickAsync();
        await Expect(menu).ToBeVisibleAsync();
        await Expect(wrap).ToHaveAttributeAsync("aria-checked", "false");
        await Expect(wrap.Locator("[aria-hidden=true]")).ToBeHiddenAsync();
        await wrap.ClickAsync();
        await Expect(menu).ToBeHiddenAsync();
        await Expect(Page.Locator("#menu-wrap-state")).ToHaveTextAsync("wrap");

        await trigger.ClickAsync();
        await Expect(wrap).ToHaveAttributeAsync("aria-checked", "true");
        await Expect(wrap.Locator("[aria-hidden=true]")).ToBeVisibleAsync();
        await Expect(Page.Locator("#menu-zoom-100")).ToHaveAttributeAsync("aria-checked", "true");

        // Space on a radio item selects it and closes.
        await Page.Locator("#menu-zoom-200").HoverAsync();
        await Expect(Page.Locator("#menu-zoom-200")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync(" ");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(Page.Locator("#menu-zoom-state")).ToHaveTextAsync("200");

        // A disabled item does nothing; a click outside closes.
        await trigger.ClickAsync();
        await Page.Locator("#menu-open").ClickAsync(new() { Force = true });
        await Expect(menu).ToBeVisibleAsync();
        await Expect(Page.Locator("#menu-log")).ToHaveTextAsync("");
        await Page.ClickAsync("h1");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
    }

    [Fact]
    public async Task Tabs_move_selection_and_focus_with_the_keyboard()
    {
        await OpenPrimitivesAsync();
        var tabs = Page.Locator("#tabs-demo [role=tab]");
        var panel = Page.Locator("#tabs-demo [role=tabpanel]:visible");
        await tabs.Nth(0).ClickAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(tabs.Nth(1)).ToBeFocusedAsync();
        await Expect(tabs.Nth(1)).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(tabs.Nth(1)).ToHaveAttributeAsync("tabindex", "0");
        await Expect(tabs.Nth(0)).ToHaveAttributeAsync("tabindex", "-1");
        await Expect(panel).ToHaveTextAsync("Panel 2");

        await Page.Keyboard.PressAsync("ArrowLeft");
        await Page.Keyboard.PressAsync("ArrowLeft");
        await Expect(tabs.Nth(2)).ToBeFocusedAsync();
        await Expect(panel).ToHaveTextAsync("Panel 3");
    }

    [Fact]
    public async Task Rtl_tabs_swap_the_arrow_keys_and_skip_the_disabled_tab()
    {
        await OpenPrimitivesAsync();
        var demo = Page.Locator("#rtl-tabs-demo");
        var tabs = demo.Locator("[role=tab]");
        var panel = demo.Locator("[role=tabpanel]:visible");
        await Expect(demo.Locator("[data-orientation]")).ToHaveAttributeAsync("dir", "rtl");
        await Expect(tabs.Nth(1)).ToBeDisabledAsync();
        await Expect(tabs.Nth(1)).ToHaveAttributeAsync("data-disabled", "");

        // Right to left, Alpha is the rightmost tab and Gamma sits to the left of the disabled Beta.
        var alpha = await tabs.Nth(0).BoundingBoxAsync();
        var gamma = await tabs.Nth(2).BoundingBoxAsync();
        Assert.True(gamma!.X < alpha!.X);

        await tabs.Nth(0).ClickAsync();
        await Page.Keyboard.PressAsync("ArrowLeft");   // next in reading order, over Beta
        await Expect(tabs.Nth(2)).ToBeFocusedAsync();
        await Expect(tabs.Nth(2)).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(panel).ToHaveTextAsync("Gamma panel");

        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(tabs.Nth(0)).ToBeFocusedAsync();
        await Expect(panel).ToHaveTextAsync("Alpha panel");

        await tabs.Nth(1).ClickAsync(new() { Force = true });
        await Expect(tabs.Nth(0)).ToHaveAttributeAsync("aria-selected", "true");
    }

    [Fact]
    public async Task Headless_disclosure_and_themed_expander_share_behaviour()
    {
        await OpenPrimitivesAsync();
        var headless = Page.Locator("#headless-disclosure");
        var trigger = headless.Locator("button");
        await Expect(headless.Locator("[role=region]")).ToBeHiddenAsync();

        await trigger.ClickAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(headless).ToHaveAttributeAsync("data-state", "open");
        await Expect(headless.Locator("[role=region]")).ToBeVisibleAsync();
        await Expect(Page.Locator("#disclosure-log")).ToHaveTextAsync("opened");

        var expander = Page.Locator("#themed-expander");
        await Expect(expander).ToHaveClassAsync("ui-expander");
        Assert.NotEqual("0px", await expander.EvaluateAsync<string>("e => getComputedStyle(e).borderTopWidth"));
        await expander.Locator("button").PressAsync("Enter");
        await Expect(Page.Locator("#expander-state")).ToHaveTextAsync("open");
        await Expect(expander).ToHaveAttributeAsync("data-state", "open");
    }

    [Fact]
    public async Task Single_accordion_opens_one_item_and_measures_its_height()
    {
        await OpenPrimitivesAsync();
        var accordion = Page.Locator("#single-accordion");
        var triggers = accordion.Locator("button[aria-expanded]");
        var regions = accordion.Locator("[role=region]");
        await Expect(triggers.Nth(0)).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(regions.Nth(0)).ToBeVisibleAsync();
        await Expect(regions.Nth(0)).ToHaveAttributeAsync("style", new Regex(@"--nwui-accordion-content-height: [1-9]\d*px"));
        await Expect(triggers.Nth(1)).ToBeDisabledAsync();

        await triggers.Nth(2).ClickAsync();
        await Expect(triggers.Nth(2)).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(triggers.Nth(0)).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(regions.Nth(0)).ToBeHiddenAsync();
        await Expect(regions.Nth(2)).ToBeVisibleAsync();
        await Expect(regions.Nth(2)).ToHaveAttributeAsync("style", new Regex(@"--nwui-accordion-content-height: [1-9]\d*px"));
        await Expect(Page.Locator("#accordion-log")).ToHaveTextAsync("keys");

        // Collapsible: the open item closes too.
        await triggers.Nth(2).ClickAsync();
        await Expect(triggers.Nth(2)).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(regions.Nth(2)).ToBeHiddenAsync();
        await Expect(Page.Locator("#accordion-log")).ToHaveTextAsync("none");
    }

    [Fact]
    public async Task Accordion_keyboard_moves_focus_skips_the_disabled_item_and_toggles()
    {
        await OpenPrimitivesAsync();
        var triggers = Page.Locator("#single-accordion button[aria-expanded]");
        await triggers.Nth(0).FocusAsync();

        await Page.Keyboard.PressAsync("ArrowDown");   // over the disabled item
        await Expect(triggers.Nth(2)).ToBeFocusedAsync();
        await Expect(triggers.Nth(0)).ToHaveAttributeAsync("aria-expanded", "true");   // focus alone opens nothing
        await Page.Keyboard.PressAsync("ArrowDown");   // wraps
        await Expect(triggers.Nth(0)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("ArrowUp");
        await Expect(triggers.Nth(2)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Home");
        await Expect(triggers.Nth(0)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("End");
        await Expect(triggers.Nth(2)).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Enter");
        await Expect(triggers.Nth(2)).ToHaveAttributeAsync("aria-expanded", "true");
        await Page.Keyboard.PressAsync("Space");
        await Expect(triggers.Nth(2)).ToHaveAttributeAsync("aria-expanded", "false");

        // Every enabled trigger is a tab stop.
        await triggers.Nth(0).FocusAsync();
        await Page.Keyboard.PressAsync("Tab");
        await Expect(triggers.Nth(2)).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Multiple_accordion_keeps_several_items_open()
    {
        await OpenPrimitivesAsync();
        var accordion = Page.Locator("#multiple-accordion");
        var triggers = accordion.Locator("button[aria-expanded]");
        await Expect(Page.Locator("#accordion-open")).ToHaveTextAsync("shipping");

        await triggers.Nth(1).ClickAsync();
        await Expect(triggers.Nth(0)).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(triggers.Nth(1)).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(accordion.Locator("[role=region]:visible")).ToHaveCountAsync(2);
        await Expect(Page.Locator("#accordion-open")).ToHaveTextAsync("shipping,returns");

        await triggers.Nth(0).ClickAsync();
        await Expect(triggers.Nth(0)).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(Page.Locator("#accordion-open")).ToHaveTextAsync("returns");
    }

    [Fact]
    public async Task Generic_components_share_a_bound_selection()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("[role=combobox][aria-label=Fruit]");
        await Expect(Page.Locator("#select-state")).ToHaveTextAsync("Selected: none");
        await Expect(trigger).ToHaveTextAsync("Pick a fruit");

        await trigger.ClickAsync();
        var list = Page.Locator("#" + await trigger.GetAttributeAsync("aria-controls"));
        await list.Locator("[role=option]", new() { HasText = "Banana" }).ClickAsync();
        await Expect(list).ToBeHiddenAsync();
        await Expect(trigger).ToHaveTextAsync("Banana");
        await Expect(Page.Locator("#select-state")).ToHaveTextAsync("Selected: Banana");
        await Expect(Page.Locator("tbody tr[aria-selected=true]")).ToContainTextAsync("Banana");

        await Page.Locator("tbody tr", new() { HasText = "Cherry" }).ClickAsync();
        await Expect(Page.Locator("#select-state")).ToHaveTextAsync("Selected: Cherry");
        await Expect(trigger).ToHaveTextAsync("Cherry");
    }

    [Fact]
    public async Task Select_opens_on_the_keyboard_moves_scrolls_and_picks()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#country-trigger");
        var list = Page.Locator("#" + await trigger.GetAttributeAsync("aria-controls"));
        var options = list.Locator("[role=option]");
        await Expect(trigger).ToHaveTextAsync("Pick a country");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(list).ToHaveAttributeAsync("aria-labelledby", "country-label");

        await trigger.FocusAsync();
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
        Assert.True(await list.EvaluateAsync<bool>("l => l.matches(':popover-open')"));
        await Expect(options.Nth(0)).ToBeFocusedAsync();   // Denmark, the first enabled option
        await Expect(options.Nth(0)).ToHaveAttributeAsync("data-highlighted", "");

        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(options.Nth(1)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("End");
        await Expect(options.Nth(16)).ToBeFocusedAsync();   // United States

        // The focused option is scrolled into the list's view.
        const string InView = """
            l => {
                const a = l.getBoundingClientRect(), b = document.activeElement.getBoundingClientRect();
                return [l.scrollTop, b.top >= a.top - 1 && b.bottom <= a.bottom + 1];
            }
            """;
        var end = await list.EvaluateAsync<System.Text.Json.JsonElement>(InView);
        Assert.True(end[0].GetDouble() > 0);
        Assert.True(end[1].GetBoolean());

        await Page.Keyboard.PressAsync("Home");
        await Expect(options.Nth(0)).ToBeFocusedAsync();
        var home = await list.EvaluateAsync<System.Text.Json.JsonElement>(InView);
        Assert.True(home[0].GetDouble() < end[0].GetDouble());   // back up (WebKit may leave the group label above)
        Assert.True(home[1].GetBoolean());

        await Page.Keyboard.PressAsync("PageDown");   // ten down: Korea
        await Expect(options.Nth(10)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("PageUp");
        await Expect(options.Nth(0)).ToBeFocusedAsync();

        // Typeahead in the open list, then Enter picks and gives focus back.
        await Page.Keyboard.TypeAsync("sw");
        await Expect(options.Nth(6)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(list).ToBeHiddenAsync();
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(trigger).ToHaveTextAsync("Sweden");
        await Expect(Page.Locator("#country-state")).ToHaveTextAsync("se");

        // Enter on the trigger opens on the selected option; Up skips the disabled Iceland; Escape changes nothing.
        await Page.WaitForTimeoutAsync(1100);   // the typeahead buffer times out
        await Page.Keyboard.PressAsync("Enter");
        await Expect(options.Nth(6)).ToBeFocusedAsync();
        await Expect(options.Nth(6)).ToHaveAttributeAsync("aria-selected", "true");
        await Page.Keyboard.PressAsync("ArrowUp");
        await Page.Keyboard.PressAsync("ArrowUp");
        await Expect(options.Nth(3)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(trigger).ToBeFocusedAsync();
        await Expect(Page.Locator("#country-state")).ToHaveTextAsync("se");

        // Space opens; Tab picks the focused option and closes.
        await Page.Keyboard.PressAsync("Space");
        await Expect(options.Nth(6)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("Tab");
        await Expect(list).ToBeHiddenAsync();
        await Expect(Page.Locator("#country-state")).ToHaveTextAsync("cn");

        // Typing on the closed trigger picks without opening.
        await trigger.FocusAsync();
        await Page.WaitForTimeoutAsync(1100);
        await Page.Keyboard.TypeAsync("ca");
        await Expect(Page.Locator("#country-state")).ToHaveTextAsync("ca");
        await Expect(trigger).ToHaveTextAsync("Canada");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(Page.Locator("#select-log")).ToHaveTextAsync("se cn ca ");
    }

    [Fact]
    public async Task Select_picks_with_the_pointer_and_light_dismisses()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#country-trigger");
        var list = Page.Locator("#" + await trigger.GetAttributeAsync("aria-controls"));

        // The label points at the trigger.
        await Page.ClickAsync("#country-label");
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
        var box = await list.BoundingBoxAsync();
        var anchor = await trigger.BoundingBoxAsync();
        Assert.True(box!.Width >= anchor!.Width - 1);   // min-width: the trigger's width

        var iceland = list.Locator("[role=option]", new() { HasText = "Iceland" });
        await iceland.ClickAsync(new() { Force = true });
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");

        await list.Locator("[role=option]", new() { HasText = "Finland" }).HoverAsync();
        await Expect(list.Locator("[role=option]", new() { HasText = "Finland" })).ToHaveAttributeAsync("data-highlighted", "");
        await list.Locator("[role=option]", new() { HasText = "Finland" }).ClickAsync();
        await Expect(list).ToBeHiddenAsync();
        await Expect(Page.Locator("#country-state")).ToHaveTextAsync("fi");

        await trigger.ClickAsync();
        await Expect(list).ToBeVisibleAsync();
        await Page.Mouse.ClickAsync(5, 5);
        await Expect(list).ToBeHiddenAsync();
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(Page.Locator("#country-state")).ToHaveTextAsync("fi");
    }

    [Fact]
    public async Task Select_with_a_name_submits_its_value_and_blocks_an_empty_required_submit()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#size-trigger");
        var form = Page.Locator("#select-form");

        await Page.ClickAsync("#select-submit");
        Assert.False(await form.EvaluateAsync<bool>("f => f.checkValidity()"));
        await Expect(Page.Locator("#select-submits")).ToHaveTextAsync("0");
        await Expect(trigger).ToBeFocusedAsync();   // the browser focuses the invalid input, which passes it on

        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("Space");
        await Expect(trigger).ToHaveTextAsync("Medium");
        await Page.WaitForTimeoutAsync(100);
        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");   // the Space keyup on the trigger does not reopen it
        Assert.Equal("M", await form.EvaluateAsync<string>("f => new FormData(f).get('size')"));

        // The browser's "select an item" bubble is gone (in Firefox it would cover the button and swallow the click).
        await Page.ClickAsync("#select-submit");
        await Expect(Page.Locator("#select-submits")).ToHaveTextAsync("1");
    }

    [Fact]
    public async Task Combobox_filters_as_you_type_moves_with_the_keyboard_and_picks()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Language", Exact = true });
        var list = Page.Locator("#" + await input.GetAttributeAsync("aria-controls"));
        var options = list.Locator("[role=option]");
        var highlighted = list.Locator("[role=option][data-highlighted]");
        await Expect(input).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(list).ToHaveAttributeAsync("aria-labelledby", new Regex("."));

        // Typing opens the list with what matches and points the input at the first enabled match; focus stays put.
        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("s");
        await Expect(input).ToHaveAttributeAsync("aria-expanded", "true");
        Assert.True(await list.EvaluateAsync<bool>("l => l.matches(':popover-open')"));
        await Expect(options).ToHaveTextAsync(["Haskell", "Rust", "Swift", "TypeScript"]);
        await Expect(highlighted).ToHaveTextAsync("Rust");
        await Expect(input).ToHaveAttributeAsync("aria-activedescendant", (await highlighted.GetAttributeAsync("id"))!);
        await Expect(input).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(highlighted).ToHaveTextAsync("Swift");
        await Page.Keyboard.PressAsync("ArrowUp");
        await Page.Keyboard.PressAsync("ArrowUp");   // Haskell is disabled and the list does not wrap
        await Expect(highlighted).ToHaveTextAsync("Rust");

        // ArrowUp also moved the caret to the start in some browsers (issue #78), so set the text as a whole.
        await input.FillAsync("sw");
        await Expect(options).ToHaveTextAsync(["Swift"]);
        await Page.Keyboard.PressAsync("Enter");
        await Expect(list).ToBeHiddenAsync();
        await Expect(input).ToHaveValueAsync("Swift");
        await Expect(input).ToBeFocusedAsync();
        await Expect(Page.Locator("#combobox-state")).ToHaveTextAsync("swift");

        // Escape on the closed list clears the text and the value.
        await Page.Keyboard.PressAsync("Escape");
        await Expect(input).ToHaveValueAsync("");
        await Expect(Page.Locator("#combobox-state")).ToHaveTextAsync("none");
        await Expect(Page.Locator("#combobox-log")).ToHaveTextAsync("[swift][]");

        // Options that come back after a filter keep their place in the keyboard order.
        await Page.Keyboard.TypeAsync("t");
        await Expect(highlighted).ToHaveTextAsync("Kotlin");
        await Page.Keyboard.PressAsync("Backspace");
        await Expect(options).ToHaveCountAsync(8);
        await Expect(highlighted).ToHaveTextAsync("C#");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(highlighted).ToHaveTextAsync("Elixir");
        await Page.Keyboard.PressAsync("End");
        await Expect(highlighted).ToHaveTextAsync("TypeScript");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(list).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Combobox_picks_with_the_pointer_keeps_the_focus_and_restores_the_text_on_blur()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Language", Exact = true });
        var list = Page.Locator("#" + await input.GetAttributeAsync("aria-controls"));

        await input.ClickAsync();
        await Expect(list).ToBeVisibleAsync();

        // When the click is retried, Playwright scrolls the input to the bottom edge of the window, so the list
        // rightly flips above it. Center the input: the scroll moves the list below it again.
        await input.EvaluateAsync("i => i.scrollIntoView({ block: 'center' })");
        await Expect(list).ToHaveAttributeAsync("data-side", "bottom");
        var box = await list.BoundingBoxAsync();
        var anchor = await input.BoundingBoxAsync();
        Assert.True(box!.Width >= anchor!.Width - 1);   // min-width: the input's width
        Assert.True(box.Y >= anchor.Y + anchor.Height, "the list is placed below the input");

        var kotlin = list.GetByRole(AriaRole.Option, new() { Name = "Kotlin", Exact = true });
        await kotlin.HoverAsync();
        await Expect(kotlin).ToHaveAttributeAsync("data-highlighted", "");
        await kotlin.ClickAsync();
        await Expect(list).ToBeHiddenAsync();
        await Expect(input).ToHaveValueAsync("Kotlin");
        await Expect(input).ToBeFocusedAsync();
        await Expect(Page.Locator("#combobox-state")).ToHaveTextAsync("kotlin");

        // No match: the empty state shows; leaving puts the selected option's text back.
        await input.FillAsync("zz");
        await Expect(list.Locator(".ui-combobox-empty")).ToHaveTextAsync("No language matches");
        await Expect(list.Locator(".ui-combobox-empty")).ToBeVisibleAsync();
        await Page.Mouse.ClickAsync(5, 5);
        await Expect(list).ToBeHiddenAsync();
        await Expect(input).ToHaveValueAsync("Kotlin");
        await Expect(Page.Locator("#combobox-state")).ToHaveTextAsync("kotlin");

        // A value set from outside shows its option's text.
        await Page.ClickAsync("#combobox-set");
        await Expect(input).ToHaveValueAsync("Rust");
        await Expect(Page.Locator("#combobox-state")).ToHaveTextAsync("rs");
    }

    [Fact]
    public async Task Combobox_groups_hide_when_filtered_out_and_the_keys_move_across_them()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "City", Exact = true });
        var list = Page.Locator("#" + await input.GetAttributeAsync("aria-controls"));
        var highlighted = list.Locator("[role=option][data-highlighted]");
        var europe = list.GetByRole(AriaRole.Group, new() { Name = "Europe", Exact = true });
        var asia = list.GetByRole(AriaRole.Group, new() { Name = "Asia", Exact = true });

        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("r");
        await Page.Keyboard.PressAsync("Backspace");
        await Expect(list.Locator("[role=option]")).ToHaveCountAsync(7);
        await Expect(list.GetByRole(AriaRole.Group)).ToHaveCountAsync(3);
        await Expect(europe.GetByRole(AriaRole.Option)).ToHaveTextAsync(["Berlin", "Paris", "Stockholm"]);

        // The keys go from one group into the next and skip the headings.
        await Expect(highlighted).ToHaveTextAsync("Berlin");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(highlighted).ToHaveTextAsync("Seoul");
        await Expect(asia).ToBeVisibleAsync();

        // A group with no match is hidden with its heading.
        await input.FillAsync("to");
        await Expect(list.Locator("[role=option]")).ToHaveTextAsync(["Stockholm", "Tokyo", "Toronto"]);
        await input.FillAsync("ky");
        await Expect(list.Locator("[role=option]")).ToHaveTextAsync(["Tokyo"]);
        await Expect(europe).ToBeHiddenAsync();
        await Expect(list.GetByText("Europe")).ToBeHiddenAsync();
        await Expect(asia).ToBeVisibleAsync();
        await Expect(highlighted).ToHaveTextAsync("Tokyo");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(input).ToHaveValueAsync("Tokyo");
        await Expect(Page.Locator("#city-state")).ToHaveTextAsync("Tokyo");
    }

    [Fact]
    public async Task Combobox_with_async_options_takes_a_custom_value_into_the_form()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Framework", Exact = true });
        var list = Page.Locator("#" + await input.GetAttributeAsync("aria-controls"));
        var form = Page.Locator("#combobox-form");

        // The options arrive after a delay; the first one is highlighted when they do.
        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("re");
        await Expect(list.Locator("[role=option]")).ToHaveTextAsync(["Preact", "React"]);
        await Expect(list.Locator("[role=option][data-highlighted]")).ToHaveTextAsync("Preact");
        await list.GetByRole(AriaRole.Option, new() { Name = "React", Exact = true }).ClickAsync();
        await Expect(input).ToHaveValueAsync("React");
        Assert.Equal("React", await form.EvaluateAsync<string>("f => new FormData(f).get('framework')"));

        // Text that matches no option is taken as it is when the input is left.
        await input.FillAsync("Qwik");
        await Page.ClickAsync("#combobox-submit");
        await Expect(Page.Locator("#combobox-submitted")).ToHaveTextAsync("[Qwik]");
        await Expect(input).ToHaveValueAsync("Qwik");
        Assert.Equal("Qwik", await form.EvaluateAsync<string>("f => new FormData(f).get('framework')"));
    }

    [Fact]
    public async Task Command_filters_its_items_moves_with_the_keyboard_and_runs_them()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Commands", Exact = true });
        var list = Page.GetByRole(AriaRole.Listbox, new() { Name = "Commands", Exact = true });
        var shown = list.Locator("[role=option]:not([hidden])");
        var highlighted = list.Locator("[role=option][data-highlighted]");
        var log = Page.Locator("#command-log");
        await Expect(input).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(input).ToHaveAttributeAsync("aria-controls", (await list.GetAttributeAsync("id"))!);
        await Expect(list.GetByRole(AriaRole.Group, new() { Name = "Suggestions" })).ToBeVisibleAsync();
        await Expect(shown).ToHaveCountAsync(6);
        await Expect(highlighted).ToHaveTextAsync("Calendar");

        // The first enabled item is the input's active descendant; Calculator is disabled and skipped.
        await input.FocusAsync();
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(highlighted).ToHaveTextAsync("Search emoji");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(highlighted).ToHaveTextAsync("Profile ⌘P");
        await Expect(input).ToHaveAttributeAsync("aria-activedescendant", (await highlighted.GetAttributeAsync("id"))!);
        await Page.Keyboard.PressAsync("Enter");
        await Expect(log).ToHaveTextAsync("[Profile]");
        await Expect(input).ToBeFocusedAsync();

        // Typing filters by value and keywords, case-insensitively; empty groups and the separator hide.
        await input.FillAsync("SMIL");
        await Expect(shown).ToHaveTextAsync(["Search emoji"]);
        await Expect(list.GetByRole(AriaRole.Group, new() { Name = "Settings" })).ToBeHiddenAsync();
        await Expect(list.Locator("[role=separator]")).ToBeHiddenAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(log).ToHaveTextAsync("[Profile][Search emoji]");

        await input.FillAsync("zz");
        await Expect(shown).ToHaveCountAsync(0);
        await Expect(list.Locator(".ui-command-empty")).ToBeVisibleAsync();
        await Expect(input).Not.ToHaveAttributeAsync("aria-activedescendant", new Regex("."));

        // The pointer highlights and a click runs, while the focus stays in the input.
        await input.FillAsync("");
        await Expect(shown).ToHaveCountAsync(6);
        var billing = list.GetByRole(AriaRole.Option, new() { Name = "Billing", Exact = true });
        await billing.HoverAsync();
        await Expect(billing).ToHaveAttributeAsync("data-highlighted", "");
        await billing.ClickAsync();
        await Expect(log).ToHaveTextAsync("[Profile][Search emoji][Billing]");
        await Expect(input).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Command_dialog_opens_with_the_apps_shortcut_and_closes_when_an_item_runs()
    {
        await OpenPrimitivesAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Command menu", Exact = true });
        var input = dialog.GetByRole(AriaRole.Combobox, new() { Name = "Command menu", Exact = true });
        await Expect(dialog).ToBeHiddenAsync();

        await Page.Locator("body").ClickAsync(new() { Position = new() { X = 5, Y = 5 } });
        await Page.Keyboard.PressAsync("Control+k");
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(input).ToBeFocusedAsync();

        await input.FillAsync("night");
        await Expect(dialog.Locator("[role=option]:not([hidden])")).ToHaveTextAsync(["Dark theme"]);
        await Expect(dialog.GetByRole(AriaRole.Group, new() { Name = "Navigation" })).ToBeHiddenAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(Page.Locator("#command-log")).ToHaveTextAsync("[Dark theme]");

        // Opened again, the search starts empty; Escape closes it.
        await Page.ClickAsync("#open-command-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(input).ToHaveValueAsync("");
        await Expect(dialog.Locator("[role=option]:not([hidden])")).ToHaveCountAsync(4);
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
    }

    [Fact]
    public async Task MultiCombobox_toggles_options_from_the_keyboard_and_keeps_the_list_open()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Languages", Exact = true });
        var list = Page.Locator("#" + await input.GetAttributeAsync("aria-controls"));
        var highlighted = list.Locator("[role=option][data-highlighted]");
        var chips = Page.Locator("#multi-combobox-demo .ui-chip");
        var state = Page.Locator("#multi-combobox-state");

        await Expect(list).ToHaveAttributeAsync("aria-multiselectable", "true");
        await Expect(chips).ToHaveTextAsync(["C#×"]);

        await input.FocusAsync();
        await Page.Keyboard.TypeAsync("ru");
        await Expect(list).ToBeVisibleAsync();
        await Expect(highlighted).ToHaveTextAsync("Rust");
        await Page.Keyboard.PressAsync("Enter");

        // The pick empties the input, keeps the list open on all options and the picked one highlighted.
        await Expect(state).ToHaveTextAsync("cs,rs");
        await Expect(input).ToHaveValueAsync("");
        await Expect(input).ToBeFocusedAsync();
        await Expect(list).ToBeVisibleAsync();
        await Expect(list.Locator("[role=option]")).ToHaveCountAsync(8);
        await Expect(highlighted).ToHaveTextAsync("Rust");
        await Expect(list.Locator("[role=option][aria-selected=true]")).ToHaveTextAsync(["C#", "Rust"]);
        await Expect(chips).ToHaveTextAsync(["C#×", "Rust×"]);

        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(state).ToHaveTextAsync("cs,rs,swift");

        // Enter on a selected option takes it out again.
        await Page.Keyboard.PressAsync("Enter");
        await Expect(state).ToHaveTextAsync("cs,rs");

        // Backspace in the empty input removes the last chip.
        await Page.Keyboard.PressAsync("Backspace");
        await Expect(state).ToHaveTextAsync("cs");
        await Expect(chips).ToHaveTextAsync(["C#×"]);
        await Expect(Page.Locator("#multi-combobox-log")).ToHaveTextAsync("[cs,rs][cs,rs,swift][cs,rs][cs]");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(list).ToBeHiddenAsync();
        await Expect(input).ToHaveAttributeAsync("aria-expanded", "false");
    }

    [Fact]
    public async Task MultiCombobox_picks_and_removes_with_the_pointer_and_submits_every_value()
    {
        await OpenPrimitivesAsync();
        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Languages", Exact = true });
        var list = Page.Locator("#" + await input.GetAttributeAsync("aria-controls"));
        var form = Page.Locator("#multi-combobox-form");
        var state = Page.Locator("#multi-combobox-state");

        await input.ClickAsync();
        await Expect(list).ToBeVisibleAsync();
        await list.GetByRole(AriaRole.Option, new() { Name = "Kotlin", Exact = true }).ClickAsync();
        await list.GetByRole(AriaRole.Option, new() { Name = "TypeScript", Exact = true }).ClickAsync();
        await Expect(state).ToHaveTextAsync("cs,kotlin,ts");
        await Expect(list).ToBeVisibleAsync();
        await Expect(input).ToBeFocusedAsync();
        Assert.Equal(["cs", "kotlin", "ts"], await form.EvaluateAsync<string[]>("f => new FormData(f).getAll('langs')"));

        // A press on a chip's text keeps the focus, the open list and the typed query.
        await Page.Keyboard.TypeAsync("ko");
        await Expect(list.Locator("[role=option]")).ToHaveTextAsync(["Kotlin"]);
        await Page.Locator("#multi-combobox-demo .ui-chip").First.ClickAsync(new() { Position = new() { X = 4, Y = 4 } });
        await Expect(input).ToBeFocusedAsync();
        await Expect(input).ToHaveValueAsync("ko");
        await Expect(list).ToBeVisibleAsync();

        // A press in the input itself still moves the caret.
        await input.ClickAsync(new() { Position = new() { X = 1, Y = 5 } });
        Assert.Equal(0, await input.EvaluateAsync<int>("i => i.selectionStart"));
        await Page.Keyboard.PressAsync("End");
        await Page.Keyboard.PressAsync("Backspace");
        await Page.Keyboard.PressAsync("Backspace");
        await Expect(input).ToHaveValueAsync("");
        await Expect(state).ToHaveTextAsync("cs,kotlin,ts");

        // A chip's remove button takes its value out and leaves the focus in the input.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Remove Kotlin", Exact = true }).ClickAsync();
        await Expect(state).ToHaveTextAsync("cs,ts");
        await Expect(input).ToBeFocusedAsync();
        Assert.Equal(["cs", "ts"], await form.EvaluateAsync<string[]>("f => new FormData(f).getAll('langs')"));

        await Page.ClickAsync("#multi-combobox-submit");
        await Expect(Page.Locator("#multi-combobox-submitted")).ToHaveTextAsync("[cs,ts]");
        await Expect(list).ToBeHiddenAsync();

        // A form reset puts the start values back; the hidden input is written a tick later, so wait for it.
        await Page.ClickAsync("#multi-combobox-reset");
        await Expect(state).ToHaveTextAsync("cs");
        Assert.Equal(["cs"], await form.EvaluateAsync<string[]>("f => new FormData(f).getAll('langs')"));
    }

    [Fact]
    public async Task Select_and_combobox_go_back_to_their_start_value_on_a_form_reset()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#size-trigger");
        var selectForm = Page.Locator("#select-form");
        await trigger.ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = "Large", Exact = true }).ClickAsync();
        await Expect(trigger).ToHaveTextAsync("Large");

        await Page.ClickAsync("#select-reset");
        await Expect(trigger).ToHaveTextAsync("Pick a size");
        Assert.Equal("", await selectForm.EvaluateAsync<string>("f => new FormData(f).get('size')"));
        Assert.False(await selectForm.EvaluateAsync<bool>("f => f.checkValidity()"));   // Required holds again

        var input = Page.GetByRole(AriaRole.Combobox, new() { Name = "Framework", Exact = true });
        var comboboxForm = Page.Locator("#combobox-form");
        await input.FillAsync("Qwik");
        await Page.ClickAsync("#combobox-submit");
        await Expect(Page.Locator("#combobox-submitted")).ToHaveTextAsync("[Qwik]");

        // The other form's reset leaves this one alone.
        await Page.ClickAsync("#select-reset");
        await Page.WaitForTimeoutAsync(100);
        await Expect(input).ToHaveValueAsync("Qwik");
        Assert.Equal("Qwik", await comboboxForm.EvaluateAsync<string>("f => new FormData(f).get('framework')"));

        // The browser empties the text at once; the hidden input is written a tick later, so wait for it.
        await Page.ClickAsync("#combobox-reset");
        await Expect(comboboxForm.Locator("input[name=framework]")).ToHaveValueAsync("");
        await Expect(input).ToHaveValueAsync("");
        Assert.Equal("", await comboboxForm.EvaluateAsync<string>("f => new FormData(f).get('framework')"));
        await Page.ClickAsync("#combobox-submit");
        await Expect(Page.Locator("#combobox-submitted")).ToHaveTextAsync("[]");

        // A reset from script works too, and so does the next pick.
        await trigger.ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = "Small", Exact = true }).ClickAsync();
        await selectForm.EvaluateAsync("f => f.reset()");
        await Expect(trigger).ToHaveTextAsync("Pick a size");
        await trigger.ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = "Medium", Exact = true }).ClickAsync();
        Assert.Equal("M", await selectForm.EvaluateAsync<string>("f => new FormData(f).get('size')"));
    }

    [Fact]
    public async Task Focus_scope_moves_traps_and_restores_focus()
    {
        await OpenPrimitivesAsync();
        var trigger = Page.Locator("#open-panel");
        await trigger.ClickAsync();
        await Expect(Page.Locator("#panel-first")).ToBeFocusedAsync();

        // The disabled button is skipped and Tab wraps round in both directions.
        await Page.Keyboard.PressAsync("Tab");
        await Expect(Page.Locator("#panel-last")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Tab");
        await Expect(Page.Locator("#panel-first")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Shift+Tab");
        await Expect(Page.Locator("#panel-last")).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("#focus-panel")).ToHaveCountAsync(0);
        await Expect(trigger).ToBeFocusedAsync();

        await trigger.ClickAsync();
        await Page.ClickAsync("#panel-last");
        await Expect(Page.Locator("#focus-panel")).ToHaveCountAsync(0);
        await Expect(trigger).ToBeFocusedAsync();
    }

    // Records, in window.toastExit, what happens to the given toast: when it turns closed (and whether it is inert then),
    // how long the animations it then runs last, and when it leaves the list. Times are performance.now() values.
    private const string RecordToastExit = """
        toast => {
            const list = toast.parentNode, exit = window.toastExit = {};
            new MutationObserver(records => {
                for (const r of records) {
                    if (r.type === 'attributes' && r.target === toast && toast.getAttribute('data-state') === 'closed' && exit.closedAt === undefined) {
                        exit.closedAt = performance.now();
                        exit.inert = toast.inert;
                        exit.duration = Math.max(0, ...toast.getAnimations({ subtree: true }).map(a => a.effect.getComputedTiming().endTime));
                    } else if (r.type === 'childList' && [...r.removedNodes].includes(toast)) {
                        exit.removedAt = performance.now();
                    }
                }
            }).observe(list, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-state'] });
        }
        """;

    [Fact]
    public async Task Animated_exit_keeps_the_node_until_its_animation_ends()
    {
        await OpenPrimitivesAsync();
        await Page.ClickAsync("#add-toast");
        await Page.ClickAsync("#add-toast");
        var toasts = Page.Locator("#toasts > li");
        await Expect(toasts).ToHaveCountAsync(2);
        await Expect(toasts.First).ToHaveAttributeAsync("data-state", "open");

        // The dismissed toast stays as closed (inert) while it fades, then leaves; the other is untouched. The fade
        // lasts 0.3 s, so polling for the closed state can miss it on a slow machine: a MutationObserver installed
        // before the click records what happens to the node instead, in order.
        await toasts.First.EvaluateAsync(RecordToastExit);
        await toasts.First.Locator(".dismiss").ClickAsync();
        await Expect(toasts).ToHaveCountAsync(1);
        await Expect(toasts.First).ToContainTextAsync("Toast 2");
        // Read as JSON: Playwright maps results only onto types with a parameterless constructor.
        var exit = JsonSerializer.Deserialize<ToastExit>(
            await Page.EvaluateAsync<string>("() => JSON.stringify(window.toastExit)"),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.True(exit.ClosedAt is not null && exit.Inert == true, $"closed and inert before it left: {exit}");
        Assert.True(exit.Duration >= 250, $"its exit animation ran (the theme's fade is 0.3 s): {exit}");
        // It stayed in the list until its animation had run (a few ms of slack: closedAt is taken just after the change).
        Assert.True(exit.RemovedAt - exit.ClosedAt >= exit.Duration - 20, $"removed only after its animation: {exit}");

        // Without a running animation (a style override turns it off) removal is immediate.
        await Page.AddStyleTagAsync(new() { Content = ".toast[data-state=closed] { animation: none !important; }" });
        await toasts.First.Locator(".dismiss").ClickAsync();
        await Expect(toasts).ToHaveCountAsync(0);
    }

    private sealed record ToastExit(double? ClosedAt, bool? Inert, double Duration, double? RemovedAt);
}
