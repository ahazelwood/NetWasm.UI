using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>Model binders in a real browser (the Model binding section of samples/Primitives, built in C#).</summary>
[Collection(AppCollection.Name)]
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
}
