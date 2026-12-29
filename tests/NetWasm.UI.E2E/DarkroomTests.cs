using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>samples/Darkroom: the workers edit what the canvas shows, undo brings it back, and photos open and save.</summary>
[Collection(AppCollection.Name)]
public sealed class DarkroomTests : PageTest
{
    public DarkroomTests(DarkroomServerFixture app) : base(app)
    {
    }

    // The color in the middle of the edited photo, as "r,g,b".
    private const string Middle =
        "() => { const c = document.querySelector('#after'); return [...c.getContext('2d').getImageData(c.width / 2, c.height / 2, 1, 1).data.slice(0, 3)].join(); }";

    private const string Changed = "old => (" + Middle + ")() !== old";
    private const string Same = "old => (" + Middle + ")() === old";

    private async Task<string> OpenPhotoAsync()
    {
        await Page.GotoAsync("/");
        await Expect(Page.Locator("#name")).ToHaveTextAsync("karystos.jpg, 1800 × 1099");
        // Drawn only after the workers have started.
        await Page.WaitForFunctionAsync("() => document.querySelector('.histogram .red').getAttribute('d').length > 20", null, new() { Timeout = 60_000 });
        return await Page.EvaluateAsync<string>(Middle);
    }

    // Drops a one-color PNG or a text file on the page.
    private Task DropAsync(string name, bool image) => Page.EvaluateAsync(
        """
        async ([name, image]) => {
          const canvas = Object.assign(document.createElement("canvas"), { width: 60, height: 40 });
          const context = canvas.getContext("2d");
          context.fillStyle = "rgb(200, 100, 50)";
          context.fillRect(0, 0, 60, 40);
          const blob = image ? await new Promise(done => canvas.toBlob(done, "image/png")) : new Blob(["not a photo"]);
          const data = new DataTransfer();
          data.items.add(new File([blob], name));
          document.body.dispatchEvent(new DragEvent("drop", { dataTransfer: data, bubbles: true, cancelable: true }));
        }
        """, new object[] { name, image });

    [Fact]
    public async Task A_look_changes_the_photo_and_undo_and_redo_follow()
    {
        var original = await OpenPhotoAsync();
        await Expect(Page.Locator("#undo")).ToBeDisabledAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Silver" }).ClickAsync();
        await Page.WaitForFunctionAsync(Changed, original);

        await Page.Keyboard.PressAsync("Control+z");
        await Page.WaitForFunctionAsync(Same, original);
        await Expect(Page.Locator("#undo")).ToBeDisabledAsync();
        await Page.Keyboard.PressAsync("Control+Shift+Z");
        await Page.WaitForFunctionAsync(Changed, original);
        await Expect(Page.Locator("#redo")).ToBeDisabledAsync();
    }

    [Fact]
    public async Task A_drag_of_a_slider_is_one_step_to_undo()
    {
        var original = await OpenPhotoAsync();
        var slider = Page.GetByLabel("Exposure");
        var box = (await slider.BoundingBoxAsync())!;
        await Page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(box.X + box.Width * 0.9f, box.Y + box.Height / 2, new() { Steps = 8 });
        await Page.Mouse.UpAsync();
        await Page.WaitForFunctionAsync(Changed, original);

        await Page.ClickAsync("#undo");
        await Expect(slider).ToHaveValueAsync("0");
        await Expect(Page.Locator("#undo")).ToBeDisabledAsync();
        await Page.WaitForFunctionAsync(Same, original);
    }

    [Fact]
    public async Task The_curve_moves_with_the_mouse_and_with_the_keyboard()
    {
        var original = await OpenPhotoAsync();
        var middle = Page.Locator(".curve [data-point='2']");
        await middle.FocusAsync();
        await Page.Keyboard.PressAsync("Shift+ArrowUp");
        await Expect(middle).ToHaveAttributeAsync("aria-valuenow", "138");
        await Page.WaitForFunctionAsync(Changed, original);

        var box = (await Page.Locator(".curve").BoundingBoxAsync())!;
        await Page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y - 50, new() { Steps = 4 });
        await Page.Mouse.UpAsync();
        await Expect(middle).ToHaveAttributeAsync("aria-valuenow", "255");
    }

    [Fact]
    public async Task The_divider_moves_with_the_keyboard()
    {
        await OpenPhotoAsync();
        await Page.Locator("#divider").FocusAsync();
        await Page.Keyboard.PressAsync("Home");
        await Expect(Page.Locator("#divider")).ToHaveValueAsync("0");
        Assert.Contains("--at:0%", await Page.Locator(".photo").GetAttributeAsync("style"));
    }

    [Fact]
    public async Task A_dropped_photo_opens_and_is_saved_in_its_own_size()
    {
        await OpenPhotoAsync();
        await DropAsync("beach.png", image: true);
        await Expect(Page.Locator("#name")).ToHaveTextAsync("beach.png, 60 × 40");
        await Page.WaitForFunctionAsync("() => (" + Middle + ")() === '200,100,50'");

        var download = await Page.RunAndWaitForDownloadAsync(() => Page.ClickAsync("#save"));
        Assert.Equal("beach-darkroom.jpg", download.SuggestedFilename);
        var bytes = await File.ReadAllBytesAsync((await download.PathAsync())!);
        Assert.Equal([0xFF, 0xD8], bytes[..2]);
        await Expect(Page.Locator("#save")).ToBeEnabledAsync();
    }

    [Fact]
    public async Task A_file_that_is_no_photo_says_so_and_keeps_the_open_one()
    {
        await OpenPhotoAsync();
        await DropAsync("notes.txt", image: false);
        await Expect(Page.Locator("#problem")).ToContainTextAsync("not a photo");
        await Expect(Page.Locator("#name")).ToContainTextAsync("karystos.jpg");
    }

    [Fact]
    public async Task The_photographer_is_named()
    {
        await Page.GotoAsync("/");
        await Expect(Page.Locator(".credit")).ToContainTextAsync("by Jebulon, Wikimedia Commons, CC0 1.0");
    }

    [Fact]
    public async Task Nothing_sticks_out_on_a_phone()
    {
        await Page.SetViewportSizeAsync(375, 812);
        await OpenPhotoAsync();
        Assert.Equal(375, await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
    }
}
