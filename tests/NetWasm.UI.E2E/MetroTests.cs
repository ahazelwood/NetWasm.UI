using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>samples/Metro: trains move, a closed station gives a forecast from the worker, and the address holds what is shown.</summary>
[Collection(AppCollection.Name)]
public sealed class MetroTests : PageTest
{
    private static readonly LocatorAssertionsToContainTextOptions Slow = new() { Timeout = 60_000 };

    public MetroTests(MetroServerFixture app) : base(app)
    {
    }

    private async Task OpenMetroAsync(string address)
    {
        await Page.GotoAsync(address);
        await Page.Locator("body[data-ready=true]").WaitForAsync();
    }

    private Task<string> PlacesAsync() =>
        Page.EvaluateAsync<string>("() => [...document.querySelectorAll('.train:not(.gone)')].map(t => t.getAttribute('transform')).join()");

    [Fact]
    public async Task Trains_move_while_it_plays_and_stand_still_when_paused()
    {
        await OpenMetroAsync("/?at=0812");
        var first = await PlacesAsync();
        Assert.NotEmpty(first);
        await Page.WaitForFunctionAsync("old => [...document.querySelectorAll('.train:not(.gone)')].map(t => t.getAttribute('transform')).join() !== old", first);

        await Page.ClickAsync("#play");
        await Expect(Page.Locator("#play")).ToHaveTextAsync("Play");
        var paused = await PlacesAsync();
        await Page.WaitForTimeoutAsync(300);
        Assert.Equal(paused, await PlacesAsync());
    }

    [Fact]
    public async Task Closing_a_station_streams_a_forecast_and_reopening_it_clears_it()
    {
        await OpenMetroAsync("/?station=central&at=0730");
        await Page.ClickAsync("#play");
        await Page.ClickAsync("#toggle-station");
        await Expect(Page.Locator("#closed-note")).ToBeVisibleAsync();
        // First that numbers arrive, then that all of them do: a forecast that hangs and a slow computer fail differently.
        await Expect(Page.Locator("#days")).ToContainTextAsync("simulated days", Slow);
        await Expect(Page.Locator("#status")).ToContainTextAsync("Central is closed. The delays are worked out.", Slow);
        await Expect(Page.Locator(".late-harbour")).ToContainTextAsync("late");
        await Expect(Page.Locator(".late-cross-city")).Not.ToContainTextAsync("until about");
        Assert.Contains("closed=central", Page.Url);

        await Page.ClickAsync("#toggle-station");
        await Expect(Page.Locator("#board li").First).ToBeVisibleAsync();
        await Expect(Page.Locator(".late-harbour")).ToHaveTextAsync("On time");
        await Expect(Page.Locator("#days")).ToHaveTextAsync("");
    }

    [Fact]
    public async Task A_link_opens_the_station_the_time_and_the_closed_stations()
    {
        await OpenMetroAsync("/?station=exchange&at=1745&closed=mint.weir&view=list");
        await Expect(Page.Locator("#station-name")).ToHaveTextAsync("Exchange");
        await Expect(Page.Locator("#clock")).ToContainTextAsync("17:4");
        await Expect(Page.Locator("#status")).ToContainTextAsync("Mint and Weir are closed.");
        await Expect(Page.Locator(".lines li.closed")).ToHaveCountAsync(2);
        await Expect(Page.Locator("#view-list")).ToHaveAttributeAsync("aria-pressed", "true");
    }

    [Fact]
    public async Task An_address_with_nonsense_opens_the_page_as_usual()
    {
        await OpenMetroAsync("/?station=nowhere&at=9999&closed=x..y&view=globe");
        await Expect(Page.Locator("#station-name")).ToHaveTextAsync("Central");
        await Expect(Page.Locator("#status")).ToContainTextAsync("All stations are open");
        await Expect(Page.Locator(".map")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Stations_are_chosen_with_the_keyboard_on_the_map_and_back_undoes_it()
    {
        await OpenMetroAsync("/");
        await Page.Locator("[data-station=museum]").FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Page.Locator("#station-name")).ToHaveTextAsync("Museum");
        await Page.Locator("[data-station=airport]").FocusAsync();
        await Page.Keyboard.PressAsync("Space");
        await Expect(Page.Locator("#station-name")).ToHaveTextAsync("Airport");
        await Page.GoBackAsync();
        await Expect(Page.Locator("#station-name")).ToHaveTextAsync("Museum");
    }

    [Fact]
    public async Task Search_finds_a_station_by_name_and_by_line()
    {
        await OpenMetroAsync("/");
        await Page.Keyboard.PressAsync("Control+k");
        await Expect(Page.Locator("#finder-input, .finder input")).ToBeFocusedAsync();
        await Page.Keyboard.TypeAsync("dock");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Page.Locator("#station-name")).ToHaveTextAsync("Docklands");

        // On a new page: the browser reports a closed dialog a moment late, and a search opened again before that closes too.
        await OpenMetroAsync("/");
        await Page.Keyboard.PressAsync("Control+k");
        await Expect(Page.Locator("#finder-input, .finder input")).ToBeFocusedAsync();
        await Page.Keyboard.TypeAsync("university line");
        await Expect(Page.Locator(".finder [role=option]:visible")).ToHaveCountAsync(7);
    }

    [Fact]
    public async Task The_list_closes_a_station_without_the_map()
    {
        await OpenMetroAsync("/?view=list");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Close Stadium" }).ClickAsync();
        await Expect(Page.Locator("#status")).ToContainTextAsync("Stadium is closed.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Reopen Stadium" }).ClickAsync();
        await Expect(Page.Locator("#status")).ToContainTextAsync("All stations are open");
    }

    [Fact]
    public async Task The_time_is_set_with_the_slider_and_by_dragging_the_chart()
    {
        await OpenMetroAsync("/?at=0600");
        await Page.ClickAsync("#play");
        await Page.Locator("#time").FocusAsync();
        await Page.Keyboard.PressAsync("End");
        await Expect(Page.Locator("#clock")).ToHaveTextAsync("23:59");

        var box = (await Page.Locator(".chart").BoundingBoxAsync())!;
        await Page.Mouse.MoveAsync(box.X + 5, box.Y + 20);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(box.X + box.Width * 0.3684f, box.Y - 200);
        await Page.Mouse.UpAsync();
        await Expect(Page.Locator("#clock")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("11:5|12:0"));
        await Page.WaitForFunctionAsync("() => /at=1[12]/.test(location.search)");
    }

    [Fact]
    public async Task It_starts_paused_for_people_who_asked_for_less_motion()
    {
        await Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await OpenMetroAsync("/");
        await Expect(Page.Locator("#play")).ToHaveTextAsync("Play");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/?view=list")]
    public async Task Nothing_sticks_out_on_a_phone(string address)
    {
        await Page.SetViewportSizeAsync(375, 812);
        await OpenMetroAsync(address);
        Assert.Equal(375, await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
    }
}
