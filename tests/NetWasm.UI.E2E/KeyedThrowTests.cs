using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Keyed rows that throw as they are drawn, in a real browser (samples/Primitives' KeyedThrowDemo, mounted in
/// #keyed-throw): the row is left out, the others show the new list, and the next change draws it.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class KeyedThrowTests : PageTest
{
    public KeyedThrowTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task AssertRowsAsync(params string[] rows)
    {
        await Expect(Page.Locator("#throw-each li")).ToHaveTextAsync(rows);
        await Expect(Page.Locator("#throw-rows li")).ToHaveTextAsync(rows);
    }

    [Fact]
    public async Task A_row_that_throws_is_left_out_and_drawn_at_the_next_change()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#throw-add").ClickAsync();

        // New rows: 2 throws, in both lists.
        await AssertRowsAsync("1a", "3a");
        await Expect(Page.Locator("#throw-errors")).ToHaveTextAsync("row 2a;row 2a;");

        // New items for the rows that are there: 1 throws, and 2 is drawn at last.
        await Page.Locator("#throw-change").ClickAsync();
        await AssertRowsAsync("2b", "3b");
        await Expect(Page.Locator("#throw-errors")).ToHaveTextAsync("row 2a;row 2a;row 1b;row 1b;");

        await Page.Locator("#throw-fix").ClickAsync();
        await AssertRowsAsync("1b", "2b", "3b");
    }
}
