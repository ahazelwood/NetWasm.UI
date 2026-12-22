using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><see cref="Model{T}"/>, value modifiers, <see cref="BindOptions"/> and the binders that take a model.</summary>
public class ModelBindingTests : RendererTest
{
    private readonly FakeClock clock = new();

    public ModelBindingTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        base.Dispose();
    }

    /// <summary>Modifiers written the way an app would write its own.</summary>
    private static class Mods
    {
        public static ModelModifier<string> Trim() => new(static v => v.Trim());

        public static ModelModifier<string> MaxLength(Prop<int> max) =>
            new(v => v.Length <= max.Value ? v
                : v[..(max.Value > 0 && char.IsHighSurrogate(v[max.Value - 1]) ? max.Value - 1 : max.Value)]);
    }

    private sealed class Person
    {
        public string Name { get; set; } = "";
    }

    private enum Plan
    {
        Free,
        Pro,
        Team,
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private FakeDomHost.FakeNode Mount(params Content[] content)
    {
        App.Mount(new Lambda(() => Div(Input(content))), "#app");
        return Dom.Query("input")!;
    }

    private static string Shown(FakeDomHost.FakeNode node) =>
        node.Properties.TryGetValue("value", out var v) ? (string)v : "";

    private static bool IsChecked(FakeDomHost.FakeNode node) =>
        node.Properties.TryGetValue("checked", out var c) && (bool)c;

    private void Type(FakeDomHost.FakeNode node, string text) => Fire(node, "input", text);

    private void Commit(FakeDomHost.FakeNode node, string text) => Fire(node, "change", text);

    // ---- async After: where a failure goes ----

    // An input bound with an AfterAsync that returns the test's task, so the test decides when and how it ends.
    private FakeDomHost.FakeNode MountSaving(Signal<string> text, Func<Task> save) =>
        Mount(Spread(Bind(text, new BindOptions { AfterAsync = save })));

    // Captures what's written to standard error while the test runs.
    private static (StringWriter Log, IDisposable Restore) CaptureConsole()
    {
        var saved = Console.Error;
        var log = new StringWriter();
        Console.SetError(log);
        return (log, new Restore(() => Console.SetError(saved)));
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    [Fact]
    public void A_failing_async_after_with_no_handler_is_written_to_the_console()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var saving = new TaskCompletionSource();
        var input = MountSaving(new Signal<string>(""), () => saving.Task);

        Type(input, "x");
        saving.SetException(new InvalidOperationException("offline"));

        // The first line is what the browser shows; on .NET the whole exception follows, with the stack trace of the
        // rethrow that reported it.
        var lines = log.ToString().Split(Environment.NewLine);
        Assert.Equal("Unhandled exception: System.InvalidOperationException: offline", lines[0]);
        Assert.Equal("System.InvalidOperationException: offline", lines[1]);
        Assert.Contains(lines, l => l.TrimStart().StartsWith("at ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failing_async_after_is_written_on_one_line_with_its_inner_exceptions()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var saving = new TaskCompletionSource();
        var input = MountSaving(new Signal<string>(""), () => saving.Task);

        Type(input, "x");
        saving.SetException(new InvalidOperationException("save failed",
            new TimeoutException("no answer", new IOException("socket closed"))));

        Assert.Equal("Unhandled exception: System.InvalidOperationException: save failed"
            + " ---> System.TimeoutException: no answer ---> System.IO.IOException: socket closed",
            log.ToString().Split(Environment.NewLine)[0]);
    }

    [Fact]
    public void Each_failing_async_after_with_no_handler_is_written()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var saves = new List<TaskCompletionSource>();
        var text = new Signal<string>("");
        var input = MountSaving(text, () =>
        {
            var save = new TaskCompletionSource();
            saves.Add(save);
            return save.Task;
        });

        Type(input, "a");
        Type(input, "ab");
        saves[0].SetException(new InvalidOperationException("first"));
        saves[1].SetException(new InvalidOperationException("second"));

        Assert.Contains("first", log.ToString());
        Assert.Contains("second", log.ToString());

        // Nothing is left pending to be rethrown by the next update.
        Type(input, "abc");
        Assert.Equal("abc", text.Value);
    }

    [Fact]
    public void A_failing_async_after_goes_to_App_OnError_and_not_the_console()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var saving = new TaskCompletionSource();
        var input = MountSaving(new Signal<string>(""), () => saving.Task);

        Type(input, "x");
        saving.SetException(new InvalidOperationException("offline"));

        Assert.Equal("offline", Assert.Single(errors).Message);
        Assert.Equal("", log.ToString());
    }

    [Fact]
    public void A_failing_async_after_goes_to_the_nearest_error_boundary()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var saving = new TaskCompletionSource();
        var text = new Signal<string>("");
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Input(Spread(Bind(text, new BindOptions { AfterAsync = () => saving.Task }))),
            e => P("Error: " + e.Message)))), "#app");

        Type(Dom.Query("input")!, "x");
        saving.SetException(new InvalidOperationException("offline"));

        Assert.Contains("<p>Error: offline</p>", Dom.Html);
        Assert.Equal("", log.ToString());
    }

    [Fact]
    public void A_failing_async_after_whose_element_is_gone_still_reaches_App_OnError()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var shown = new Signal<bool>(true);
        var saving = new TaskCompletionSource();
        var text = new Signal<string>("");
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () => Section(ErrorBoundary(
            () => Input(Spread(Bind(text, new BindOptions { AfterAsync = () => saving.Task }))),
            e => P("Error: " + e.Message)))))), "#app");

        Type(Dom.Query("input")!, "x");
        shown.Value = false;
        saving.SetException(new InvalidOperationException("offline"));

        // The boundary was disposed with its content, so the error goes past it.
        Assert.Equal("offline", Assert.Single(errors).Message);
        Assert.DoesNotContain("Error:", Dom.Html);
    }

    [Fact]
    public void An_async_after_that_throws_before_its_first_await_is_rethrown_like_a_handler_error()
    {
        var input = MountSaving(new Signal<string>(""), () => throw new InvalidOperationException("at once"));

        var ex = Assert.Throws<InvalidOperationException>(() => Type(input, "x"));

        Assert.Equal("at once", ex.Message);
    }

    [Fact]
    public void A_cancelled_async_after_is_reported_like_a_failure()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var saving = new TaskCompletionSource();
        var input = MountSaving(new Signal<string>(""), () => saving.Task);

        Type(input, "x");
        saving.SetCanceled();

        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(errors));
    }

    [Fact]
    public void An_async_after_that_has_already_succeeded_reports_nothing()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var input = MountSaving(new Signal<string>(""), () => Task.CompletedTask);

        Type(input, "x");

        Assert.Empty(errors);
        Assert.Equal("", log.ToString());
    }

    [Fact]
    public void An_async_after_that_returns_no_task_reports_nothing()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var text = new Signal<string>("");
        var input = MountSaving(text, () => null!);

        Type(input, "x");

        Assert.Equal("x", text.Value);
        Assert.Empty(errors);
    }

    // ---- Model<T> ----

    [Fact]
    public void A_signal_converts_to_a_model_that_reads_and_writes_it()
    {
        var name = new Signal<string>("Ada");
        Model<string> model = name;

        model.Value = "Grace";

        Assert.Equal("Grace", name.Value);
        Assert.Equal("Grace", model.Value);
    }

    [Fact]
    public void A_model_over_a_getter_and_setter_binds_a_plain_property()
    {
        var person = new Person { Name = "Ada" };
        var input = Mount(Spread(Bind(new Model<string>(() => person.Name, v => person.Name = v))));

        Assert.Equal("Ada", Shown(input));

        Type(input, "Grace");

        Assert.Equal("Grace", person.Name);
    }

    [Fact]
    public void Model_constructor_rejects_null_delegates()
    {
        Assert.Throws<ArgumentNullException>(() => new Model<int>(null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => new Model<int>(() => 0, null!));
    }

    [Fact]
    public void Models_and_binders_reject_null_arguments()
    {
        var model = (Model<int>)new Signal<int>(0);

        Assert.Throws<ArgumentNullException>(() => (Model<int>)(Signal<int>)null!);
        Assert.Throws<ArgumentNullException>(() => (Model<int>)(Field<int>)null!);
        Assert.Throws<ArgumentNullException>(() => model.Map<string>(null!, _ => 0));
        Assert.Throws<ArgumentNullException>(() => model.Map<string>(_ => "", null!));
        Assert.Throws<ArgumentNullException>(() => model.Modify(null!));
        Assert.Throws<ArgumentNullException>(() => BindRadio(model, (Func<int>)null!));
    }

    [Fact]
    public void A_default_model_says_it_is_empty_when_read_or_written()
    {
        Model<string> model = default;

        var read = Assert.Throws<InvalidOperationException>(() => model.Value);
        var write = Assert.Throws<InvalidOperationException>(() => model.Value = "x");

        Assert.Contains("empty", read.Message);
        Assert.Contains("Model<String>", write.Message);
    }

    [Fact]
    public void Map_converts_both_ways()
    {
        var cents = new Signal<int>(150);
        var euros = ((Model<int>)cents).Map(c => c / 100m, e => (int)(e * 100));

        Assert.Equal(1.5m, euros.Value);

        euros.Value = 2.25m;

        Assert.Equal(225, cents.Value);
    }

    [Fact]
    public void Modify_applies_to_model_in_order_and_to_element_in_reverse()
    {
        var log = new List<string>();
        var raw = new Signal<string>("x");
        var a = new ModelModifier<string>(v => { log.Add("a-in"); return v + "a"; }, v => { log.Add("a-out"); return v; });
        var b = new ModelModifier<string>(v => { log.Add("b-in"); return v + "b"; }, v => { log.Add("b-out"); return v; });
        var model = ((Model<string>)raw).Modify(a, b);

        model.Value = "v";
        _ = model.Value;

        Assert.Equal("vab", raw.Value);
        Assert.Equal(new[] { "a-in", "b-in", "b-out", "a-out" }, log);
    }

    [Fact]
    public void Modify_with_no_modifiers_is_the_same_model()
    {
        var raw = new Signal<string>("x");
        var model = ((Model<string>)raw).Modify();

        model.Value = " y ";

        Assert.Equal(" y ", raw.Value);
    }

    [Fact]
    public void Modifier_order_matters()
    {
        var a = new Signal<string>("");
        var b = new Signal<string>("");
        var trimThenCut = ((Model<string>)a).Modify(Mods.Trim(), Mods.MaxLength(3));
        var cutThenTrim = ((Model<string>)b).Modify(Mods.MaxLength(3), Mods.Trim());

        trimThenCut.Value = "  abcdef";
        cutThenTrim.Value = "  abcdef";

        Assert.Equal("abc", a.Value);
        Assert.Equal("a", b.Value);
    }

    [Fact]
    public void A_modifier_can_follow_a_signal()
    {
        var limit = new Signal<int>(2);
        var s = new Signal<string>("");
        var m = ((Model<string>)s).Modify(Mods.MaxLength(limit));

        m.Value = "abcdef";
        Assert.Equal("ab", s.Value);

        limit.Value = 4;
        m.Value = "abcdef";
        Assert.Equal("abcd", s.Value);
    }

    [Theory]
    [InlineData("ab\U0001F600cd", 3, "ab")]
    [InlineData("ab\U0001F600cd", 4, "ab\U0001F600")]
    [InlineData("\U0001F600", 1, "")]
    [InlineData("café!", 4, "café")]
    public void A_length_modifier_as_the_docs_write_it_never_keeps_half_a_surrogate_pair(string text, int max, string expected)
    {
        var s = new Signal<string>("");
        var m = ((Model<string>)s).Modify(Mods.MaxLength(max));

        m.Value = text;

        Assert.Equal(expected, s.Value);
    }

    // ---- text ----

    [Fact]
    public void Typing_writes_the_model_and_a_model_change_updates_the_element()
    {
        var name = new Signal<string>("Ada");
        var input = Mount(Spread(Bind((Model<string>)name)));

        Type(input, "Grace");
        Assert.Equal("Grace", name.Value);

        name.Value = "Linus";
        Assert.Equal("Linus", Shown(input));
    }

    [Fact]
    public void A_trimmed_value_does_not_overwrite_what_the_user_is_typing()
    {
        var name = new Signal<string>("");
        var input = Mount(Spread(Bind(((Model<string>)name).Modify(Mods.Trim()))));

        Type(input, "Ada ");

        Assert.Equal("Ada", name.Value);
        Assert.Equal("Ada ", Shown(input));

        Type(input, "Ada L");

        Assert.Equal("Ada L", name.Value);
    }

    [Fact]
    public void Committing_shows_the_models_value()
    {
        var name = new Signal<string>("");
        var input = Mount(Spread(Bind(((Model<string>)name).Modify(Mods.Trim()))));

        Type(input, "Ada ");
        Commit(input, "Ada ");

        Assert.Equal("Ada", name.Value);
        Assert.Equal("Ada", Shown(input));
    }

    [Fact]
    public void A_change_from_elsewhere_while_typing_is_shown()
    {
        var name = new Signal<string>("");
        var input = Mount(Spread(Bind(((Model<string>)name).Modify(Mods.Trim()))));

        Type(input, "Ada ");
        name.Value = "Reset";

        Assert.Equal("Reset", Shown(input));
    }

    [Fact]
    public void Change_event_option_writes_only_on_commit()
    {
        var name = new Signal<string>("");
        var input = Mount(Spread(Bind((Model<string>)name, new BindOptions { Event = "change" })));

        Assert.DoesNotContain(input.Listeners.Values, l => l.Event == "input");
        Commit(input, "Ada");

        Assert.Equal("Ada", name.Value);
    }

    [Fact]
    public void After_runs_after_each_write_in_the_same_batch()
    {
        var name = new Signal<string>("");
        var saved = new List<string>();
        var renders = new List<string>();
        var copy = new Signal<string>("");
        App.Mount(new Lambda(() => Div(
            Input(Spread(Bind((Model<string>)name, new BindOptions { After = () => { saved.Add(name.Value); copy.Value = name.Value + "!"; } }))),
            P(Text(() =>
            {
                renders.Add(name.Value + "|" + copy.Value);
                return "";
            })))), "#app");
        var input = Dom.Query("input")!;

        Type(input, "A");
        Type(input, "Ab");

        Assert.Equal(new[] { "A", "Ab" }, saved);
        Assert.Equal(new[] { "|", "A|A!", "Ab|Ab!" }, renders);
    }

    [Fact]
    public void Debounce_writes_once_typing_stops()
    {
        var name = new Signal<string>("");
        var writes = 0;
        var input = Mount(Spread(Bind(new Model<string>(() => name.Value, v => { writes++; name.Value = v; }), new BindOptions { Debounce = 300 })));

        Type(input, "A");
        clock.Advance(200);
        Type(input, "Ad");
        clock.Advance(200);
        Type(input, "Ada");

        Assert.Equal(0, writes);
        Assert.Equal("", name.Value);

        clock.Advance(300);

        Assert.Equal(1, writes);
        Assert.Equal("Ada", name.Value);
    }

    [Fact]
    public void A_debounced_write_still_waiting_when_its_input_goes_away_is_not_made()
    {
        var show = new Signal<bool>(true);
        var name = new Signal<string>("");
        var after = 0;
        App.Mount(new Lambda(() => Div(When(() => show.Value, () =>
            Input(Spread(Bind(name, new BindOptions { Debounce = 300, After = () => after++ })))))), "#app");

        Type(Dom.Query("input")!, "Ada");
        show.Value = false;
        clock.Advance(300);

        Assert.Equal("", name.Value);
        Assert.Equal(0, after);
    }

    [Fact]
    public void A_commit_after_the_timer_wrote_does_not_write_or_run_after_again()
    {
        var name = new Signal<string>("");
        var writes = 0;
        var saves = 0;
        var model = new Model<string>(() => name.Value, v => { writes++; name.Value = v; });
        var input = Mount(Spread(Bind(model, new BindOptions { Debounce = 300, After = () => saves++ })));

        Type(input, "Ada");
        clock.Advance(300);

        Assert.Equal((1, 1), (writes, saves));

        Commit(input, "Ada");

        Assert.Equal((1, 1), (writes, saves));
        Assert.Equal("Ada", Shown(input));
    }

    [Fact]
    public void A_commit_with_other_text_than_the_timer_wrote_writes_it()
    {
        // A change can carry text the user never typed, such as an autofilled value.
        var name = new Signal<string>("");
        var saves = 0;
        var input = Mount(Spread(Bind(name, new BindOptions { Debounce = 300, After = () => saves++ })));

        Type(input, "Ada");
        clock.Advance(300);
        Commit(input, "Ada Lovelace");

        Assert.Equal("Ada Lovelace", name.Value);
        Assert.Equal(2, saves);
    }

    [Fact]
    public void A_commit_after_the_timer_wrote_shows_what_a_modifier_made_of_the_text()
    {
        var name = new Signal<string>("");
        var input = Mount(Spread(Bind(((Model<string>)name).Modify(Mods.Trim()), new BindOptions { Debounce = 300 })));

        Type(input, "Ada ");
        clock.Advance(300);

        Assert.Equal("Ada", name.Value);
        Assert.Equal("Ada ", Shown(input));

        Commit(input, "Ada ");

        Assert.Equal("Ada", Shown(input));
    }

    [Fact]
    public void A_commit_after_the_timer_wrote_keeps_an_error_set_since()
    {
        var name = new Field<string>("");
        var input = Mount(Spread(Bind(name, new BindOptions { Debounce = 300 })));

        Type(input, "Ada");
        clock.Advance(300);
        name.SetError("Taken.");
        Commit(input, "Ada");

        Assert.Equal("Taken.", name.Error);
    }

    [Fact]
    public void An_outside_change_during_the_debounce_window_cancels_the_pending_write()
    {
        var query = new Signal<string>("a");
        var input = Mount(Spread(Bind(query, new BindOptions { Debounce = 300 })));

        Type(input, "ab");
        query.Value = "";
        clock.Advance(300);

        Assert.Equal("", query.Value);
        Assert.Equal("", Shown(input));
    }

    [Fact]
    public void Debounce_writes_at_once_on_commit_and_cancels_the_timer()
    {
        var name = new Signal<string>("");
        var writes = 0;
        var input = Mount(Spread(Bind(new Model<string>(() => name.Value, v => { writes++; name.Value = v; }), new BindOptions { Debounce = 300 })));

        Type(input, "Ada");
        Commit(input, "Ada");

        Assert.Equal("Ada", name.Value);
        Assert.Equal(1, writes);

        clock.Advance(1000);

        Assert.Equal(1, writes);
    }

    [Fact]
    public void Invalid_options_throw()
    {
        var s = new Signal<string>("");
        Assert.Throws<ArgumentException>(() => Bind((Model<string>)s, new BindOptions { Event = "keyup" }));
        Assert.Throws<ArgumentException>(() => Bind((Model<string>)s, new BindOptions { Event = "change", Debounce = 100 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Bind((Model<string>)s, new BindOptions { Debounce = -1 }));
    }

    // ---- numbers and dates ----

    [Fact]
    public void Int_binds_in_the_invariant_culture()
    {
        var age = new Signal<int>(30);
        var input = Mount(Spread(Bind(age)));

        Assert.Equal("30", Shown(input));

        Type(input, "42");

        Assert.Equal(42, age.Value);
    }

    [Fact]
    public void Half_typed_number_keeps_the_model_and_the_text_until_commit()
    {
        var age = new Signal<int>(30);
        var input = Mount(Spread(Bind(age)));

        Type(input, "-");

        Assert.Equal(30, age.Value);

        Commit(input, "-");

        Assert.Equal(30, age.Value);
        Assert.Equal("30", Shown(input));
    }

    [Fact]
    public void Number_text_that_parses_to_the_same_value_is_kept_while_typing()
    {
        var price = new Signal<double>(1);
        var input = Mount(Spread(Bind(price)));

        Type(input, "1.");
        Assert.Equal(1d, price.Value);

        Type(input, "1.5");
        Assert.Equal(1.5d, price.Value);

        Commit(input, "1.5");
        Assert.Equal("1.5", Shown(input));
    }

    [Fact]
    public void Long_and_decimal_bind()
    {
        var big = new Signal<long>(0);
        var money = new Signal<decimal>(0m);
        App.Mount(new Lambda(() => Div(Input(Spread(Bind(big))), Input(Spread(Bind(money))))), "#app");
        var inputs = Dom.QueryAll("input");

        Fire(inputs[0], "input", "9000000000");
        Fire(inputs[1], "input", "12.34");

        Assert.Equal(9_000_000_000L, big.Value);
        Assert.Equal(12.34m, money.Value);
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("1,000")]
    [InlineData("１２")]
    [InlineData("12abc")]
    public void Decimal_and_double_leave_the_model_on_text_that_is_not_an_invariant_number(string text)
    {
        var money = new Signal<decimal>(7m);
        var ratio = new Signal<double>(7d);
        App.Mount(new Lambda(() => Div(Input(Spread(Bind(money))), Input(Spread(Bind(ratio))))), "#app");
        var inputs = Dom.QueryAll("input");

        Fire(inputs[0], "input", text);
        Fire(inputs[1], "input", text);

        Assert.Equal(7m, money.Value);
        Assert.Equal(7d, ratio.Value);
    }

    [Theory]
    [InlineData("-1.5", -1.5)]
    [InlineData(" 2 ", 2)]
    [InlineData("1e3", 1000)]
    public void Decimal_reads_the_number_forms_a_number_input_gives(string text, double expected)
    {
        var money = new Signal<decimal>(0m);
        var input = Mount(Spread(Bind(money)));

        Fire(input, "input", text);

        Assert.Equal((decimal)expected, money.Value);
    }

    [Theory]
    [InlineData("2026-12-07T09:30", 2026, 12, 7, 9, 30, 0, 0)]
    [InlineData("2026-12-07T09:30:15", 2026, 12, 7, 9, 30, 15, 0)]
    [InlineData("2026-12-07T09:30:15.5", 2026, 12, 7, 9, 30, 15, 500)]
    [InlineData("2024-02-29T23:59:59.123", 2024, 2, 29, 23, 59, 59, 123)]
    public void DateTime_parses_the_datetime_local_forms(string text, int y, int mo, int d, int h, int mi, int s, int ms)
    {
        var when = new Signal<DateTime>(default);
        var input = Mount(Spread(Bind(when)));

        Type(input, text);

        Assert.Equal(new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Unspecified), when.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-13-07T09:30")]
    [InlineData("2023-02-29T09:30")]
    [InlineData("2026-12-07 09:30")]
    [InlineData("2026-12-07T24:00")]
    [InlineData("2026-12-07T09:30:15.1234")]
    [InlineData("2026-12-07")]
    [InlineData("20x6-12-07T09:30")]
    [InlineData("2026-12-07T09:30:1")]
    [InlineData("2026-12-07T09:30:6x")]
    [InlineData("2026-12-07T09:30:60")]
    [InlineData("2026-12-07T09:30-15")]
    [InlineData("2026-12-07T09:30:15,5")]
    [InlineData("2026-12-07T09:30:15.")]
    [InlineData("2026-12-07T09:30:15.5x")]
    [InlineData("2026-02-30T09:30")]
    [InlineData("0000-01-01T00:00")]
    public void DateTime_rejects_other_text(string text)
    {
        var original = new DateTime(2000, 1, 2, 3, 4, 0);
        var when = new Signal<DateTime>(original);
        var input = Mount(Spread(Bind(when)));

        Type(input, text);

        Assert.Equal(original, when.Value);
    }

    [Theory]
    [InlineData(2026, 12, 7, 9, 30, 0, 0, "2026-12-07T09:30")]
    [InlineData(2026, 1, 2, 3, 4, 5, 0, "2026-01-02T03:04:05")]
    [InlineData(9, 1, 2, 3, 4, 5, 60, "0009-01-02T03:04:05.060")]
    public void DateTime_is_shown_in_the_datetime_local_form(int y, int mo, int d, int h, int mi, int s, int ms, string expected)
    {
        var input = Mount(Spread(Bind(new Signal<DateTime>(new DateTime(y, mo, d, h, mi, s, ms)))));

        Assert.Equal(expected, Shown(input));
    }

    // ---- checkbox, radio, list ----

    [Fact]
    public void Bool_model_binds_a_checkbox()
    {
        var on = false;
        var input = Mount(Spread(Bind(new Model<bool>(() => on, v => on = v))));

        Assert.Equal("checkbox", input.Attributes["type"]);

        Fire(input, new DomEvent("change", isChecked: true));

        Assert.True(on);
    }

    [Fact]
    public void Radio_binds_any_type()
    {
        var plan = new Signal<Plan>(Plan.Pro);
        App.Mount(new Lambda(() => Div(
            Input(Attr("name", "p"), Spread(BindRadio<Plan>(plan, Plan.Free))),
            Input(Attr("name", "p"), Spread(BindRadio<Plan>(plan, Plan.Pro))),
            Input(Attr("name", "p"), Spread(BindRadio<Plan>(plan, Plan.Team))))), "#app");
        var radios = Dom.QueryAll("input");

        Assert.Equal(new[] { false, true, false }, radios.Select(IsChecked));

        Fire(radios[2], new DomEvent("change", isChecked: true));

        Assert.Equal(Plan.Team, plan.Value);
        Assert.Equal(new[] { false, false, true }, radios.Select(IsChecked));
    }

    [Fact]
    public void A_radio_value_given_as_a_getter_is_followed()
    {
        var plan = new Signal<Plan>(Plan.Pro);
        var offered = new Signal<Plan>(Plan.Free);
        var input = Mount(Spread(BindRadio<Plan>(plan, () => offered.Value)));

        Assert.False(IsChecked(input));

        offered.Value = Plan.Pro;

        Assert.True(IsChecked(input));

        offered.Value = Plan.Team;
        Fire(input, new DomEvent("change", isChecked: true));

        Assert.Equal(Plan.Team, plan.Value);
    }

    [Fact]
    public void Radio_ignores_an_unchecking_change()
    {
        var plan = new Signal<Plan>(Plan.Pro);
        var input = Mount(Spread(BindRadio<Plan>(plan, Plan.Free)));

        Fire(input, new DomEvent("change", isChecked: false));

        Assert.Equal(Plan.Pro, plan.Value);
    }

    [Fact]
    public void BindIn_adds_and_removes_the_item_as_a_new_list()
    {
        IReadOnlyList<string> start = new[] { "a" };
        var tags = new Signal<IReadOnlyList<string>>(start);
        App.Mount(new Lambda(() => Div(
            Input(Spread(BindIn<string>(tags, "a"))),
            Input(Spread(BindIn<string>(tags, "b"))))), "#app");
        var boxes = Dom.QueryAll("input");

        Assert.Equal(new[] { true, false }, boxes.Select(IsChecked));

        Fire(boxes[1], new DomEvent("change", isChecked: true));
        Assert.Equal(new[] { "a", "b" }, tags.Value);
        Assert.Equal(new[] { "a" }, start);

        Fire(boxes[0], new DomEvent("change", isChecked: false));
        Assert.Equal(new[] { "b" }, tags.Value);
        Assert.Equal(new[] { false, true }, boxes.Select(IsChecked));
    }

    [Fact]
    public void BindIn_treats_a_null_list_as_empty()
    {
        var tags = new Signal<IReadOnlyList<string>>(null!);
        var input = Mount(Spread(BindIn<string>(tags, "a")));

        Assert.False(IsChecked(input));

        Fire(input, new DomEvent("change", isChecked: true));

        Assert.Equal(new[] { "a" }, tags.Value);
    }

    [Fact]
    public void BindIn_does_not_add_an_item_twice()
    {
        var tags = new Signal<IReadOnlyList<string>>(new[] { "a" });
        var input = Mount(Spread(BindIn<string>(tags, "a")));

        Fire(input, new DomEvent("change", isChecked: true));

        Assert.Equal(new[] { "a" }, tags.Value);
    }

    // ---- form fields ----

    [Fact]
    public void A_field_model_adds_the_field_attributes()
    {
        var age = new Field<int>(30);
        var input = Mount(Spread(Bind(age)));

        Assert.Equal(age.Id, input.Attributes["id"]);

        Type(input, "41");

        Assert.Equal(41, age.Value);
        Assert.False(age.Touched);

        Commit(input, "41");

        Assert.True(age.Touched);
    }

    [Fact]
    public void A_modified_field_model_keeps_the_field_attributes()
    {
        var name = new Field<string>("");
        var input = Mount(Spread(Bind(((Model<string>)name).Modify(Mods.Trim()))));

        Assert.Equal(name.Id, input.Attributes["id"]);
    }

    [Fact]
    public void Radio_and_list_fields_are_touched_on_change_without_sharing_an_id()
    {
        var plan = new Field<Plan>(Plan.Free);
        var tags = new Field<IReadOnlyList<string>>(Array.Empty<string>());
        App.Mount(new Lambda(() => Div(
            Input(Spread(BindRadio<Plan>(plan, Plan.Free))),
            Input(Spread(BindRadio<Plan>(plan, Plan.Pro))),
            Input(Spread(BindIn<string>(tags, "a"))),
            Input(Spread(BindIn<string>(tags, "b"))))), "#app");
        var inputs = Dom.QueryAll("input");

        Assert.All(inputs, i => Assert.False(i.Attributes.ContainsKey("id")));

        Fire(inputs[1], new DomEvent("change", isChecked: true));
        Fire(inputs[3], new DomEvent("change", isChecked: true));

        Assert.Equal(Plan.Pro, plan.Value);
        Assert.True(plan.Touched);
        Assert.Equal(new[] { "b" }, tags.Value);
        Assert.True(tags.Touched);
    }

    [Fact]
    public void Existing_signal_overloads_still_bind_as_before()
    {
        var name = new Signal<string>("Ada");
        var input = Mount(Spread(Bind(name)));

        Assert.DoesNotContain(input.Listeners.Values, l => l.Event == "change");

        Type(input, "Grace");

        Assert.Equal("Grace", name.Value);
    }
}
