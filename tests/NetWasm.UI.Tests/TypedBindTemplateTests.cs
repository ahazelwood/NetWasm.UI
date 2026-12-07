using System.Globalization;
using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@bind</c> in templates on values that aren't strings. The browser holds every value as a string, so each test
/// checks both ways: what the element shows for the model, and what the model gets from the element's text.
/// </summary>
public class TypedBindTemplateTests : RendererTest
{
    private readonly NetWasm.UI.Testing.FakeClock clock = new();

    public TypedBindTemplateTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        base.Dispose();
    }

    private TypedBinds Mount()
    {
        var view = new TypedBinds();
        App.Mount(view, "#app");
        return view;
    }

    private FakeDomHost.FakeNode ById(string tag, string id) =>
        Dom.Query(tag, n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    private static string Prop(FakeDomHost.FakeNode node, string name) =>
        node.Properties.TryGetValue(name, out var v) ? (string)v : "";

    private static string[] Selected(FakeDomHost.FakeNode select) =>
        select.Descendants().Where(n => n.Tag == "option" && n.IsSelected).Select(n => n.OptionValue).ToArray();

    [Fact]
    public void Numbers_show_and_parse_in_the_invariant_culture()
    {
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var view = Mount();
            var count = ById("input", "count");
            var price = ById("input", "price");

            Assert.Equal("3", Prop(count, "value"));
            Assert.Equal("9.95", Prop(price, "value"));

            Fire(count, "input", "42");
            Fire(price, "input", "12.5");

            Assert.Equal(42, view.Count.Value);
            Assert.Equal(12.5m, view.Price.Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void A_number_field_gets_its_id_and_is_touched_on_commit()
    {
        var view = Mount();
        var age = ById("input", view.Age.Id);

        Assert.Equal("30", Prop(age, "value"));

        Fire(age, "input", "41");
        Fire(age, "change", "41");

        Assert.Equal(41, view.Age.Value);
        Assert.True(view.Age.Touched);
    }

    [Fact]
    public void Date_time_and_datetime_local_inputs_each_get_their_own_form()
    {
        var view = Mount();
        var day = ById("input", "day");
        var at = ById("input", "at");
        var when = ById("input", "when");

        Assert.Equal("2024-02-29", Prop(day, "value"));
        Assert.Equal("09:30", Prop(at, "value"));
        Assert.Equal("2026-12-07T18:00", Prop(when, "value"));

        Fire(day, "input", "2026-12-07");
        Fire(at, "input", "17:45:10");
        Fire(when, "input", "2027-01-01T00:00");

        Assert.Equal(new DateTime(2026, 12, 7), view.Day.Value);
        Assert.Equal(new TimeSpan(17, 45, 10), view.At.Value);
        Assert.Equal(new DateTime(2027, 1, 1), view.When.Value);
    }

    [Fact]
    public void A_string_signal_keeps_the_binder_it_had_and_a_model_expression_gets_the_typing_rule()
    {
        var view = Mount();
        var name = ById("input", "name");
        var trimmed = ById("input", "trimmed");

        Fire(name, "input", " Grace ");
        Fire(trimmed, "input", "Ada ");

        Assert.Equal(" Grace ", view.Name.Value);
        Assert.Equal("Ada", view.Raw.Value);
        Assert.Equal("Ada ", Prop(trimmed, "value"));

        Fire(trimmed, "change", "Ada ");

        Assert.Equal("Ada", Prop(trimmed, "value"));
    }

    [Fact]
    public void A_single_select_of_doubles_matches_options_written_with_value_at()
    {
        var view = Mount();
        var size = ById("select", "size");

        Assert.Equal("1.5", Prop(size, "value"));
        Assert.Contains(size.Descendants(), n => n.Tag == "option" && n.OptionValue == "1.5");

        Fire(size, "change", "2.25");

        Assert.Equal(2.25, view.Size.Value);
    }

    [Fact]
    public void A_multiple_select_of_longs_beyond_doubles_selects_the_right_options()
    {
        var view = Mount();
        var numbers = ById("select", "numbers");

        Assert.Equal(new[] { "2", "9007199254740993" }, Selected(numbers));

        Fire(numbers, new DomEvent("change") { Values = new[] { "1", "9007199254740993" } });

        Assert.Equal(new long[] { 1, 9007199254740993 }, view.Numbers.Value);
        Assert.Equal(new[] { "1", "9007199254740993" }, Selected(numbers));
    }

    [Fact]
    public void A_multiple_select_of_dates_matches_options_written_with_value_at()
    {
        var view = Mount();
        var dates = ById("select", "dates");

        Assert.Equal(new[] { "2026-12-25T00:00" }, Selected(dates));

        Fire(dates, new DomEvent("change") { Values = new[] { "2026-12-24T00:00", "2026-12-31T23:59:30" } });

        Assert.Equal(new[] { new DateTime(2026, 12, 24), new DateTime(2026, 12, 31, 23, 59, 30) }, view.Dates.Value);

        view.Dates.Value = new[] { new DateTime(2026, 12, 31, 23, 59, 30) };

        Assert.Equal(new[] { "2026-12-31T23:59:30" }, Selected(dates));
    }

    [Fact]
    public void A_multiple_select_of_strings_uses_an_options_text_when_it_has_no_value()
    {
        var view = Mount();
        var tags = ById("select", "tags");

        Assert.Equal(new[] { "red" }, Selected(tags));

        Fire(tags, new DomEvent("change") { Values = new[] { "g" } });

        Assert.Equal(new[] { "g" }, view.Tags.Value);
    }

    [Fact]
    public void An_option_written_another_way_keeps_its_own_text_after_the_user_picks_it()
    {
        var picked = new Reactive.Signal<IReadOnlyList<int>>(Array.Empty<int>());
        App.Mount(new Lambda(() => Html.Select(Html.Spread(Binding.BindMultiple(picked)),
            Html.Option(Html.Value("05"), "five"), Html.Option(Html.Value("7"), "seven"))), "#app");
        var select = Dom.Query("select")!;

        Fire(select, new DomEvent("change") { Values = new[] { "05" } });

        Assert.Equal(new[] { 5 }, picked.Value);
        Assert.Equal(new[] { "05" }, Selected(select));
    }

    // ---- @bind:event, @bind:after, @bind:debounce, and a select of a bool ----

    [Fact]
    public void Bind_event_change_writes_only_when_the_value_is_committed()
    {
        var view = Mount();
        var input = ById("input", "on-change");

        Assert.DoesNotContain(input.Listeners.Values, l => l.Event == "input");

        Fire(input, "change", "whole");
        Assert.Equal("whole", view.Committed.Value);
    }

    [Fact]
    public void Bind_after_runs_after_each_write_on_inputs_radios_and_multiple_selects()
    {
        var view = Mount();

        Fire(ById("input", "saved"), "input", "7");
        Assert.Equal(7, view.Saved.Value);
        Assert.Equal(1, view.SaveCount);

        Fire(ById("input", "plan-b"), new DomEvent("change", "b", isChecked: true));
        Assert.Equal("b", view.Plan.Value);
        Assert.Equal(2, view.SaveCount);

        Fire(ById("select", "tags"), new DomEvent("change") { Values = new[] { "red", "g" } });
        Assert.Equal(3, view.SaveCount);
    }

    [Fact]
    public void Bind_debounce_writes_once_typing_stops_then_runs_after()
    {
        var view = Mount();
        var query = ById("input", "query");

        Fire(query, "input", "a");
        Fire(query, "input", "ad");
        clock.Advance(299);
        Assert.Equal("", view.Query.Value);

        clock.Advance(1);
        Assert.Equal("ad", view.Query.Value);
        Assert.Equal(new[] { "ad" }, view.Searches);
    }

    [Fact]
    public void A_select_of_a_bool_shows_and_reads_true_and_false()
    {
        var view = Mount();
        var select = ById("select", "yes-no");

        Assert.Equal("true", Prop(select, "value"));

        Fire(select, "change", "false");
        Assert.False(view.Agreed.Value);

        view.Agreed.Value = true;
        Assert.Equal("true", Prop(select, "value"));
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    // ---- which binder the generator picks ----

    [Theory]
    [InlineData("<select multiple @bind=\"x\"></select>", "BindMultiple(x)")]
    [InlineData("<select multiple=\"multiple\" @bind=\"x\"></select>", "BindMultiple(x)")]
    [InlineData("<select @bind=\"x\"></select>", "BindSelect(x)")]
    [InlineData("<input type=\"date\" @bind=\"x\" />", "BindDate(x)")]
    [InlineData("<input type=\"DATE\" @bind=\"x\" />", "BindDate(x)")]
    [InlineData("<input type=\"time\" @bind=\"x\" />", "BindTime(x)")]
    [InlineData("<input type=\"datetime-local\" @bind=\"x\" />", "TemplateRuntime.Bind(x)")]
    [InlineData("<input type=\"@t\" @bind=\"x\" />", "TemplateRuntime.Bind(x)")]
    [InlineData("<input type=\"number\" @bind=\"x\" />", "TemplateRuntime.Bind(x)")]
    [InlineData("<input type=\"range\" @bind=\"x\" />", "TemplateRuntime.Bind(x)")]
    [InlineData("<input type=\"color\" @bind=\"x\" />", "TemplateRuntime.Bind(x)")]
    [InlineData("<input type=\"email\" @bind=\"x\" />", "TemplateRuntime.Bind(x)")]
    [InlineData("<textarea @bind=\"x\"></textarea>", "TemplateRuntime.Bind(x)")]
    [InlineData("<input type=\"checkbox\" @bind=\"x\" />", "BindCheckbox(x)")]
    [InlineData("<input type=\"checkbox\" value=\"red\" @bind=\"x\" />", "BindCheckbox(x,()=>\"red\")")]
    [InlineData("<input type=\"month\" @bind=\"x\" />", "BindMonth(x)")]
    [InlineData("<input type=\"week\" @bind=\"x\" />", "BindWeek(x)")]
    [InlineData("<div contenteditable=\"plaintext-only\" @bind=\"x\"></div>", "BindText(x)")]
    public void The_generator_picks_the_binder_from_the_element(string markup, string expected)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\");

        Assert.Null(r.Diagnostic);
        Assert.Contains("global::NetWasm.UI.TemplateRuntime." + expected.Replace("TemplateRuntime.", ""), Code(r.Source));
    }

    /// <summary>The generated code without <c>#line</c> directives and white space.</summary>
    private static string Code(string? source) =>
        string.Concat((source ?? string.Empty).Split('\n')
            .Where(line => !line.TrimStart().StartsWith("#line", StringComparison.Ordinal))
            .SelectMany(line => line.Where(c => !char.IsWhiteSpace(c))));

    [Theory]
    [InlineData("<input @bind=\"x\" @bind:event=\"change\" />", "TemplateRuntime.Bind(x,newglobal::NetWasm.UI.BindOptions{Event=\"change\"})")]
    [InlineData("<input @bind=\"x\" @bind:event=\"oninput\" />", "TemplateRuntime.Bind(x,newglobal::NetWasm.UI.BindOptions{Event=\"input\"})")]
    [InlineData("<input @bind=\"x\" @bind:after=\"Save\" @bind:debounce=\"300\" />", "TemplateRuntime.Bind(x,newglobal::NetWasm.UI.BindOptions{After=Save,Debounce=300})")]
    [InlineData("<select multiple @bind=\"x\" @bind:after=\"Save\"></select>", "TemplateRuntime.BindMultiple(x,newglobal::NetWasm.UI.BindOptions{After=Save})")]
    [InlineData("<input type=\"radio\" value=\"a\" @bind=\"x\" @bind:after=\"Save\" />", "TemplateRuntime.BindRadio(x,()=>\"a\",newglobal::NetWasm.UI.BindOptions{After=Save})")]
    [InlineData("<input type=\"radio\" value=\"a\" @bind=\"x\" />", "TemplateRuntime.BindRadio(x,()=>\"a\")")]
    public void Bind_options_become_a_BindOptions(string markup, string expected)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\");

        Assert.Null(r.Diagnostic);
        Assert.Contains(expected, Code(r.Source));
    }

    [Theory]
    [InlineData("<input @bind:after=\"Save\" />", "needs '@bind'")]
    [InlineData("<input @bind=\"x\" @bind:format=\"d\" />", "reserved")]
    [InlineData("<input @bind=\"x\" @bind:culture=\"de\" />", "reserved")]
    [InlineData("<input @bind=\"x\" @bind:delay=\"3\" />", "Unknown binding option")]
    [InlineData("<input @bind=\"x\" @bind:event=\"blur\" />", "\"input\" or \"change\"")]
    [InlineData("<input @bind=\"x\" @bind:event=\"change\" @bind:debounce=\"300\" />", "can't be combined")]
    public void Bind_options_that_cannot_work_are_reported(string markup, string message)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\");

        Assert.NotNull(r.Diagnostic);
        Assert.Contains(message, r.Diagnostic!.Message);
    }
}
