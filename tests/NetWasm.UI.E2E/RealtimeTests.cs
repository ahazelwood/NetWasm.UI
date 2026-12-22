using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// samples/Realtime in two browsers: each page holds one Server-Sent Events connection, the server publishes to both,
/// and a ChatMessage one page publishes reaches the other, but not its own connection.
/// </summary>
[Collection(RealtimeCollection.Name)]
public sealed class RealtimeTests(RealtimeServerFixture app) : PageTest(app)
{
    private static readonly HttpClient Http = new();

    [Fact]
    public async Task Events_from_the_server_and_from_another_browser_reach_subscribed_components()
    {
        await using var other = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl });
        other.SetDefaultTimeout(15_000);
        var alice = Page;
        var bob = await other.NewPageAsync();
        await alice.GotoAsync("/");
        await bob.GotoAsync("/");
        await alice.Locator("html[data-ready=true]").WaitForAsync();
        await bob.Locator("html[data-ready=true]").WaitForAsync();

        // Events sent before a page has connected are not delivered (at most once): announce until both have one.
        for (var i = 0; ; i++)
        {
            await AnnounceAsync("ping");
            await Task.Delay(250);
            if (await alice.Locator("#log").InnerTextAsync() is var a && a.Contains("[ping]", StringComparison.Ordinal)
                && (await bob.Locator("#log").InnerTextAsync()).Contains("[ping]", StringComparison.Ordinal))
            {
                break;
            }

            Assert.True(i < 60, "The pages did not connect.");
        }

        await alice.Locator("#name").FillAsync("alice");
        await alice.Locator("#text").FillAsync("hello bob");
        await alice.Locator("#send").ClickAsync();
        await Expect(bob.Locator("#log")).ToContainTextAsync("alice: hello bob");

        await bob.Locator("#name").FillAsync("bob");
        await bob.Locator("#text").FillAsync("hi alice");
        await bob.Locator("#send").ClickAsync();
        await Expect(alice.Locator("#log")).ToContainTextAsync("bob: hi alice");

        await AnnounceAsync("closing");
        await Expect(alice.Locator("#log")).ToContainTextAsync("[closing]");
        await Expect(bob.Locator("#log")).ToContainTextAsync("[closing]");

        // The sender's own connection is skipped: each page shows its own message once, the line it added itself.
        Assert.Equal(1, Count(await alice.Locator("#log").InnerTextAsync(), "alice: hello bob"));
        Assert.Equal(1, Count(await bob.Locator("#log").InnerTextAsync(), "bob: hi alice"));
    }

    [Fact]
    public async Task A_message_the_server_policy_refuses_is_not_delivered()
    {
        await Page.GotoAsync("/");
        await Page.Locator("html[data-ready=true]").WaitForAsync();
        AllowConsoleError("403");

        // Empty text: AllowClientPublish's policy refuses it with 403.
        await Page.Locator("#send").ClickAsync();
        await Expect(Page.Locator("#log")).ToContainTextAsync("(not sent: 403)");
    }

    private Task AnnounceAsync(string text) =>
        Http.PostAsync(App.BaseUrl + "/api/announce?text=" + Uri.EscapeDataString(text), null);

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}