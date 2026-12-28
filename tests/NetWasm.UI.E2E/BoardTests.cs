using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>samples/Board: [Reactive] classes in @code, SignalList and SignalDictionary properties, [Computed] and an [EditModel], beside their source.</summary>
[Collection(AppCollection.Name)]
public sealed class BoardTests : PageTest
{
    public BoardTests(BoardServerFixture app) : base(app)
    {
    }

    private async Task OpenBoardAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#board .lane").First.WaitForAsync();
    }

    private ILocator Lane(int i) => Page.Locator("#board .lane").Nth(i);

    private ILocator Cards(int lane) => Lane(lane).Locator("li.card .card-title");

    [Fact]
    public async Task Adding_and_moving_cards_updates_the_lanes_and_counts()
    {
        await OpenBoardAsync();
        await Expect(Cards(0)).ToHaveTextAsync(["Write the spec", "Sketch the screens", "Pick a name"]);
        await Expect(Lane(1).Locator(".count")).ToHaveTextAsync("0 / 2");

        await Page.Locator("#card-title").FillAsync("Ship it");
        await Page.Locator("#card-add").ClickAsync();
        await Expect(Cards(0)).ToHaveCountAsync(4);
        await Expect(Cards(0).Last).ToHaveTextAsync("Ship it");
        await Expect(Page.Locator("#card-title")).ToHaveValueAsync("");
        await Expect(Page.Locator("#card-add")).ToBeDisabledAsync();

        // The same row element moves to the next lane (its node is kept, not rebuilt).
        await Page.EvaluateAsync("() => { window.movedRow = document.querySelectorAll('#board .lane')[0].querySelector('li.card'); }");
        await Lane(0).Locator("li.card").First.Locator(".right").ClickAsync();
        await Expect(Cards(0)).ToHaveTextAsync(["Sketch the screens", "Pick a name", "Ship it"]);
        await Expect(Cards(1)).ToHaveTextAsync(["Write the spec"]);
        await Expect(Lane(1).Locator(".count")).ToHaveTextAsync("1 / 2");
        Assert.Equal("Write the spec", await Page.EvaluateAsync<string>("() => window.movedRow.querySelector('.card-title').textContent"));

        await Lane(1).Locator("li.card").First.Locator(".right").ClickAsync();
        await Expect(Cards(2)).ToHaveTextAsync(["Write the spec"]);
        await Expect(Lane(2).Locator("li.card").First.Locator(".right")).ToBeDisabledAsync();   // already in the last lane
        await Expect(Cards(2)).ToHaveTextAsync(["Write the spec"]);
        await Expect(Lane(0).Locator("li.card").First.Locator(".left")).ToBeDisabledAsync();    // already in the first lane
        await Expect(Cards(0)).ToHaveCountAsync(3);
    }

    [Fact]
    public async Task A_cards_checkbox_is_bound_to_its_reactive_property()
    {
        await OpenBoardAsync();
        var card = Lane(0).Locator("li.card").First;
        await Expect(card).ToHaveClassAsync("card");

        await Expect(Page.Locator("#done-count")).ToHaveTextAsync("0 of 3 done");
        await card.Locator("input.done").CheckAsync();
        await Expect(card).ToHaveClassAsync("card done");
        await Expect(Page.Locator("#done-count")).ToHaveTextAsync("1 of 3 done");   // [Computed] over every lane

        // The bound property stays with the card when it moves.
        await card.Locator(".right").ClickAsync();
        var moved = Lane(1).Locator("li.card").First;
        await Expect(moved).ToHaveClassAsync("card done");
        await Expect(moved.Locator("input.done")).ToBeCheckedAsync();

        await moved.Locator("input.done").UncheckAsync();
        await Expect(moved).ToHaveClassAsync("card");
    }

    [Fact]
    public async Task Editing_another_card_rebinds_the_editor()
    {
        await OpenBoardAsync();
        await Lane(0).Locator("li.card").Nth(0).Locator(".edit").ClickAsync();
        await Page.Locator("#edit-title").FillAsync("changed but not saved");

        await Lane(0).Locator("li.card").Nth(1).Locator(".edit").ClickAsync();

        await Expect(Page.Locator("#edit-title")).ToHaveValueAsync("Sketch the screens");
        await Expect(Page.Locator("#card-editor .changes")).ToHaveTextAsync("No changes");
        await Expect(Cards(0).First).ToHaveTextAsync("Write the spec");
    }

    [Fact]
    public async Task The_editor_tracks_changes_saves_and_reverts()
    {
        await OpenBoardAsync();
        var editor = Page.Locator("#card-editor");
        await Expect(editor).ToHaveCountAsync(0);

        await Lane(0).Locator("li.card").First.Locator(".edit").ClickAsync();
        await Expect(Page.Locator("#edit-title")).ToHaveValueAsync("Write the spec");
        await Expect(editor.Locator(".changes")).ToHaveTextAsync("No changes");
        await Expect(Page.Locator("#edit-save")).ToBeDisabledAsync();

        await Page.Locator("#edit-title").FillAsync("Write the full spec");
        await Expect(editor.Locator(".changes")).ToHaveTextAsync("Changed: Title");
        await Expect(Cards(0).First).ToHaveTextAsync("Write the spec");   // the card itself waits for Save

        await Page.Locator("#edit-notes").FillAsync("two pages");
        await Expect(editor.Locator(".changes")).ToHaveTextAsync("Changed: Title, Notes");
        await Page.Locator("#edit-revert").ClickAsync();
        await Expect(Page.Locator("#edit-title")).ToHaveValueAsync("Write the spec");
        await Expect(Page.Locator("#edit-notes")).ToHaveValueAsync("");
        await Expect(editor.Locator(".changes")).ToHaveTextAsync("No changes");

        await Page.Locator("#edit-title").FillAsync("Write the full spec");
        await Page.Locator("#edit-save").ClickAsync();
        await Expect(Cards(0).First).ToHaveTextAsync("Write the full spec");
        await Expect(editor.Locator(".changes")).ToHaveTextAsync("No changes");

        await Page.Locator("#edit-close").ClickAsync();
        await Expect(editor).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task The_page_shows_the_source_it_runs()
    {
        await OpenBoardAsync();
        var sources = Page.Locator(".sources .code");
        await Expect(sources).ToHaveCountAsync(2);
        await Expect(sources.Nth(0).Locator(".code-caption")).ToHaveTextAsync("BoardPage.nwui");
        await Expect(sources.Nth(0).Locator("pre")).ToContainTextAsync("[Reactive] public partial SignalList<Lane> Lanes { get; }");
        await Expect(sources.Nth(1).Locator(".code-caption")).ToHaveTextAsync("BoardModels.cs");
        await Expect(sources.Nth(1).Locator("pre")).ToContainTextAsync("[EditModel(typeof(CardDto))]");
    }
}
