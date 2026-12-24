using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Model binders in a real browser (the Model binding section of samples/Primitives, built in C#).</summary>
[Collection(PrimitivesCollection.Name)]
public sealed class ModelBindingTests : PageTest
{
    public ModelBindingTests(PrimitivesServerFixture app) : base(app)
    {
    }

    private async Task OpenPrimitivesAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#model-demo").WaitForAsync();
    }

    [Fact]
    public async Task Select_shows_the_model_although_its_options_were_added_after_its_value()
    {
        await OpenPrimitivesAsync();
        var select = Page.Locator("#favourite");

        await Expect(select).ToHaveValueAsync("Banana");

        await select.SelectOptionAsync("Cherry");

        await Expect(Page.Locator("#favourite-picked")).ToHaveTextAsync("Cherry");
    }

    [Fact]
    public async Task Select_shows_the_model_when_its_options_arrive_in_a_later_update()
    {
        await OpenPrimitivesAsync();
        var select = Page.Locator("#late");

        await Expect(select.Locator("option")).ToHaveCountAsync(0);

        await Page.ClickAsync("#late-add");

        await Expect(select.Locator("option")).ToHaveCountAsync(3);
        await Expect(select).ToHaveValueAsync("Kiwi");
    }

    [Fact]
    public async Task Multiple_select_shows_and_writes_the_list()
    {
        await OpenPrimitivesAsync();
        var basket = Page.Locator("#basket");

        await Expect(basket).ToHaveValuesAsync(["Apple", "Cherry"]);

        await basket.SelectOptionAsync(["Banana", "Cherry"]);
        await Expect(Page.Locator("#basket-picked")).ToHaveTextAsync("Banana,Cherry");

        await Page.ClickAsync("#basket-clear");
        await Expect(basket).ToHaveValuesAsync(Array.Empty<string>());
        await Expect(Page.Locator("#basket-picked")).ToHaveTextAsync("");
    }

    [Fact]
    public async Task Trim_keeps_a_space_while_typing_and_trims_on_commit()
    {
        await OpenPrimitivesAsync();
        var input = Page.Locator("#trimmed");

        await input.PressSequentiallyAsync("Ada Lovelace ");

        await Expect(input).ToHaveValueAsync("Ada Lovelace ");
        await Expect(Page.Locator("#trimmed-value")).ToHaveTextAsync("[Ada Lovelace]");

        await input.PressAsync("Tab");

        await Expect(input).ToHaveValueAsync("Ada Lovelace");
    }

    [Fact]
    public async Task Contenteditable_writes_as_the_user_types_without_moving_the_caret()
    {
        await OpenPrimitivesAsync();
        var editable = Page.Locator("#editable");

        await Expect(editable).ToHaveTextAsync("Hello");

        await editable.ClickAsync();
        await Page.Keyboard.PressAsync("End");
        await Page.Keyboard.TypeAsync(" world");

        await Expect(editable).ToHaveTextAsync("Hello world");
        await Expect(Page.Locator("#editable-value")).ToHaveTextAsync("Hello world");

        await Page.ClickAsync("#editable-reset");

        await Expect(editable).ToHaveTextAsync("Reset");
    }

    // A new line is a <div> or <br> in the element (plaintext-only: a \n in Chrome, a <br> elsewhere), so reading
    // textContent ran the lines together. The value spans show a line break as \n.
    [Theory]
    [InlineData("editable", "Hello")]
    [InlineData("editable-rich", "One")]
    [InlineData("editable-quote", "Said")]
    public async Task A_line_typed_in_an_editable_element_is_a_line_break_in_the_model(string id, string initial)
    {
        await OpenPrimitivesAsync();
        var editable = Page.Locator("#" + id);
        await Expect(editable).ToHaveTextAsync(initial);

        await editable.ClickAsync();
        await Page.Keyboard.PressAsync("End");
        await Page.Keyboard.TypeAsync("a");
        await Page.Keyboard.PressAsync("Enter");
        await Page.Keyboard.TypeAsync("b");

        await Expect(Page.Locator("#" + id + "-value")).ToHaveTextAsync(initial + "a\\nb");

        // Another line after it, and the element left: the lines stay as typed.
        await Page.Keyboard.PressAsync("Enter");
        await Page.Keyboard.TypeAsync("c");
        await editable.BlurAsync();

        await Expect(Page.Locator("#" + id + "-value")).ToHaveTextAsync(initial + "a\\nb\\nc");
        Assert.Equal(initial + "a\nb\nc", await editable.EvaluateAsync<string>("e => e.innerText"));
    }

    [Fact]
    public async Task A_line_break_in_the_model_shows_as_one_and_reads_back_as_one()
    {
        await OpenPrimitivesAsync();
        var editable = Page.Locator("#editable-rich");

        await Page.ClickAsync("#editable-rich-reset");

        await Expect(editable.Locator("br")).ToHaveCountAsync(1);
        Assert.Equal("First\nSecond", await editable.EvaluateAsync<string>("e => e.innerText"));

        await editable.ClickAsync();
        await Page.Keyboard.PressAsync("Control+End");
        await Page.Keyboard.TypeAsync("!");

        await Expect(Page.Locator("#editable-rich-value")).ToHaveTextAsync("First\\nSecond!");
    }

    // A list item's value property is its number, so reading it wrote "0"; data and button have one too.
    [Theory]
    [InlineData("li", "Milk")]
    [InlineData("data", "Seven")]
    [InlineData("button", "Save")]
    public async Task An_editable_element_with_a_value_property_writes_its_text(string tag, string initial)
    {
        await OpenPrimitivesAsync();
        var editable = Page.Locator("#editable-" + tag);

        await Expect(editable).ToHaveTextAsync(initial);

        await editable.FocusAsync();
        await Page.Keyboard.PressAsync("End");
        // No space: a space in a button activates it instead.
        await Page.Keyboard.TypeAsync("2");

        await Expect(editable).ToHaveTextAsync(initial + "2");
        await Expect(Page.Locator("#editable-" + tag + "-value")).ToHaveTextAsync(initial + "2");
    }

    [Fact]
    public async Task A_failing_async_after_with_no_handler_shows_in_the_console()
    {
        AllowConsoleError("Saving the draft failed");
        var errors = new List<string>();
        Page.Console += (_, m) =>
        {
            if (m.Type == "error")
            {
                lock (errors) errors.Add(m.Text);
            }
        };
        await OpenPrimitivesAsync();

        await Page.Locator("#failing-save").FillAsync("x");

        await Expect(Page.Locator("#failing-save")).ToHaveValueAsync("x");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            lock (errors)
            {
                if (errors.Exists(e => e.Contains("Saving the draft failed", StringComparison.Ordinal))) return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("No console error. Seen: " + string.Join(" | ", errors));
    }

    // ---- typed @bind in a template (TypedBindDemo.nwui) ----

    private async Task OpenTypedAsync()
    {
        await Page.GotoAsync("/");
        await Page.Locator("#typed-demo").WaitForAsync();
    }

    [Fact]
    public async Task Number_inputs_show_and_write_numbers()
    {
        await OpenTypedAsync();

        await Expect(Page.Locator("#typed-qty")).ToHaveValueAsync("3");
        await Expect(Page.Locator("#typed-price")).ToHaveValueAsync("9.95");

        await Page.FillAsync("#typed-qty", "21");
        await Page.FillAsync("#typed-price", "12.5");

        await Expect(Page.Locator("#typed-qty-value")).ToHaveTextAsync("42");
        await Expect(Page.Locator("#typed-price-value")).ToHaveTextAsync("12.5");
    }

    [Fact]
    public async Task Date_and_time_inputs_show_and_write_their_values()
    {
        await OpenTypedAsync();
        var day = Page.Locator("#typed-day");
        var time = Page.Locator("#typed-time");

        // The browser drops a value in another form, so showing it at all proves the binder used the input's form.
        await Expect(day).ToHaveValueAsync("2024-02-29");
        await Expect(time).ToHaveValueAsync("09:30");

        await day.FillAsync("2026-12-07");
        await time.FillAsync("17:45");

        await Expect(Page.Locator("#typed-day-value")).ToHaveTextAsync("Monday");
        await Expect(Page.Locator("#typed-time-value")).ToHaveTextAsync("1065");
    }

    [Fact]
    public async Task Multiple_select_of_numbers_selects_options_that_arrive_later()
    {
        await OpenTypedAsync();
        var sizes = Page.Locator("#typed-sizes");

        // 44 is in the list but has no option yet.
        await Expect(sizes).ToHaveValuesAsync(["40"]);

        await Page.ClickAsync("#typed-sizes-more");
        await Expect(sizes).ToHaveValuesAsync(["40", "44"]);

        await sizes.SelectOptionAsync(["36", "42"]);
        await Expect(Page.Locator("#typed-sizes-value")).ToHaveTextAsync("36+42");
    }

    [Fact]
    public async Task Multiple_select_of_dates_matches_options_written_with_value_at()
    {
        await OpenTypedAsync();
        var dates = Page.Locator("#typed-dates");

        await Expect(dates).ToHaveValuesAsync(["2026-12-25T18:30"]);

        await dates.SelectOptionAsync(["2026-12-24T00:00", "2026-12-31T00:00"]);
        await Expect(Page.Locator("#typed-dates-value")).ToHaveTextAsync("2");
    }

    [Fact]
    public async Task Bind_debounce_runs_once_typing_stops_and_after_follows_the_write()
    {
        await OpenTypedAsync();

        await Page.Locator("#typed-search").PressSequentiallyAsync("ada", new() { Delay = 50 });

        await Expect(Page.Locator("#typed-search-runs")).ToHaveTextAsync("[ada]");
    }

    [Fact]
    public async Task Bind_event_change_writes_on_commit_only()
    {
        await OpenTypedAsync();
        var nick = Page.Locator("#typed-nick");

        await nick.PressSequentiallyAsync("Ada");
        await Expect(Page.Locator("#typed-nick-value")).ToHaveTextAsync("[]");

        await nick.PressAsync("Enter");
        await Expect(Page.Locator("#typed-nick-value")).ToHaveTextAsync("[Ada]");
    }

    [Fact]
    public async Task Select_of_a_bool_shows_and_writes_it()
    {
        await OpenTypedAsync();
        var news = Page.Locator("#typed-news");

        await Expect(news).ToHaveValueAsync("true");

        await news.SelectOptionAsync("false");
        await Expect(Page.Locator("#typed-news-value")).ToHaveTextAsync("not subscribed");
    }

    [Fact]
    public async Task Checkboxes_with_a_value_bind_a_list()
    {
        await OpenTypedAsync();
        var boxes = Page.Locator("#typed-toppings input");

        await Expect(boxes.Nth(1)).ToBeCheckedAsync();

        await boxes.Nth(0).CheckAsync();
        await boxes.Nth(1).UncheckAsync();

        await Expect(Page.Locator("#typed-toppings-value")).ToHaveTextAsync("cheese");
    }

    [Fact]
    public async Task A_radio_group_binds_a_number()
    {
        await OpenTypedAsync();
        var stars = Page.Locator("#typed-stars input");

        await Expect(stars.Nth(2)).ToBeCheckedAsync();

        await stars.Nth(4).CheckAsync();

        await Expect(Page.Locator("#typed-stars-value")).ToHaveTextAsync("50");
    }

    [Fact]
    public async Task Range_month_and_week_inputs_show_and_write_their_values()
    {
        await OpenTypedAsync();

        await Expect(Page.Locator("#typed-volume")).ToHaveValueAsync("7");
        await Expect(Page.Locator("#typed-month")).ToHaveValueAsync("2026-12");
        await Expect(Page.Locator("#typed-week")).ToHaveValueAsync("2026-W50");

        await Page.Locator("#typed-volume").FillAsync("10");
        await Page.Locator("#typed-month").FillAsync("2027-03");
        await Page.Locator("#typed-week").FillAsync("2027-W01");

        await Expect(Page.Locator("#typed-volume-value")).ToHaveTextAsync("10");
        await Expect(Page.Locator("#typed-month-value")).ToHaveTextAsync("2027-03-01");
        await Expect(Page.Locator("#typed-week-value")).ToHaveTextAsync("2027-01-04");
    }

    // ---- model binding (NetWasmUIModelBinding) ----

    [Fact]
    public async Task A_plain_property_is_assigned_from_the_input()
    {
        await OpenTypedAsync();

        await Expect(Page.Locator("#mb-name")).ToHaveValueAsync("Ada");

        await Page.Locator("#mb-name").FillAsync("Grace");
        await Page.ClickAsync("#mb-name-show");

        await Expect(Page.Locator("#mb-name-value")).ToHaveTextAsync("Grace");
    }

    [Fact]
    public async Task A_format_and_a_custom_number_format_work_in_the_browser()
    {
        await OpenTypedAsync();
        var cost = Page.Locator("#mb-cost");
        var amount = Page.Locator("#mb-amount");

        await Expect(cost).ToHaveValueAsync("1,234.50");
        await Expect(amount).ToHaveValueAsync("2,5");

        await cost.FillAsync("2,000.25");
        await cost.PressAsync("Tab");
        await amount.FillAsync("3,75");

        await Expect(Page.Locator("#mb-cost-value")).ToHaveTextAsync("2000.25");
        await Expect(cost).ToHaveValueAsync("2,000.25");
        await Expect(Page.Locator("#mb-amount-value")).ToHaveTextAsync("7.5");
    }

    [Fact]
    public async Task An_enum_select_binds_by_member_name()
    {
        await OpenTypedAsync();
        var shade = Page.Locator("#mb-shade");

        await Expect(shade).ToHaveValueAsync("Green");

        await shade.SelectOptionAsync("Blue");

        await Expect(Page.Locator("#mb-shade-value")).ToHaveTextAsync("2");
    }

    [Fact]
    public async Task An_async_after_runs_after_the_write()
    {
        await OpenTypedAsync();
        var draft = Page.Locator("#mb-draft");

        await draft.FillAsync("hello");
        await draft.PressAsync("Tab");

        await Expect(Page.Locator("#mb-saved")).ToHaveTextAsync("saved hello");
    }

    [Fact]
    public async Task A_date_input_binds_DateOnly()
    {
        await OpenTypedAsync();
        var day = Page.Locator("#mb-day");

        await Expect(day).ToHaveValueAsync("2024-02-29");
        await Expect(Page.Locator("#mb-day-value")).ToHaveTextAsync("Thursday");

        await day.FillAsync("2027-01-01");

        await Expect(Page.Locator("#mb-day-value")).ToHaveTextAsync("Friday");
    }

    [Fact]
    public async Task A_file_input_binds_the_picked_file_validates_it_and_clears()
    {
        await OpenTypedAsync();
        var file = Page.Locator("#mb-file");

        await Expect(Page.Locator("#mb-file-value")).ToHaveTextAsync("none");

        await file.SetInputFilesAsync(new FilePayload { Name = "note.txt", MimeType = "text/plain", Buffer = "hello"u8.ToArray() });

        await Expect(Page.Locator("#mb-file-value")).ToHaveTextAsync("note.txt 5 text/plain");
        await Expect(Page.Locator("#mb-file-error")).ToHaveTextAsync("");

        await file.SetInputFilesAsync(new FilePayload { Name = "big.bin", MimeType = "application/octet-stream", Buffer = new byte[500] });

        await Expect(Page.Locator("#mb-file-value")).ToHaveTextAsync("big.bin 500 application/octet-stream");
        await Expect(Page.Locator("#mb-file-error")).ToHaveTextAsync("Choose a file of at most 100 bytes.");

        await Page.ClickAsync("#mb-file-clear");

        await Expect(Page.Locator("#mb-file-value")).ToHaveTextAsync("none");
        Assert.Equal(0, await file.EvaluateAsync<int>("e => e.files.length"));
    }

    [Fact]
    public async Task A_file_list_binds_every_file_and_the_input_allows_several()
    {
        await OpenTypedAsync();
        var files = Page.Locator("#mb-files");

        await Expect(files).ToHaveAttributeAsync("multiple", "");

        await files.SetInputFilesAsync(new[]
        {
            new FilePayload { Name = "a.png", MimeType = "image/png", Buffer = new byte[3] },
            new FilePayload { Name = "b.png", MimeType = "image/png", Buffer = new byte[4] },
        });

        await Expect(Page.Locator("#mb-files-value")).ToHaveTextAsync("a.png,b.png");
    }

    [Fact]
    public async Task A_folder_picker_gives_each_file_its_path_inside_the_folder()
    {
        await OpenTypedAsync();
        var root = Path.Combine(Path.GetTempPath(), "nwui-folder-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "photos");
        Directory.CreateDirectory(Path.Combine(folder, "2026"));
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(folder, "2026", "b.txt"), "bb");
        try
        {
            await Page.Locator("#mb-folder").SetInputFilesAsync(folder);

            await Expect(Page.Locator("#mb-folder-value")).Not.ToHaveTextAsync("");
            var paths = (await Page.Locator("#mb-folder-value").TextContentAsync())!.Split(',').OrderBy(p => p);
            Assert.Equal(new[] { "photos/2026/b.txt", "photos/a.txt" }, paths);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_dropped_folder_is_expanded_into_its_files_with_their_paths()
    {
        await OpenPrimitivesAsync();
        var zone = Page.Locator("#drop-zone");

        // A script can't make a real dropped folder: the drop's dataTransfer is replaced by one whose items are fake
        // folder entries, shaped like the browser's (webkitGetAsEntry, createReader, readEntries in batches).
        var prevented = await zone.EvaluateAsync<bool>(@"el => {
            const file = (name, text) => ({ isFile: true, isDirectory: false, name,
                file: ok => ok(new File([text], name, { type: 'text/plain' })) });
            const folder = (name, batches) => ({ isFile: false, isDirectory: true, name,
                createReader: () => { let i = 0; return { readEntries: ok => ok(batches[i++] ?? []) }; } });
            const photos = folder('photos', [
                [file('a.txt', 'a'), folder('2026', [[file('b.txt', 'bb')]])],
                [file('c.txt', 'ccc')],
            ]);
            const items = [photos, folder('empty', []), file('loose.txt', 'four')]
                .map(entry => ({ kind: 'file', webkitGetAsEntry: () => entry }));
            const dt = { items, types: ['Files'], files: [] };
            const drop = new DragEvent('drop', { bubbles: true, cancelable: true });
            Object.defineProperty(drop, 'dataTransfer', { value: dt });
            el.dispatchEvent(drop);
            return drop.defaultPrevented;
        }");

        Assert.True(prevented);
        await Expect(Page.Locator("#drop-zone-files"))
            .ToHaveTextAsync("dropped photos/a.txt:1,photos/2026/b.txt:2,photos/c.txt:3,loose.txt:4");
    }

    [Fact]
    public async Task A_drop_zone_reads_at_most_its_limit_from_dropped_folders()
    {
        await OpenPrimitivesAsync();

        await Page.Locator("#drop-zone-small").EvaluateAsync(@"el => {
            const file = (name, text) => ({ isFile: true, isDirectory: false, name,
                file: ok => ok(new File([text], name, { type: 'text/plain' })) });
            const folder = (name, batches) => ({ isFile: false, isDirectory: true, name,
                createReader: () => { let i = 0; return { readEntries: ok => ok(batches[i++] ?? []) }; } });
            const big = folder('big', [[file('1.txt', '1'), file('2.txt', '22'), file('3.txt', '333')]]);
            const dt = { items: [{ kind: 'file', webkitGetAsEntry: () => big }], types: ['Files'], files: [] };
            const drop = new DragEvent('drop', { bubbles: true, cancelable: true });
            Object.defineProperty(drop, 'dataTransfer', { value: dt });
            el.dispatchEvent(drop);
        }");

        await Expect(Page.Locator("#drop-zone-small-files")).ToHaveTextAsync("big/1.txt:1,big/2.txt:2 (too many)");
    }

    [Fact]
    public async Task A_drop_zone_takes_dropped_files_and_leaves_a_text_drag_alone()
    {
        await OpenPrimitivesAsync();
        var zone = Page.Locator("#drop-zone");

        // Real drags of files can't be scripted: dispatch the events with a DataTransfer that holds a file, as the
        // browser would. A drag of text isn't prevented, so the page keeps the browser's own handling of it.
        var textPrevented = await zone.EvaluateAsync<bool>(@"el => {
            const dt = new DataTransfer();
            dt.setData('text/plain', 'hi');
            const e = new DragEvent('dragover', { bubbles: true, cancelable: true, dataTransfer: dt });
            el.dispatchEvent(e);
            return e.defaultPrevented;
        }");
        Assert.False(textPrevented);

        var filePrevented = await zone.EvaluateAsync<bool>(@"el => {
            const dt = new DataTransfer();
            dt.items.add(new File(['abc'], 'one.txt', { type: 'text/plain' }));
            el.dispatchEvent(new DragEvent('dragenter', { bubbles: true, cancelable: true, dataTransfer: dt }));
            const over = new DragEvent('dragover', { bubbles: true, cancelable: true, dataTransfer: dt });
            el.dispatchEvent(over);
            return over.defaultPrevented;
        }");
        Assert.True(filePrevented);
        await Expect(zone).ToHaveAttributeAsync("data-over", "true");

        var dropPrevented = await zone.EvaluateAsync<bool>(@"el => {
            const dt = new DataTransfer();
            dt.items.add(new File(['abc'], 'one.txt', { type: 'text/plain' }));
            dt.items.add(new File(['hello'], 'two.txt', { type: 'text/plain' }));
            const drop = new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: dt });
            el.dispatchEvent(drop);
            return drop.defaultPrevented;
        }");
        Assert.True(dropPrevented);

        await Expect(Page.Locator("#drop-zone-files")).ToHaveTextAsync("dropped one.txt:3,two.txt:5");
        await Expect(zone).ToHaveAttributeAsync("data-over", "false");
    }

    [Fact]
    public async Task Pasted_files_are_taken_and_their_paste_is_prevented()
    {
        await OpenPrimitivesAsync();
        var zone = Page.Locator("#drop-zone");

        var prevented = await zone.EvaluateAsync<bool>(@"el => {
            const dt = new DataTransfer();
            dt.items.add(new File(['png!'], 'shot.png', { type: 'image/png' }));
            const e = new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: dt });
            // Firefox ignores the clipboardData passed to a synthetic paste event and gives it an empty one, so a
            // test can't paste files there; pinning the property makes the event carry them in every browser.
            Object.defineProperty(e, 'clipboardData', { value: dt });
            el.dispatchEvent(e);
            return e.defaultPrevented;
        }");

        Assert.True(prevented);
        await Expect(Page.Locator("#drop-zone-files")).ToHaveTextAsync("pasted shot.png:4");
    }

    [Fact]
    public async Task A_DropZone_button_opens_the_picker_and_a_drop_is_cut_to_its_limit()
    {
        await OpenPrimitivesAsync();
        var zone = Page.Locator("#dropzone");
        var button = zone.Locator("button");
        await Expect(button).ToHaveTextAsync("Browse files");
        await Expect(zone).ToHaveAttributeAsync("data-state", "idle");

        // The button opens the browser's picker; picking the same file again is taken again, since the zone clears
        // its input after each pick.
        var note = new FilePayload { Name = "note.txt", MimeType = "text/plain", Buffer = "hello"u8.ToArray() };
        var chooser = await Page.RunAndWaitForFileChooserAsync(() => button.ClickAsync());
        Assert.True(chooser.IsMultiple);
        await chooser.SetFilesAsync(note);
        await Expect(Page.Locator("#dropzone-files")).ToHaveTextAsync("1 note.txt:5");
        chooser = await Page.RunAndWaitForFileChooserAsync(() => button.ClickAsync());
        await chooser.SetFilesAsync(note);
        await Expect(Page.Locator("#dropzone-files")).ToHaveTextAsync("2 note.txt:5");

        // Three files dropped on a zone that takes two: the first two, and the user is told.
        var prevented = await zone.EvaluateAsync<bool>(@"el => {
            const dt = new DataTransfer();
            for (const name of ['a.txt', 'b.txt', 'c.txt']) dt.items.add(new File(['x'], name, { type: 'text/plain' }));
            el.dispatchEvent(new DragEvent('dragenter', { bubbles: true, cancelable: true, dataTransfer: dt }));
            const drop = new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: dt });
            el.dispatchEvent(drop);
            return drop.defaultPrevented;
        }");
        Assert.True(prevented);
        await Expect(Page.Locator("#dropzone-files")).ToHaveTextAsync("3 a.txt:1,b.txt:1 (too many)");
        await Expect(zone).ToHaveAttributeAsync("data-state", "idle");
    }
}
