using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Controls that follow their form's reset in a real browser (the Form reset section of samples/Primitives, built in C#).</summary>
[Collection(AppCollection.Name)]
public sealed class FormResetTests : PageTest
{
    public FormResetTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private ILocator Log => Page.Locator("#fr-log");

    private ILocator Stars(string id) => Page.Locator($"#{id} .value");

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#form-reset-demo").WaitForAsync();
        foreach (var id in new[] { "fr-stars", "fr-outside", "fr-other-stars" })
        {
            await Page.Locator($"#{id}-more").ClickAsync();
            await Expect(Stars(id)).ToHaveTextAsync("4");
        }
    }

    private async Task ExpectOnlyTheFormsControlsWereResetAsync()
    {
        await Expect(Log).ToHaveTextAsync("fr-stars\nfr-outside\n");
        await Expect(Stars("fr-stars")).ToHaveTextAsync("3");
        await Expect(Stars("fr-outside")).ToHaveTextAsync("3");
        await Expect(Stars("fr-other-stars")).ToHaveTextAsync("4");
    }

    [Fact]
    public async Task A_reset_button_resets_the_controls_of_its_form()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#fr-text").FillAsync("typed");

        await Page.Locator("#fr-reset").ClickAsync();

        await ExpectOnlyTheFormsControlsWereResetAsync();
        await Expect(Page.Locator("#fr-text")).ToHaveValueAsync("start");
        // What a submit would send agrees with what the page shows.
        Assert.Equal("3", await Page.EvaluateAsync<string>("() => new FormData(document.querySelector('#fr-form')).get('fr-stars')"));
    }

    [Fact]
    public async Task A_reset_made_by_a_handler_counts_too()
    {
        await OpenPrimitivesAsync();

        // form.reset() then runs while the click's updates are applied.
        await Page.Locator("#fr-code").ClickAsync();

        await ExpectOnlyTheFormsControlsWereResetAsync();
    }

    [Fact]
    public async Task A_prevented_reset_does_not_count()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#fr-keep").ClickAsync();

        await Page.Locator("#fr-reset").ClickAsync();
        // The other form isn't kept: once its control was told, the first form's would have been too.
        await Page.EvaluateAsync("() => document.querySelector('#fr-other').reset()");

        await Expect(Log).ToHaveTextAsync("fr-other-stars\n");
        await Expect(Stars("fr-stars")).ToHaveTextAsync("4");
    }

    [Fact]
    public async Task A_reset_that_a_listener_on_the_form_stops_from_bubbling_still_counts()
    {
        await OpenPrimitivesAsync();
        await Page.EvaluateAsync("() => document.querySelector('#fr-form').addEventListener('reset', e => e.stopImmediatePropagation())");

        await Page.Locator("#fr-reset").ClickAsync();

        await ExpectOnlyTheFormsControlsWereResetAsync();
    }

    [Fact]
    public async Task A_removed_control_is_not_told()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#fr-hide").ClickAsync();
        await Expect(Page.Locator("#fr-stars")).ToHaveCountAsync(0);

        await Page.Locator("#fr-reset").ClickAsync();

        await Expect(Log).ToHaveTextAsync("fr-outside\n");
    }

    [Fact]
    public async Task A_control_tied_to_another_form_later_follows_that_one()
    {
        await OpenPrimitivesAsync();
        await Page.EvaluateAsync("() => document.querySelector('#fr-outside').setAttribute('form', 'fr-other')");

        await Page.Locator("#fr-reset").ClickAsync();
        await Expect(Log).ToHaveTextAsync("fr-stars\n");
        await Page.EvaluateAsync("() => document.querySelector('#fr-other').reset()");

        await Expect(Stars("fr-outside")).ToHaveTextAsync("3");
        await Expect(Stars("fr-other-stars")).ToHaveTextAsync("3");
    }

    [Fact]
    public async Task A_control_tied_to_no_form_is_not_told_as_the_browser_does_not_reset_it()
    {
        await OpenPrimitivesAsync();
        await Page.Locator("#fr-dangling-more").ClickAsync();
        Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('#fr-dangling').form === null"));

        await Page.Locator("#fr-reset").ClickAsync();

        await ExpectOnlyTheFormsControlsWereResetAsync();
        await Expect(Stars("fr-dangling")).ToHaveTextAsync("4");
    }

    [Fact]
    public async Task A_form_hears_of_its_own_reset_also_with_a_control_called_form()
    {
        await OpenPrimitivesAsync();
        Assert.Equal("INPUT", await Page.EvaluateAsync<string>("() => document.querySelector('#fr-self').form.tagName"));

        await Page.EvaluateAsync("() => document.querySelector('#fr-self').reset()");

        await Expect(Log).ToHaveTextAsync("fr-self\n");
    }

    [Fact]
    public async Task An_app_that_uses_it_has_the_module()
    {
        // The counterpart of FormResetBundleTests.
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();

        Assert.Contains("onFormReset", page, StringComparison.Ordinal);
    }
}

/// <summary>An app that doesn't use it carries nothing of the module (Counter declares it).</summary>
public sealed class FormResetBundleTests : PageTest
{
    public FormResetBundleTests(AppServerFixture app) : base(app)
    {
    }

    [Fact]
    public async Task An_app_that_does_not_use_it_does_not_have_the_module()
    {
        var page = await (await Page.APIRequest.GetAsync("/browser/netwasm.page.mjs")).TextAsync();
        var interop = await (await Page.APIRequest.GetAsync("/browser/interop.json")).TextAsync();

        Assert.DoesNotContain("onFormReset", page, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(interop);
        foreach (var import in json.RootElement.GetProperty("imports").EnumerateArray())
        {
            Assert.NotEqual("nwui.formreset", import.GetProperty("module").GetString());
        }
    }
}
