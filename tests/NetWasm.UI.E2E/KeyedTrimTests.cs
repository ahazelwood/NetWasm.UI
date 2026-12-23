using System.Text.Json;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// A 10,000-row keyed list of <c>li</c> cut down to a few of its keys (the Primitives keyed trim demo): the rows that stay
/// keep their element and the focus, the order is right, and the rows that go leave the way each engine removes them
/// fastest: in WebKit last first, without the per-row renumbering that made this take 40 s; elsewhere first first.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class KeyedTrimTests : PageTest
{
    // Counts what the click's removals cost, the same in every run and on every machine, unlike a time (printed only).
    // WebKit renumbers every list item after a removed <li>, so there a removal costs the number of list items still after
    // it: "following" adds that up (capped at 100 per removal, so counting stays cheap), and "ranges" and "clears" count
    // the removals that take many <li> at once from the front, which renumber the same way. Firefox pays the other way,
    // for the rows before a removed one: "up" and "down" count removals of a row after or before the one removed last.
    private const string CountRemovals = """
        async sel => {
          const counts = { webkit: navigator.vendor === 'Apple Computer, Inc.' ? 1 : 0, removeChild: 0, following: 0, ranges: 0, clears: 0, up: 0, down: 0 };
          let last = null;
          const removeChild = Node.prototype.removeChild;
          const deleteContents = Range.prototype.deleteContents;
          const text = Object.getOwnPropertyDescriptor(Node.prototype, 'textContent');
          const hasItems = n => n?.querySelector?.(':scope > li') != null;
          Node.prototype.removeChild = function (c) {
            counts.removeChild++;
            if (c.localName === 'li') {
              const key = Number(c.dataset.key);
              if (last !== null) { if (key > last) counts.up++; else counts.down++; }
              last = key;
              let k = 0;
              for (let s = c.nextElementSibling; s && k < 100; s = s.nextElementSibling) if (s.localName === 'li') k++;
              counts.following += k;
            }
            return removeChild.call(this, c);
          };
          Range.prototype.deleteContents = function () {
            if (hasItems(this.commonAncestorContainer)) counts.ranges++;
            return deleteContents.call(this);
          };
          Object.defineProperty(Node.prototype, 'textContent', { ...text, set(v) { if (hasItems(this)) counts.clears++; text.set.call(this, v); } });
          const t0 = performance.now();
          try {
            document.querySelector(sel).click();
            // The click renders synchronously; the loop only guards against a later version that does not.
            for (let n = 0; document.querySelectorAll('#trim-rows li').length > 10 && n < 1000; n++) {
              await new Promise(r => setTimeout(r, 0));
            }
          } finally {
            Node.prototype.removeChild = removeChild;
            Range.prototype.deleteContents = deleteContents;
            Object.defineProperty(Node.prototype, 'textContent', text);
          }
          document.body.offsetHeight;
          counts.ms = Math.round(performance.now() - t0);
          return JSON.stringify(counts);
        }
        """;

    public KeyedTrimTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task FillAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        await Page.ClickAsync("#trim-fill");
        await Expect(Page.Locator("#trim-rows li")).ToHaveCountAsync(10_000, new() { Timeout = 60_000 });
    }

    private Task<string[]> KeysAsync() =>
        Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('#trim-rows li')].map(e => e.dataset.key)");

    private async Task<Dictionary<string, int>> ClickCountingAsync(string selector)
    {
        var json = await Page.EvaluateAsync<string>(CountRemovals, selector);
        Console.WriteLine($"KEYED-TRIM {AppServerFixture.BrowserName} {selector} {json}");
        return JsonSerializer.Deserialize<Dictionary<string, int>>(json)!;
    }

    // WebKit: no clear or Range over the <li> (they renumber item by item), at most `following` list items after the
    // removed ones in all (removed from the back, a row has only the rows that stay after it), and each removal before the
    // one removed last. Elsewhere: each removal after the one removed last, and a list that loses every row cleared at
    // once (`cleared`).
    private static void AssertRemovals(Dictionary<string, int> counts, int following, bool cleared = false)
    {
        // dom.mjs knows WebKit by its navigator.vendor: the WebKit run must be recognised, the others not.
        Assert.Equal(AppServerFixture.BrowserName == "webkit" ? 1 : 0, counts["webkit"]);
        if (counts["webkit"] == 1)
        {
            Assert.Equal(0, counts["ranges"] + counts["clears"]);
            Assert.InRange(counts["following"], 0, following);
            Assert.Equal(0, counts["up"]);
        }
        else
        {
            Assert.Equal(0, counts["down"]);
            Assert.Equal(cleared ? 1 : 0, counts["clears"]);
        }
    }

    [Fact]
    public async Task Rows_that_stay_keep_their_element_and_focus_and_the_rest_leave_in_the_engines_order()
    {
        await FillAsync();
        await Page.EvaluateAsync("() => { const e = document.querySelector('#trim-rows li[data-key=\"2\"]'); e.__kept = true; e.focus(); }");

        var counts = await ClickCountingAsync("#trim-keep-first");

        var keys = await KeysAsync();
        Assert.Equal(new[] { "1", "2", "3" }, keys);
        // The same element, still focused: it was neither built again nor moved out of the document.
        Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('#trim-rows li[data-key=\"2\"]').__kept === true"));
        Assert.Equal("2", await Page.EvaluateAsync<string>("() => document.activeElement?.dataset?.key"));
        // Row 0 and rows 4 to 9,999. In WebKit the last goes first, so only row 0 has rows
        // (the 3 that stay) after it; front to back, each of the 9,997 removals would count up to the cap.
        AssertRemovals(counts, following: 3);
    }

    [Fact]
    public async Task Survivors_spread_through_the_list_stay_in_order()
    {
        await FillAsync();
        var counts = await ClickCountingAsync("#trim-keep-spread");
        var keys = await KeysAsync();
        Assert.Equal(new[] { "0", "5000", "9999" }, keys);
        // In WebKit each leaving row has at most the 2 survivors after it (5,000 and 9,999).
        AssertRemovals(counts, following: 2 * 10_000);
    }

    [Fact]
    public async Task Survivors_that_move_and_a_new_row_end_in_the_new_order()
    {
        await FillAsync();
        await Page.EvaluateAsync("() => document.querySelector('#trim-rows li[data-key=\"5000\"]').__kept = true");
        var counts = await ClickCountingAsync("#trim-keep-mixed");
        var keys = await KeysAsync();
        Assert.Equal(new[] { "9999", "-1", "5000", "2" }, keys);
        Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('#trim-rows li[data-key=\"5000\"]').__kept === true"));
        // In WebKit each leaving row has at most the 3 survivors after it.
        AssertRemovals(counts, following: 3 * 10_000);
    }

    [Fact]
    public async Task A_list_with_no_surviving_key_leaves_at_once()
    {
        await FillAsync();
        var counts = await ClickCountingAsync("#trim-replace");
        var keys = await KeysAsync();
        Assert.Equal(new[] { "-1" }, keys);
        // One run: the whole list, its <ul>'s only content (a clear elsewhere; in WebKit from its end, with nothing after).
        AssertRemovals(counts, following: 0, cleared: true);
    }

    // Fills the guard list (20 rows between two static items of its <ul>), marks the static items and rows 1 to 3,
    // rearranges the list as `move` says, as other code could (a drag-sort library, say), then trims to 1, 2, 3.
    private async Task<List<string>> TrimRearrangedAsync(string move)
    {
        var errors = new List<string>();
        Page.PageError += (_, e) => errors.Add(e);
        // As PageTest counts them (it fails the test at the end too); here they fail on a line of their own.
        Page.Console += (_, m) => { if (m.Type == "error" && !m.Location.Contains("/favicon.ico", StringComparison.Ordinal)) errors.Add(m.Text); };
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        await Page.ClickAsync("#guard-fill");
        await Expect(Page.Locator("#guard-rows li[data-key]")).ToHaveCountAsync(20);
        await Page.EvaluateAsync("""
            move => {
              const ul = document.getElementById('guard-rows');
              for (const id of ['guard-before', 'guard-after', 'guard-elsewhere-static']) document.getElementById(id).__kept = true;
              for (const k of [1, 2, 3]) ul.querySelector(`li[data-key="${k}"]`).__kept = true;
              let end = ul.querySelector('li[data-key="19"]').nextSibling;
              while (end && end.nodeType !== 8) end = end.nextSibling;
              if (!end) throw new Error('no end marker after the last row');
              if (move === 'before-run') ul.insertBefore(end, ul.querySelector('li[data-key="4"]'));
              else if (move === 'other-parent') document.getElementById('guard-elsewhere').appendChild(end);
              else if (move === 'survivor') ul.insertBefore(ul.querySelector('li[data-key="2"]'), ul.querySelector('li[data-key="10"]'));
              else ul.querySelector('li[data-key="4"]').remove();
            }
            """, move);
        // The click renders synchronously, so the trim is done (or has thrown) when it returns.
        await Page.EvaluateAsync("() => document.getElementById('guard-trim').click()");
        return errors;
    }

    private async Task AssertNothingOutsideTheListRemovedAsync()
    {
        // The static items, in the list's <ul> and elsewhere, and the rows that stay: all still there, the same elements.
        // Awaited into a local first: an array literal next to an await would bind to the ReadOnlySpan overload (CS4007).
        var kept = await Page.EvaluateAsync<bool[]>("""
            () => ['#guard-before', '#guard-after', '#guard-elsewhere-static', '#guard-rows li[data-key="1"]',
                   '#guard-rows li[data-key="2"]', '#guard-rows li[data-key="3"]'].map(s => document.querySelector(s)?.__kept === true)
            """);
        Assert.Equal(new[] { true, true, true, true, true, true }, kept);
    }

    // Each leaving row goes by itself, so whatever other code moved, the rows that leave are gone, and only those.
    [Theory]
    [InlineData("before-run", "1,2,3")]     // the list's end marker, before row 4
    [InlineData("other-parent", "1,2,3")]   // the list's end marker, in another element
    [InlineData("survivor", "1,3,2")]       // row 2, which stays, among rows that leave
    [InlineData("removed-row", "1,2,3")]    // row 4 already gone
    public async Task A_trim_of_a_list_other_code_rearranged_removes_the_rows_that_leave_and_only_those(string move, string rows)
    {
        var errors = await TrimRearrangedAsync(move);
        Assert.Empty(errors);
        await AssertNothingOutsideTheListRemovedAsync();
        var items = await Page.EvaluateAsync<string>("() => [...document.querySelectorAll('#guard-rows li')].map(e => e.dataset.key ?? e.id).join()");
        Assert.Equal($"guard-before,{rows},guard-after", items);
    }
}
