using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>samples/KeptPages in a real browser: refreshing a kept page, a table that changes, and what an element loses when it leaves the document, and gets back.</summary>
public sealed class KeptPagesTests : PageTest
{
    public KeptPagesTests(KeptPagesServerFixture app) : base(app)
    {
    }

    private Task<double> WindowTopAsync() => Page.EvaluateAsync<double>("() => scrollY");

    private Task ScrolledAsync(double top) => Page.WaitForFunctionAsync("y => Math.abs(scrollY - y) < 2", top);

    [Fact]
    public async Task The_scroll_position_comes_back_with_a_link_and_with_back()
    {
        await OpenAsync("/long");
        await Page.EvaluateAsync("() => new Promise(r => { document.querySelector('#box').scrollTop = 300; scrollTo(0, 1200); requestAnimationFrame(() => requestAnimationFrame(r)); })");
        await Page.EvaluateAsync("() => document.querySelector('nav a[href=\"/change\"]').click()");
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        Assert.Equal(0, await WindowTopAsync());

        await Nav("/report").ClickAsync();
        await Page.GoBackAsync();
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        await Page.GoBackAsync();
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        await ScrolledAsync(1200);
        Assert.Equal(300, await Page.EvaluateAsync<double>("() => document.querySelector('#box').scrollTop"));

        await Page.GoForwardAsync();
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        await Page.GoBackAsync();
        await ScrolledAsync(1200);
    }

    [Fact]
    public async Task Focus_goes_back_to_the_link_that_was_followed()
    {
        await OpenAsync("/long");
        await Page.Locator("#inside").FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        await Page.GoBackAsync();
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        await Expect(Page.Locator("#inside")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Focus_is_not_taken_from_an_element_that_has_it()
    {
        await OpenAsync("/long");
        await Page.Locator("#typed").FocusAsync();
        await Page.EvaluateAsync("() => document.querySelector('nav a[href=\"/change\"]').click()");
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        await Page.EvaluateAsync("() => { document.querySelector('#admin').focus(); history.back(); }");
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        await Expect(Page.Locator("#admin")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task A_portal_an_open_dialog_and_the_timer_go_and_come_back()
    {
        await OpenAsync("/long");
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        await Page.EvaluateAsync("() => { document.querySelector('nav a[href=\"/change\"]').click(); history.back(); }");
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        await Page.EvaluateAsync("() => document.querySelector('#open-dialog').click()");
        await Page.EvaluateAsync("() => document.querySelector('nav a[href=\"/change\"]').click()");
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        await Expect(Page.Locator("#toast")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#dialog")).ToHaveCountAsync(0);

        await Page.GoBackAsync();
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        await Page.WaitForFunctionAsync("() => document.querySelector('dialog:modal') !== null");
        var ticks = int.Parse((await Page.Locator("#ticks").TextContentAsync())!);
        await Page.WaitForFunctionAsync("n => Number(document.querySelector('#ticks').textContent) > n + 2", ticks);
    }

    private const string OnTop = "() => [...document.querySelectorAll(':is(dialog:modal, :popover-open)')].map(e => e.id).join()";

    // Opens one of the dialogs of /dialogs, leaves with a button in it, and comes back.
    private async Task OpenLeaveAndReturnAsync(string id, string button, string? wait = null)
    {
        await Page.Locator("#open-" + id).ClickAsync();
        await Page.WaitForFunctionAsync("id => (" + OnTop + ")() === id", id);
        await Page.Locator("#" + id + button).ClickAsync();
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        if (wait is not null)
        {
            await Expect(Page.Locator("#log")).ToContainTextAsync(wait);
        }

        await Page.GoBackAsync();

        // Written by OnActivated, which runs once the browser part has restored the page.
        await Expect(Page.Locator("#state")).ToContainTextAsync("Times you came back to it: ");
    }

    // An effect that opens and closes a <dialog> or a popover, and a <dialog> that is in the page only while it's open.
    [Theory]
    [InlineData("modal", "-close-go", null)]
    [InlineData("popover", "-close-go", null)]
    [InlineData("made", "-close-go", null)]
    [InlineData("modal", "-go-close", "Dialogs: closed while put aside")]
    [InlineData("popover", "-go-close", "Dialogs: closed while put aside")]
    [InlineData("made", "-go-close", "Dialogs: closed while put aside")]
    public async Task What_the_app_closed_as_or_after_the_page_left_stays_closed(string id, string button, string? wait)
    {
        await OpenAsync("/dialogs");
        await OpenLeaveAndReturnAsync(id, button, wait);
        Assert.Equal("", await Page.EvaluateAsync<string>(OnTop));
        await Expect(Page.Locator("#" + id)).ToBeHiddenAsync();

        // The page works as before: it isn't blocked, and the same one opens and closes.
        await Page.Locator("#open-" + id).ClickAsync();
        await Expect(Page.Locator("#" + id)).ToBeVisibleAsync();
        await Page.Locator("#" + id + "-close").ClickAsync();
        await Expect(Page.Locator("#" + id)).ToBeHiddenAsync();
    }

    [Theory]
    [InlineData("modal")]
    [InlineData("popover")]
    [InlineData("made")]
    public async Task What_is_still_open_comes_back_on_top_and_can_be_closed(string id)
    {
        await OpenAsync("/dialogs");
        await OpenLeaveAndReturnAsync(id, "-go");
        Assert.Equal(id, await Page.EvaluateAsync<string>(OnTop));
        await Page.Locator("#" + id + "-close").ClickAsync();
        await Expect(Page.Locator("#" + id)).ToBeHiddenAsync();
        Assert.Equal("", await Page.EvaluateAsync<string>(OnTop));
    }

    // keep.mjs itself, on a page with a box scrolled to 300 and an open <dialog>: the page leaves the document, steps run
    // while it's out or as it comes back, and what is then shown is reported.
    private async Task<string> KeepAsync(string steps)
    {
        await OpenAsync("/change");
        var script = await File.ReadAllTextAsync(Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "keep.mjs"));
        await Page.RouteAsync("**/__test/keep.mjs", route => route.FulfillAsync(new() { Body = script, ContentType = "text/javascript" }));
        return await Page.EvaluateAsync<string>($$"""
            async () => {
              const { keep } = await import("/__test/keep.mjs");
              const page = document.createElement("div");
              page.innerHTML = '<div class="b" style="height:100px;overflow:auto"><div style="height:1000px"></div></div><dialog>Hello</dialog>';
              const box = page.querySelector(".b"), dialog = page.querySelector("dialog");
              const enter = () => document.body.append(page);
              const leave = () => { keep(page, 0); page.remove(); };
              enter();
              dialog.showModal();
              box.scrollTop = 300;
              await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))); // the scroll event
              leave();
              {{steps}}
              return box.scrollTop + " " + dialog.open + " " + dialog.matches(":modal") + " " + Object.hasOwn(dialog, "showModal");
            }
            """);
    }

    [Fact]
    public async Task A_page_left_again_before_it_is_back_in_the_document_keeps_its_scroll_position_and_dialog() =>
        Assert.Equal("300 true true false", await KeepAsync("keep(page, 0); enter(); keep(page, 1);"));

    [Theory]
    // An effect opens it once more as the page comes back.
    [InlineData("enter(); dialog.showModal(); keep(page, 1);")]
    // Closed while the page was away, and opened again as it comes back.
    [InlineData("dialog.close(); enter(); dialog.showModal(); keep(page, 1);")]
    // Both while the page was away, on a page that runs while hidden.
    [InlineData("dialog.close(); dialog.showModal(); enter(); keep(page, 1);")]
    public async Task A_dialog_that_is_opened_again_is_shown_once_more(string steps) =>
        Assert.Equal("300 true true false", await KeepAsync(steps));

    [Fact]
    public async Task A_dialog_closed_after_it_was_opened_again_stays_closed() =>
        Assert.Equal("300 false false false", await KeepAsync("dialog.showModal(); dialog.close(); enter(); keep(page, 1);"));

    [Fact]
    public async Task A_dialog_closed_as_its_tab_goes_stays_closed()
    {
        await OpenAsync("/tabs");
        await Page.Locator("#tab-one").FillAsync("note");
        await Page.Locator("#open-one").ClickAsync();
        await Page.WaitForFunctionAsync("() => (" + OnTop + ")() === 'dialog-one'");
        await Page.Locator("#close-one").ClickAsync();
        await Expect(Page.Locator("#tab-two")).ToBeVisibleAsync();
        Assert.Equal("", await Page.EvaluateAsync<string>(OnTop));

        // This click also shows that nothing blocks the page.
        await Page.Locator("#show-one").ClickAsync();
        await Expect(Page.Locator("#tab-one")).ToHaveValueAsync("note");
        await Page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))");
        Assert.Equal("", await Page.EvaluateAsync<string>(OnTop));
        await Expect(Page.Locator("#dialog-one")).ToBeHiddenAsync();

        await Page.Locator("#open-one").ClickAsync();
        await Expect(Page.Locator("#dialog-one")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task The_timer_stands_still_while_hidden()
    {
        await OpenAsync("/long");
        await Page.WaitForFunctionAsync("() => Number(document.querySelector('#ticks').textContent) > 2");
        await Page.EvaluateAsync("() => { window.ticks = document.querySelector('#ticks'); document.querySelector('nav a[href=\"/change\"]').click(); }");
        await Expect(Page.Locator("#price")).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(600);
        var hidden = await Page.EvaluateAsync<string>("() => window.ticks.textContent");
        await Page.GoBackAsync();
        await Expect(Page.Locator("#toast")).ToBeVisibleAsync();
        var back = int.Parse((await Page.Locator("#ticks").TextContentAsync())!);
        Assert.InRange(back - int.Parse(hidden), 0, 8);
    }

    [Fact]
    public async Task Tabs_keep_what_was_typed_until_the_page_goes()
    {
        await OpenAsync("/tabs");
        await Page.Locator("#tab-one").FillAsync("typed");
        await Page.Locator("#show-two").ClickAsync();
        await Expect(Page.Locator("#tab-one")).ToHaveCountAsync(0);
        await Page.Locator("#show-one").ClickAsync();
        await Expect(Page.Locator("#tab-one")).ToHaveValueAsync("typed");

        await Nav("/").ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Orders");
        await Nav("/tabs").ClickAsync();
        await Expect(Page.Locator("#tab-one")).ToHaveValueAsync("");
    }

    [Theory]
    [InlineData("/", true, "kept when you leave")]
    [InlineData("/stock", true, "kept when you leave")]
    [InlineData("/report", true, "kept until the price changes")]
    [InlineData("/chat", true, "kept when you leave")]
    [InlineData("/long", true, "kept when you leave")]
    [InlineData("/tabs", false, "not kept when you leave")]
    [InlineData("/dialogs", true, "kept when you leave")]
    [InlineData("/change", false, "not kept when you leave")]
    public async Task The_marks_say_whether_a_page_is_kept(string path, bool kept, string mark)
    {
        await OpenAsync(path);
        await Expect(Nav(path).Locator("xpath=..").Locator(".mark")).ToHaveCountAsync(kept ? 0 : 1);
        await Expect(Page.Locator("#mark")).ToHaveTextAsync(mark);

        var name = await Page.Locator("#page").TextContentAsync();
        await Expect(Page.Locator("#state")).ToHaveTextAsync("You are looking at a new page.");
        await Nav(path == "/" ? "/stock" : "/").ClickAsync();
        await Expect(Page.Locator("#page")).Not.ToHaveTextAsync(name!);
        await Nav(path).ClickAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync(name!);
        await Expect(Page.Locator("#state")).ToHaveTextAsync(kept
            ? "You are looking at the page you left. Times you came back to it: 1."
            : "You are looking at a new page.");
    }

    // Types on the page, optionally raises the price elsewhere, and comes back.
    private async Task LeaveAndReturnAsync(string path, bool change)
    {
        await Nav("/change").ClickAsync();
        if (change)
        {
            await Page.Locator("#raise").ClickAsync();
        }

        await Nav(path).ClickAsync();
        await Expect(Page.Locator("#total")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_page_that_follows_the_data_loads_again_only_after_a_change()
    {
        await OpenAsync("/");
        await Page.Locator("#typed").FillAsync("note");
        await LeaveAndReturnAsync("/", change: false);
        await Expect(Page.Locator("#loads")).ToHaveTextAsync("1");
        await LeaveAndReturnAsync("/", change: true);
        await Expect(Page.Locator("#loads")).ToHaveTextAsync("2");
        await Expect(Page.Locator("#total")).ToHaveTextAsync("$105");
        await Expect(Page.Locator("#typed")).ToHaveValueAsync("note");
    }

    [Fact]
    public async Task A_page_can_load_again_on_every_return()
    {
        await OpenAsync("/stock");
        await Page.Locator("#typed").FillAsync("note");
        await Expect(Page.Locator("#loads")).ToHaveTextAsync("1");
        await LeaveAndReturnAsync("/stock", change: false);
        await Expect(Page.Locator("#loads")).ToHaveTextAsync("2");
        await LeaveAndReturnAsync("/stock", change: true);
        await Expect(Page.Locator("#total")).ToHaveTextAsync("$105");
        await Expect(Page.Locator("#typed")).ToHaveValueAsync("note");
    }

    [Fact]
    public async Task A_stale_page_is_built_again()
    {
        await OpenAsync("/report");
        await Page.Locator("#typed").FillAsync("note");
        await LeaveAndReturnAsync("/report", change: false);
        await Expect(Page.Locator("#typed")).ToHaveValueAsync("note");
        await LeaveAndReturnAsync("/report", change: true);
        await Expect(Page.Locator("#total")).ToHaveTextAsync("$105");
        await Expect(Page.Locator("#typed")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task Removing_the_kept_pages_builds_them_again()
    {
        await OpenAsync("/");
        await Page.Locator("#typed").FillAsync("note");
        await Nav("/change").ClickAsync();
        await Page.Locator("#remove").ClickAsync();
        await Expect(Page.Locator("#log")).ToContainTextAsync("Orders: thrown away");
        await Nav("/").ClickAsync();
        await Expect(Page.Locator("#typed")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task A_page_that_runs_while_hidden_misses_nothing()
    {
        await OpenAsync("/chat");
        await Nav("/change").ClickAsync();
        await Page.WaitForTimeoutAsync(1600);
        await Nav("/chat").ClickAsync();
        await Page.WaitForFunctionAsync("() => Number(document.querySelector('#seen').textContent) >= 3 && document.querySelector('#seen').textContent === document.querySelector('#sent').textContent");
    }

    [Fact]
    public async Task A_route_comes_and_goes_with_the_table_and_the_other_pages_stay()
    {
        await OpenAsync("/admin");
        await Expect(Page.Locator("#missing")).ToBeVisibleAsync();
        await Page.Locator("#admin").CheckAsync();
        await Expect(Page.Locator("#page")).ToHaveTextAsync("Admin");
        await Nav("/").ClickAsync();
        await Page.Locator("#typed").FillAsync("note");
        await Page.Locator("#admin").UncheckAsync();
        await Expect(Page.Locator("#typed")).ToHaveValueAsync("note");
        await Page.GoBackAsync();
        await Expect(Page.Locator("#missing")).ToBeVisibleAsync();
    }
}
