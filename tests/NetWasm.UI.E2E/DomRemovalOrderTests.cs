using System.Text.Json;

namespace NetWasm.UI.E2E;

/// <summary>
/// How dom.mjs removes a batch's rows (Remove and RemoveRange ops), driven with raw ops on a second host of the repo's
/// dom.mjs. WebKit's host holds the rows that removals following each other name and does them last first; others do them as
/// they come. Both are run in every browser, by giving the host WebKit's navigator.vendor or another, and must leave the
/// same rows.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class DomRemovalOrderTests : PageTest
{
    private const string WebKit = "Apple Computer, Inc.";
    private const string Other = "Other";

    public DomRemovalOrderTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private sealed record Result(string[] Left, string[] Order, int Clears, string? Error, string[] After);

    // Builds a <ul> of 10 <li> (ids 2 to 11 for rows 0 to 9; the <ul> is 1; with `anchor`, a comment, 12, after them),
    // runs `prep` (JS with `ul` and `li(i)`), applies `ops` and then `after` (each op an array: its opcode, then numbers
    // as i32 and strings), and reports the rows left after each, the order the rows were removed in, the clears of the
    // <ul> (textContent), and the error the first batch threw. Opcodes of src/NetWasm.UI/Dom/Op.cs: CreateElement 1 (id,
    // tag), CreateAnchor 3 (id), AppendChild 9 (parent, child), Remove 11 (id), Mount 15 (id, selector; empty mounts into
    // the host's root), RemoveRange 20 (first, end).
    private async Task<Result> RunAsync(string vendor, object[][] ops, string prep = "", bool anchor = false, object[][]? after = null)
    {
        await Page.GotoAsync("/");
        await Page.Locator("#app main h1").WaitForAsync();
        var script = await File.ReadAllTextAsync(Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "dom.mjs"));
        await Page.RouteAsync("**/__test/dom.mjs", route => route.FulfillAsync(new() { Body = script, ContentType = "text/javascript" }));
        var json = await Page.EvaluateAsync<string>($$"""
            async ({ vendor, ops, after, anchor }) => {
              const dom = await import("/__test/dom.mjs");
              const encode = list => {
                const bytes = [];
                const i32 = v => bytes.push(v & 255, (v >> 8) & 255, (v >> 16) & 255, (v >> 24) & 255);
                for (const [code, ...args] of list) {
                  bytes.push(code);
                  for (const a of args) {
                    if (typeof a === "number") i32(a);
                    else { const b = new TextEncoder().encode(a); i32(b.length); bytes.push(...b); }
                  }
                }
                return new Uint8Array(bytes);
              };
              const root = document.body.appendChild(document.createElement("div"));
              Object.defineProperty(navigator, "vendor", { value: vendor, configurable: true });
              let host;
              try { host = dom.createDomHost({ root }); } finally { delete navigator.vendor; }
              const build = [[1, 1, "ul"]];
              for (let i = 0; i < 10; i++) build.push([1, i + 2, "li"], [9, 1, i + 2]);
              if (anchor) build.push([3, 12], [9, 1, 12]);
              build.push([15, 1, ""]);
              host.applyBatch(encode(build));
              const ul = root.firstChild;
              [...ul.children].forEach((e, i) => e.dataset.i = String(i));
              const li = i => ul.querySelector(`[data-i="${i}"]`);
              {{prep}}
              const keys = () => [...ul.childNodes].map(n => n.dataset?.i ?? "#");
              const order = [];
              let clears = 0;
              const removeChild = Node.prototype.removeChild;
              const text = Object.getOwnPropertyDescriptor(Node.prototype, "textContent");
              Node.prototype.removeChild = function (c) { if (c.dataset?.i) order.push(c.dataset.i); return removeChild.call(this, c); };
              Object.defineProperty(Node.prototype, "textContent", { ...text, set(v) { if (this === ul) clears++; text.set.call(this, v); } });
              let error = null;
              try { host.applyBatch(encode(ops)); }
              catch (e) { error = String(e?.message ?? e); }
              finally {
                Node.prototype.removeChild = removeChild;
                Object.defineProperty(Node.prototype, "textContent", text);
              }
              const left = keys();
              host.applyBatch(encode(after));
              const result = { left, order, clears, error, after: keys() };
              root.remove();
              return JSON.stringify(result);
            }
            """, new { vendor, ops, after = after ?? [], anchor });
        return JsonSerializer.Deserialize<Result>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static object[] Remove(int row) => [11, row + 2];

    private static object[] RemoveRange(int first, int end) => [20, first + 2, end + 2];

    [Fact]
    public async Task Single_rows_leave_last_first_in_webkit_and_first_first_elsewhere()
    {
        object[][] ops = [Remove(0), Remove(1), Remove(4), Remove(8)];

        var webkit = await RunAsync(WebKit, ops);
        var other = await RunAsync(Other, ops);

        Assert.Equal(["2", "3", "5", "6", "7", "9"], webkit.Left);
        Assert.Equal(["2", "3", "5", "6", "7", "9"], other.Left);
        Assert.Equal(["8", "4", "1", "0"], webkit.Order);
        Assert.Equal(["0", "1", "4", "8"], other.Order);
    }

    [Fact]
    public async Task A_run_leaves_after_the_rows_removed_before_it_and_last_first_in_webkit()
    {
        object[][] ops = [Remove(1), Remove(2), RemoveRange(4, 7), Remove(8)];

        var webkit = await RunAsync(WebKit, ops);
        var other = await RunAsync(Other, ops);

        Assert.Equal(["0", "3", "7", "9"], webkit.Left);
        Assert.Equal(["0", "3", "7", "9"], other.Left);
        Assert.Equal(["2", "1", "8", "6", "5", "4"], webkit.Order);
        Assert.Equal(["1", "2", "4", "5", "6", "8"], other.Order);
    }

    [Fact]
    public async Task A_row_removed_after_the_run_it_ends_still_leaves_after_that_run()
    {
        // As sent: rows 0-2, then row 3 (the run's end). Were row 3 to go first, the run would find its end gone and
        // remove nothing.
        object[][] ops = [RemoveRange(0, 3), Remove(3)];

        var webkit = await RunAsync(WebKit, ops);
        var other = await RunAsync(Other, ops);

        var expected = new[] { "4", "5", "6", "7", "8", "9" };
        Assert.Equal(expected, other.Left);
        Assert.Equal(expected, webkit.Left);
    }

    [Fact]
    public async Task A_run_whose_first_row_already_left_in_the_batch_still_removes_nothing()
    {
        // Row 0 goes, then the run from row 0 finds it detached and removes nothing: a held row goes before a run.
        object[][] ops = [Remove(0), RemoveRange(0, 3)];

        var webkit = await RunAsync(WebKit, ops);
        var other = await RunAsync(Other, ops);

        var expected = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" };
        Assert.Equal(expected, other.Left);
        Assert.Equal(expected, webkit.Left);
    }

    [Fact]
    public async Task A_run_whose_end_was_moved_before_it_or_out_of_the_list_removes_nothing()
    {
        foreach (var vendor in new[] { WebKit, Other })
        {
            var before = await RunAsync(vendor, [RemoveRange(2, 9)], prep: "ul.insertBefore(li(9), li(0));");
            Assert.Null(before.Error);
            Assert.Equal(["9", "0", "1", "2", "3", "4", "5", "6", "7", "8"], before.Left);

            var elsewhere = await RunAsync(vendor, [RemoveRange(2, 9)], prep: "document.body.appendChild(li(9));");
            Assert.Null(elsewhere.Error);
            Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "8"], elsewhere.Left);
        }
    }

    [Fact]
    public async Task A_list_that_is_its_parents_only_content_is_cleared_at_once_but_in_webkit()
    {
        // All 10 rows up to the anchor: one clear of the <ul> elsewhere; in WebKit, which renumbers <li> one by one
        // even then, the rows from the last.
        object[][] ops = [[20, 2, 12]];

        var webkit = await RunAsync(WebKit, ops, anchor: true);
        var other = await RunAsync(Other, ops, anchor: true);

        Assert.Equal(["#"], webkit.Left);
        Assert.Equal(["#"], other.Left);
        Assert.Equal(1, other.Clears);
        Assert.Equal(0, webkit.Clears);
        Assert.Equal(["9", "8", "7", "6", "5", "4", "3", "2", "1", "0"], webkit.Order);
    }

    [Fact]
    public async Task A_batch_that_throws_has_done_the_removals_before_it_and_keeps_none_for_the_next()
    {
        // Row 1 goes, then an unknown opcode throws; the next batch removes row 2 only.
        object[][] ops = [Remove(1), [250]];
        object[][] after = [Remove(2)];

        foreach (var vendor in new[] { WebKit, Other })
        {
            var result = await RunAsync(vendor, ops, after: after);
            Assert.Contains("unknown opcode 250", result.Error);
            Assert.Equal(["0", "2", "3", "4", "5", "6", "7", "8", "9"], result.Left);
            Assert.Equal(["0", "3", "4", "5", "6", "7", "8", "9"], result.After);
        }
    }

    // Page code that runs while a row is removed: a custom element in row `row` whose disconnectedCallback runs `body`.
    private static string WhenRowLeaves(int row, string body) => $$"""
        customElements.define("x-leave-{{row}}", class extends HTMLElement { disconnectedCallback() { {{body}} } });
        li({{row}}).appendChild(document.createElement("x-leave-{{row}}"));
        """;

    [Fact]
    public async Task A_row_that_page_code_removes_while_its_run_leaves_takes_no_other_row_with_it()
    {
        // Rows 4 to 8 go. The first removed takes its neighbour out itself: 8 takes 7 (last first), 4 takes 5 (first first).
        var prep = WhenRowLeaves(8, "li(7)?.remove();") + WhenRowLeaves(4, "li(5)?.remove();");
        foreach (var vendor in new[] { WebKit, Other })
        {
            var result = await RunAsync(vendor, [RemoveRange(4, 9)], prep);
            Assert.Null(result.Error);
            Assert.Equal(["0", "1", "2", "3", "9"], result.Left);
        }
    }

    [Fact]
    public async Task A_batch_that_page_code_applies_while_rows_leave_does_not_lose_the_others()
    {
        // Row 8's page code applies a batch of its own, which removes row 1, while the outer batch removes 4, 6 and 8.
        var prep = WhenRowLeaves(8, "host.applyBatch(encode([[11, 3]]));");
        foreach (var vendor in new[] { WebKit, Other })
        {
            var result = await RunAsync(vendor, [Remove(4), Remove(6), Remove(8)], prep);
            Assert.Null(result.Error);
            Assert.Equal(["0", "2", "3", "5", "7", "9"], result.Left);
        }
    }
}
