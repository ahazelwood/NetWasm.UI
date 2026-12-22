using System.Text.Json;
using Microsoft.Playwright;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Focus, the caret, an IME composition, ARIA state and scrolling across keyed moves (samples/Primitives,
/// FocusMoveDemo). Each case runs three ways: with the browser's own Element.moveBefore (where it has one), without
/// it, and with a moveBefore that refuses every move, which is the path dom.mjs takes when moveBefore throws.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class FocusMoveTests : PageTest
{
    private const string Target = "row03";

    private readonly ITestOutputHelper output;

    public FocusMoveTests(PrimitivesServerFixture app, ITestOutputHelper output) : base(app) => this.output = output;

    public enum Mode
    {
        Native,
        Without,
        Refused,
    }

    public static TheoryData<Mode> Modes => new() { Mode.Native, Mode.Without, Mode.Refused };

    public static TheoryData<Mode, string> ModesAndElements
    {
        get
        {
            var data = new TheoryData<Mode, string>();
            foreach (var mode in new[] { Mode.Native, Mode.Without, Mode.Refused })
            {
                foreach (var element in new[] { "in-", "btn-", "inner-" })
                {
                    data.Add(mode, element);
                }
            }

            return data;
        }
    }

    // The commands, in the order the tests run them: each moves the target, and the last also removes a row.
    private static readonly string[] Commands = ["down", "up", "first", "last", "shuffle", "down", "move-remove"];

    [Theory]
    [MemberData(nameof(ModesAndElements))]
    public async Task A_focused_element_in_a_moved_row_keeps_focus_with_no_focus_events(Mode mode, string element)
    {
        var expected = await OpenDemoAsync(mode);
        await FocusAsync("#" + element + Target);

        foreach (var command in Commands)
        {
            await RunAsync(command, expected);
            Assert.True(await IsStillFocusedAsync(), $"{command}: focus moved to {await ActiveIdAsync()}");
        }

        // The element was never taken out of the page: no blur, no focus, no focusout, no focusin, and nothing
        // called focus() to put it back.
        Assert.Empty(await EventsAsync());
        Assert.Empty(await FocusCallsAsync());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task The_caret_selection_and_text_of_a_focused_input_survive_moves(Mode mode)
    {
        var expected = await OpenDemoAsync(mode);
        var input = Page.Locator("#in-" + Target);
        await input.FocusAsync();
        await input.EvaluateAsync("e => e.setSelectionRange(e.value.length, e.value.length)");
        await Page.Keyboard.TypeAsync("xyz");
        await input.EvaluateAsync("e => e.setSelectionRange(2, 6, 'backward')");
        await RecordAsync();

        foreach (var command in Commands)
        {
            await RunAsync(command, expected);
            Assert.Equal("row03xyz", await input.InputValueAsync());
            Assert.Equal(
                "2 6 backward",
                await input.EvaluateAsync<string>("e => `${e.selectionStart} ${e.selectionEnd} ${e.selectionDirection}`"));
        }

        Assert.True(await IsStillFocusedAsync());
        Assert.Empty(await EventsAsync());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task A_row_that_moves_while_focus_is_elsewhere_does_not_take_focus(Mode mode)
    {
        var expected = await OpenDemoAsync(mode);

        // Focus outside the list, then on another row that the commands move around (and the shuffle moves too).
        foreach (var focused in new[] { "#fm-outside", "#in-row05" })
        {
            await FocusAsync(focused);
            foreach (var command in Commands[..^1])
            {
                await RunAsync(command, expected);
                Assert.True(await IsStillFocusedAsync(), $"{command}: focus moved to {await ActiveIdAsync()}");
            }
        }

        Assert.Empty(await EventsAsync());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Aria_activedescendant_and_aria_selected_survive_moves(Mode mode)
    {
        var expected = await OpenDemoAsync(mode);
        await FocusAsync("#fm-listbox");
        await Page.EvaluateAsync("() => { window.fmActive = document.getElementById('opt-row03'); }");

        foreach (var command in Commands)
        {
            await RunAsync(command, expected);
            Assert.True(await IsStillFocusedAsync());
            Assert.True(await Page.EvaluateAsync<bool>("""
                () => {
                  const box = document.getElementById('fm-listbox');
                  const active = document.getElementById(box.getAttribute('aria-activedescendant'));
                  const selected = box.querySelectorAll('[aria-selected=true]');
                  return active === window.fmActive && selected.length === 1 && selected[0] === active;
                }
                """), command);
        }

        Assert.Empty(await EventsAsync());
    }

    // Nothing in dom.mjs scrolls on a move: it calls no focus() (which would scroll to the element) and no
    // setSelectionRange (which scrolls in WebKit). What the engine itself does when a focused field moves is its own
    // and differs: Chromium's and Firefox's scroll anchoring may keep the field in view, and WebKit reveals the caret.
    // Those positions are written to the test output, not asserted.
    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Moving_the_focused_row_out_of_view_calls_nothing_that_scrolls(Mode mode)
    {
        var expected = await OpenDemoAsync(mode);
        await FocusAsync("#in-" + Target);
        await Page.EvaluateAsync("() => document.getElementById('in-row03').setSelectionRange(2, 2)");
        await RecordAsync();
        var before = await ScrollAsync();

        // Last puts the focused row below the list's 8em.
        await RunAsync("last", expected);
        Assert.True(await IsStillFocusedAsync());
        Assert.Empty(await FocusCallsAsync());
        Assert.Equal(0, await Page.EvaluateAsync<int>("() => window.fmSelectionCalls"));
        output.WriteLine($"{AppServerFixture.BrowserName} {mode} (native moveBefore: {await NativeMoveBeforeAsync()}): page and list scroll {string.Join(",", before)} -> {string.Join(",", await ScrollAsync())}");
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Rows_in_a_right_to_left_list_keep_focus_and_the_caret(Mode mode)
    {
        var expected = await OpenDemoAsync(mode);
        await Page.EvaluateAsync("() => document.getElementById('fm-dir').click()");
        await Expect(Page.Locator("#fm-rows")).ToHaveAttributeAsync("dir", "rtl");
        var input = Page.Locator("#in-" + Target);
        await input.FocusAsync();
        await input.EvaluateAsync("e => e.setSelectionRange(e.value.length, e.value.length)");
        await Page.Keyboard.InsertTextAsync("\u05e9\u05dc\u05d5\u05dd"); // Hebrew "shalom"
        await input.EvaluateAsync("e => e.setSelectionRange(3, 3)");
        await RecordAsync();

        foreach (var command in Commands)
        {
            await RunAsync(command, expected);
            Assert.Equal("rtl", await input.EvaluateAsync<string>("e => getComputedStyle(e).direction"));
            Assert.Equal("3 3", await input.EvaluateAsync<string>("e => `${e.selectionStart} ${e.selectionEnd}`"));
        }

        Assert.Equal("row03\u05e9\u05dc\u05d5\u05dd", await input.InputValueAsync());
        Assert.True(await IsStillFocusedAsync());
        Assert.Empty(await EventsAsync());
    }

    // An IME composition in the focused input runs on across moves: it is neither committed nor cancelled by one.
    // Only Chromium lets Playwright drive an IME (through CDP's Input.imeSetComposition); Firefox and WebKit have no
    // such hook, and a synthetic CompositionEvent does not start a real composition, so they run nothing here.
    [Theory]
    [MemberData(nameof(Modes))]
    public async Task An_ime_composition_in_a_moved_row_is_not_committed_or_cancelled(Mode mode)
    {
        if (AppServerFixture.BrowserName != "chromium")
        {
            return;
        }

        var expected = await OpenDemoAsync(mode);
        var input = Page.Locator("#in-" + Target);
        await input.FocusAsync();
        await input.EvaluateAsync("e => e.setSelectionRange(e.value.length, e.value.length)");
        var cdp = await Page.Context.NewCDPSessionAsync(Page);
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "\u304b", ["selectionStart"] = 1, ["selectionEnd"] = 1 });
        await Expect(input).ToHaveValueAsync("row03\u304b");
        await RecordAsync();

        foreach (var command in Commands)
        {
            await RunAsync(command, expected);
        }

        // Still composing: no compositionend yet, and the next IME step updates the same composition.
        Assert.Empty(await EventsAsync());
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "\u304b\u3093", ["selectionStart"] = 2, ["selectionEnd"] = 2 });
        await cdp.SendAsync("Input.insertText", new Dictionary<string, object> { ["text"] = "\u6f22" });
        await Expect(input).ToHaveValueAsync("row03\u6f22");
        // The same composition ends once, at the commit: no new one started.
        var composition = await CompositionEventsAsync();
        Assert.DoesNotContain("compositionstart:in-row03", composition);
        Assert.Equal("compositionend:in-row03", composition[^1]);
        Assert.Single(composition, e => e.StartsWith("compositionend", StringComparison.Ordinal));
        Assert.True(await IsStillFocusedAsync());
    }

    // A row that something else (a drag-and-drop script, say) has put in another parent, and that holds focus, moves
    // back into the list. Without moveBefore it has to leave the page for that: focus goes back on the same element
    // with preventScroll, and the caret is kept. The scroll positions the engines end at go to the test output.
    [Theory]
    [MemberData(nameof(Modes))]
    public async Task A_focused_row_moved_back_from_another_parent_gets_focus_back_with_preventScroll(Mode mode)
    {
        var expected = await OpenDemoAsync(mode);
        var input = Page.Locator("#in-" + Target);
        await input.FocusAsync();
        await input.EvaluateAsync("e => e.setSelectionRange(1, 3)");
        await Page.EvaluateAsync("""
            () => {
              const row = document.querySelector('#fm-rows > li[data-key=row03]');
              const elsewhere = document.createElement('div');
              elsewhere.id = 'fm-elsewhere';
              document.getElementById('fm-rows').after(elsewhere);
              const input = document.activeElement;
              elsewhere.append(row);
              input.focus();
              input.setSelectionRange(1, 3);
              const rows = document.getElementById('fm-rows');
              rows.scrollTop = rows.scrollHeight;
            }
            """);
        var before = await ScrollAsync();
        Assert.True(before[2] > 0);
        // Whether this engine keeps an input's selection when the input leaves the page and comes back (a throwaway
        // input, moved the way insertBefore moves the row).
        var survives = await Page.EvaluateAsync<bool>("""
            () => {
              const probe = document.createElement('input');
              probe.value = 'abcd';
              document.body.append(probe);
              probe.setSelectionRange(1, 3);
              const box = document.createElement('div');
              document.body.append(box);
              box.append(probe);
              const kept = probe.selectionStart === 1 && probe.selectionEnd === 3;
              box.remove();
              return kept;
            }
            """);
        await RecordAsync();

        // First puts row03 back at the top of the list, which is scrolled to its end.
        await RunAsync("first", expected);
        Assert.True(await IsStillFocusedAsync());
        Assert.Equal("1 3", await input.EvaluateAsync<string>("e => `${e.selectionStart} ${e.selectionEnd}`"));
        Assert.Equal(0, await Page.Locator("#fm-elsewhere > *").CountAsync());
        output.WriteLine($"{AppServerFixture.BrowserName} {mode} (native moveBefore: {await NativeMoveBeforeAsync()}): page and list scroll {string.Join(",", before)} -> {string.Join(",", await ScrollAsync())}, focus() calls [{string.Join(", ", await FocusCallsAsync())}], setSelectionRange calls {await Page.EvaluateAsync<int>("() => window.fmSelectionCalls")}");

        // With moveBefore the row moves with its focus: nothing fires and nothing is called.
        var events = await EventsAsync();
        if (mode == Mode.Native && await NativeMoveBeforeAsync())
        {
            Assert.Empty(events);
            Assert.Empty(await FocusCallsAsync());
        }
        else
        {
            // Each engine blurs an element that leaves the page, so focus is put back once, with preventScroll. What
            // fires is that blur (and focusout) and the focus (and focusin) that puts it back, each once.
            Assert.Equal(["in-row03 preventScroll"], await FocusCallsAsync());
            // The selection is set again only if the move lost it: WebKit scrolls a focused field into view on
            // setSelectionRange, preventScroll or not.
            var selectionCalls = await Page.EvaluateAsync<int>("() => window.fmSelectionCalls");
            Assert.True(
                selectionCalls == (survives ? 0 : 1),
                $"setSelectionRange was called {selectionCalls} time(s), though the selection {(survives ? "survived" : "did not survive")} the move");
            Assert.Subset(new HashSet<string> { "blur:in-row03", "focusout:in-row03", "focus:in-row03", "focusin:in-row03" }, events.ToHashSet());
            Assert.Contains("focus:in-row03", events);
            Assert.Equal(events.Count, events.Distinct().Count());
        }
    }

    // Opens the demo in the given mode, starts recording focus and composition events, and returns the order the
    // list should have, which RunAsync keeps in step with the page.
    private async Task<List<string>> OpenDemoAsync(Mode mode)
    {
        var setup = mode switch
        {
            Mode.Without => "delete Element.prototype.moveBefore; delete Document.prototype.moveBefore; delete DocumentFragment.prototype.moveBefore;",
            Mode.Refused => """
                for (const type of [Element, Document, DocumentFragment]) {
                  type.prototype.moveBefore = function () { throw new DOMException('refused for the test', 'HierarchyRequestError'); };
                }
                """,
            _ => string.Empty,
        };
        // Every focus() and setSelectionRange call is counted, so a test can tell what dom.mjs asked the browser to do.
        const string Spy = """
            (() => {
              window.fmFocusCalls = [];
              window.fmSelectionCalls = 0;
              const focus = HTMLElement.prototype.focus;
              HTMLElement.prototype.focus = function (options) {
                window.fmFocusCalls.push((this.id || this.nodeName) + (options?.preventScroll ? ' preventScroll' : ''));
                return focus.call(this, options);
              };
              const select = HTMLInputElement.prototype.setSelectionRange;
              HTMLInputElement.prototype.setSelectionRange = function (...args) {
                window.fmSelectionCalls++;
                return select.apply(this, args);
              };
            })();
            """;
        await Page.AddInitScriptAsync("window.fmNativeMoveBefore = typeof Element.prototype.moveBefore === 'function';" + Spy + setup);
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        await Page.ClickAsync("#fm-show");
        await Expect(Page.Locator("#fm-rows > li")).ToHaveCountAsync(20);
        await Page.EvaluateAsync("""
            () => {
              window.fmEvents = [];
              for (const type of ['focus', 'blur', 'focusin', 'focusout', 'compositionstart', 'compositionupdate', 'compositionend']) {
                document.addEventListener(type, e => window.fmEvents.push(type + ':' + (e.target.id || e.target.nodeName)), true);
              }
            }
            """);
        return Enumerable.Range(1, 20).Select(i => (i < 10 ? "row0" : "row") + i).ToList();
    }

    private async Task FocusAsync(string selector)
    {
        await Page.Locator(selector).FocusAsync();
        await RecordAsync();
    }

    // Remembers the focused element and clears the event log.
    private Task RecordAsync() =>
        Page.EvaluateAsync("() => { window.fmFocused = document.activeElement; window.fmEvents.length = 0; window.fmFocusCalls.length = 0; window.fmSelectionCalls = 0; }");

    // Clicks a command button from script, so the button does not take focus, and waits for both lists to show the
    // order expected, which is updated here by the same rule as the demo's.
    private async Task RunAsync(string command, List<string> expected)
    {
        Apply(command, expected);
        await Page.EvaluateAsync("id => document.getElementById(id).click()", "fm-" + command);
        await Page.WaitForFunctionAsync(
            """
            order => ['#fm-rows > li', '#fm-listbox > li'].every(sel =>
              JSON.stringify([...document.querySelectorAll(sel)].map(e => e.dataset.key ?? e.id.slice(4))) === order)
            """,
            JsonSerializer.Serialize(expected));
    }

    private static void Apply(string command, List<string> list)
    {
        var at = list.IndexOf(Target);
        switch (command)
        {
            case "up": Move(list, at, at - 1); break;
            case "down": Move(list, at, at + 1); break;
            case "first": Move(list, at, 0); break;
            case "last": Move(list, at, list.Count - 1); break;
            case "shuffle":
                var next = new string[list.Count];
                for (var i = 0; i < list.Count; i++)
                {
                    next[i * 7 % list.Count] = list[i];
                }

                list.Clear();
                list.AddRange(next);
                break;
            case "move-remove":
                list.Remove(list[0] == Target ? list[1] : list[0]);
                list.Remove(Target);
                list.Add(Target);
                break;
            default: throw new ArgumentException(command);
        }
    }

    private static void Move(List<string> list, int from, int to)
    {
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(to, 0, list.Count), item);
    }

    private Task<bool> IsStillFocusedAsync() => Page.EvaluateAsync<bool>("() => document.activeElement === window.fmFocused");

    private Task<string?> ActiveIdAsync() => Page.EvaluateAsync<string?>("() => document.activeElement?.id || document.activeElement?.nodeName");

    // What must not fire during a move: focus events, and the compositionend that ends an IME composition.
    private async Task<List<string>> EventsAsync() =>
        (await LogAsync()).Where(e => !e.StartsWith("composition", StringComparison.Ordinal) || e.StartsWith("compositionend", StringComparison.Ordinal)).ToList();

    private async Task<List<string>> CompositionEventsAsync() =>
        (await LogAsync()).Where(e => e.StartsWith("composition", StringComparison.Ordinal)).ToList();

    private Task<string[]> LogAsync() => Page.EvaluateAsync<string[]>("() => window.fmEvents");

    // The page's scroll, then the list's.
    private Task<double[]> ScrollAsync() =>
        Page.EvaluateAsync<double[]>("() => [window.scrollX, window.scrollY, document.getElementById('fm-rows').scrollTop]");

    private async Task<List<string>> FocusCallsAsync() => (await Page.EvaluateAsync<string[]>("() => window.fmFocusCalls")).ToList();

    private Task<bool> NativeMoveBeforeAsync() => Page.EvaluateAsync<bool>("() => window.fmNativeMoveBefore");
}
