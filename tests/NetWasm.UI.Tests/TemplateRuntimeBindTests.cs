using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using R = NetWasm.UI.TemplateRuntime;

namespace NetWasm.UI.Tests;

/// <summary>
/// Every <see cref="TemplateRuntime"/> binder that a template's <c>@bind</c> can compile to, called once: each binds a
/// signal, a field or a model, gets the event its element sends, and must write the value the event carries.
/// </summary>
public class TemplateRuntimeBindTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private static readonly DateTime Noon = new(2026, 12, 7, 9, 30, 0);

    private FakeDomHost.FakeNode Mount(string tag, Content[] content)
    {
        App.Mount(new Lambda(() => new Element("main", new Element(tag, new Content[] { Html.Spread(content) }))), "#app");
        return Dom.Query(tag)!;
    }

    private void Signal<T>(Func<Signal<T>, Content[]> bind, T start, DomEvent e, T expected, string tag = "input")
    {
        var s = new Signal<T>(start);
        Fire(Mount(tag, bind(s)), e);
        Assert.Equal(expected, s.Value);
    }

    private void Field<T>(Func<Field<T>, Content[]> bind, T start, DomEvent e, T expected, string tag = "input")
    {
        var f = new Field<T>(start);
        Fire(Mount(tag, bind(f)), e);
        Assert.Equal(expected, f.Value);
    }

    private void Model<T>(Func<Model<T>, Content[]> bind, T start, DomEvent e, T expected, string tag = "input")
    {
        var s = new Signal<T>(start);
        Fire(Mount(tag, bind(s)), e);
        Assert.Equal(expected, s.Value);
    }

    private static DomEvent Typed(string text) => new("input", text);

    private static DomEvent Ticked() => new("change", isChecked: true);

    private static DomEvent Picked(string value) => new("change", value);

    private static DomEvent PickedAll(params string[] values) => new("change", values[0]) { Values = values };

    // What binding.mjs sends a bound select whose value is empty and that has no empty option.
    private static DomEvent Offered(string value) => new("nwui-default-option", value);

    private static IReadOnlyList<T> L<T>(params T[] items) => items;

    private static readonly Dictionary<string, Action<TemplateRuntimeBindTests>> Cases = new()
    {
        // Text and number inputs.
        ["Bind signal string"] = t => t.Signal<string>(R.Bind, "", Typed("x"), "x"),
        ["Bind field string"] = t => t.Field<string>(R.Bind, "", Typed("x"), "x"),
        ["Bind model string"] = t => t.Model<string>(m => R.Bind(m), "", Typed("x"), "x"),
        ["Bind model int"] = t => t.Model<int>(m => R.Bind(m), 0, Typed("-5"), -5),
        ["Bind model long"] = t => t.Model<long>(m => R.Bind(m), 0, Typed("9000000000"), 9_000_000_000L),
        ["Bind model double"] = t => t.Model<double>(m => R.Bind(m), 0, Typed("1.5"), 1.5),
        ["Bind model decimal"] = t => t.Model<decimal>(m => R.Bind(m), 0, Typed("2.25"), 2.25m),
        ["Bind model DateTime"] = t => t.Model<DateTime>(m => R.Bind(m), default, Typed("2026-12-07T09:30"), Noon),

        // Checkboxes.
        ["Bind signal bool"] = t => t.Signal<bool>(R.Bind, false, Ticked(), true),
        ["Bind field bool"] = t => t.Field<bool>(R.Bind, false, Ticked(), true),
        ["Bind model bool"] = t => t.Model<bool>(m => R.Bind(m), false, Ticked(), true),
        ["BindCheckbox signal"] = t => t.Signal<bool>(R.BindCheckbox, false, Ticked(), true),
        ["BindCheckbox field"] = t => t.Field<bool>(R.BindCheckbox, false, Ticked(), true),
        ["BindCheckbox model"] = t => t.Model<bool>(m => R.BindCheckbox(m), false, Ticked(), true),
        ["BindCheckbox signal with value"] = t => t.Signal<bool>(s => R.BindCheckbox(s, () => "on"), false, Ticked(), true),
        ["BindCheckbox field with value"] = t => t.Field<bool>(f => R.BindCheckbox(f, () => "on"), false, Ticked(), true),
        ["BindCheckbox model with value"] = t => t.Model<bool>(m => R.BindCheckbox(m, () => "on"), false, Ticked(), true),
        ["BindCheckbox list string"] = t => t.Model<IReadOnlyList<string>>(m => R.BindCheckbox(m, () => "b"), L("a"), Ticked(), L("a", "b")),
        ["BindCheckbox list int"] = t => t.Model<IReadOnlyList<int>>(m => R.BindCheckbox(m, () => "2"), L(1), Ticked(), L(1, 2)),
        ["BindCheckbox list long"] = t => t.Model<IReadOnlyList<long>>(m => R.BindCheckbox(m, () => "2"), L(1L), Ticked(), L(1L, 2L)),
        ["BindCheckbox list double"] = t => t.Model<IReadOnlyList<double>>(m => R.BindCheckbox(m, () => "0.5"), L<double>(), Ticked(), L(0.5)),
        ["BindCheckbox list decimal"] = t => t.Model<IReadOnlyList<decimal>>(m => R.BindCheckbox(m, () => "0.5"), L<decimal>(), Ticked(), L(0.5m)),
        ["BindCheckbox list DateTime"] = t => t.Model<IReadOnlyList<DateTime>>(m => R.BindCheckbox(m, () => "2026-12-07T09:30"), L<DateTime>(), Ticked(), L(Noon)),
        ["BindCheckbox list enum signal"] = t => t.Signal<IReadOnlyList<DayOfWeek>>(s => R.BindCheckbox(s, () => "Friday"), L<DayOfWeek>(), Ticked(), L(DayOfWeek.Friday)),
        ["BindCheckbox list enum field"] = t => t.Field<IReadOnlyList<DayOfWeek>>(f => R.BindCheckbox(f, () => "Friday"), L<DayOfWeek>(), Ticked(), L(DayOfWeek.Friday)),
        ["BindCheckbox list enum model"] = t => t.Model<IReadOnlyList<DayOfWeek>>(m => R.BindCheckbox(m, () => "Friday"), L<DayOfWeek>(), Ticked(), L(DayOfWeek.Friday)),

        // Radio buttons.
        ["BindRadio signal string"] = t => t.Signal<string>(s => R.BindRadio(s, () => "b"), "a", Ticked(), "b"),
        ["BindRadio model string"] = t => t.Model<string>(m => R.BindRadio(m, () => "b"), "a", Ticked(), "b"),
        ["BindRadio model bool"] = t => t.Model<bool>(m => R.BindRadio(m, () => "true"), false, Ticked(), true),
        ["BindRadio model int"] = t => t.Model<int>(m => R.BindRadio(m, () => "3"), 0, Ticked(), 3),
        ["BindRadio model long"] = t => t.Model<long>(m => R.BindRadio(m, () => "3"), 0, Ticked(), 3L),
        ["BindRadio model double"] = t => t.Model<double>(m => R.BindRadio(m, () => "1.5"), 0, Ticked(), 1.5),
        ["BindRadio model decimal"] = t => t.Model<decimal>(m => R.BindRadio(m, () => "1.5"), 0, Ticked(), 1.5m),
        ["BindRadio model DateTime"] = t => t.Model<DateTime>(m => R.BindRadio(m, () => "2026-12-07T09:30"), default, Ticked(), Noon),
        ["BindRadio enum signal"] = t => t.Signal<DayOfWeek>(s => R.BindRadio(s, () => "Friday"), DayOfWeek.Monday, Ticked(), DayOfWeek.Friday),
        ["BindRadio enum field"] = t => t.Field<DayOfWeek>(f => R.BindRadio(f, () => "Friday"), DayOfWeek.Monday, Ticked(), DayOfWeek.Friday),
        ["BindRadio enum model"] = t => t.Model<DayOfWeek>(m => R.BindRadio(m, () => "Friday"), DayOfWeek.Monday, Ticked(), DayOfWeek.Friday),

        // Selects.
        ["BindSelect signal string"] = t => t.Signal<string>(R.BindSelect, "a", Typed("b"), "b", "select"), // Html.Bind: input, which selects fire too
        ["BindSelect field string"] = t => t.Field<string>(R.BindSelect, "a", Typed("b"), "b", "select"), // Html.Bind: input, which selects fire too
        ["BindSelect model string"] = t => t.Model<string>(m => R.BindSelect(m), "a", Picked("b"), "b", "select"),
        ["BindSelect model int"] = t => t.Model<int>(m => R.BindSelect(m), 0, Picked("4"), 4, "select"),
        ["BindSelect model long"] = t => t.Model<long>(m => R.BindSelect(m), 0, Picked("4"), 4L, "select"),
        ["BindSelect model double"] = t => t.Model<double>(m => R.BindSelect(m), 0, Picked("0.25"), 0.25, "select"),
        ["BindSelect model decimal"] = t => t.Model<decimal>(m => R.BindSelect(m), 0, Picked("0.25"), 0.25m, "select"),
        ["BindSelect model DateTime"] = t => t.Model<DateTime>(m => R.BindSelect(m), default, Picked("2026-12-07T09:30"), Noon, "select"),
        ["BindSelect model bool"] = t => t.Model<bool>(m => R.BindSelect(m), false, Picked("true"), true, "select"),
        ["BindSelect enum signal"] = t => t.Signal<DayOfWeek>(s => R.BindSelect(s), DayOfWeek.Monday, Picked("Friday"), DayOfWeek.Friday, "select"),
        ["BindSelect enum field"] = t => t.Field<DayOfWeek>(f => R.BindSelect(f), DayOfWeek.Monday, Picked("Friday"), DayOfWeek.Friday, "select"),
        ["BindSelect signal string, offered"] = t => t.Signal<string>(R.BindSelect, "", Offered("b"), "b", "select"),
        ["BindSelect field string, offered"] = t => t.Field<string>(R.BindSelect, "", Offered("b"), "b", "select"),
        ["BindSelect model string, offered"] = t => t.Model<string>(m => R.BindSelect(m), "", Offered("b"), "b", "select"),
        ["BindSelect items, offered"] = t => t.Model<string>(m => Binding.BindSelect(m, () => L("a", "b"), s => s), "", Offered("b"), "b", "select"),
        ["BindSelect enum model"] = t => t.Model<DayOfWeek>(m => R.BindSelect(m), DayOfWeek.Monday, Picked("Friday"), DayOfWeek.Friday, "select"),

        // Multiple selects.
        ["BindMultiple string"] = t => t.Model<IReadOnlyList<string>>(m => R.BindMultiple(m), L<string>(), PickedAll("a", "c"), L("a", "c"), "select"),
        ["BindMultiple int"] = t => t.Model<IReadOnlyList<int>>(m => R.BindMultiple(m), L<int>(), PickedAll("1", "3"), L(1, 3), "select"),
        ["BindMultiple long"] = t => t.Model<IReadOnlyList<long>>(m => R.BindMultiple(m), L<long>(), PickedAll("1", "3"), L(1L, 3L), "select"),
        ["BindMultiple double"] = t => t.Model<IReadOnlyList<double>>(m => R.BindMultiple(m), L<double>(), PickedAll("0.5"), L(0.5), "select"),
        ["BindMultiple decimal"] = t => t.Model<IReadOnlyList<decimal>>(m => R.BindMultiple(m), L<decimal>(), PickedAll("0.5"), L(0.5m), "select"),
        ["BindMultiple DateTime"] = t => t.Model<IReadOnlyList<DateTime>>(m => R.BindMultiple(m), L<DateTime>(), PickedAll("2026-12-07T09:30"), L(Noon), "select"),
        ["BindMultiple enum signal"] = t => t.Signal<IReadOnlyList<DayOfWeek>>(s => R.BindMultiple(s), L<DayOfWeek>(), PickedAll("Friday"), L(DayOfWeek.Friday), "select"),
        ["BindMultiple enum field"] = t => t.Field<IReadOnlyList<DayOfWeek>>(f => R.BindMultiple(f), L<DayOfWeek>(), PickedAll("Friday"), L(DayOfWeek.Friday), "select"),
        ["BindMultiple enum model"] = t => t.Model<IReadOnlyList<DayOfWeek>>(m => R.BindMultiple(m), L<DayOfWeek>(), PickedAll("Friday"), L(DayOfWeek.Friday), "select"),

        // Dates, times, months and weeks.
        ["BindDate signal"] = t => t.Signal<string>(R.BindDate, "", Typed("2026-12-07"), "2026-12-07"),
        ["BindDate field"] = t => t.Field<string>(R.BindDate, "", Typed("2026-12-07"), "2026-12-07"),
        ["BindDate model string"] = t => t.Model<string>(m => R.BindDate(m), "", Typed("2026-12-07"), "2026-12-07"),
        ["BindDate model DateTime"] = t => t.Model<DateTime>(m => R.BindDate(m), default, Typed("2026-12-07"), new DateTime(2026, 12, 7)),
        ["BindDate model DateOnly"] = t => t.Model<DateOnly>(m => R.BindDate(m), default, Typed("2026-12-07"), new DateOnly(2026, 12, 7)),
        ["BindTime signal"] = t => t.Signal<string>(R.BindTime, "", Typed("09:30"), "09:30"),
        ["BindTime field"] = t => t.Field<string>(R.BindTime, "", Typed("09:30"), "09:30"),
        ["BindTime model string"] = t => t.Model<string>(m => R.BindTime(m), "", Typed("09:30"), "09:30"),
        ["BindTime model TimeSpan"] = t => t.Model<TimeSpan>(m => R.BindTime(m), default, Typed("09:30"), new TimeSpan(9, 30, 0)),
        ["BindTime model TimeOnly"] = t => t.Model<TimeOnly>(m => R.BindTime(m), default, Typed("09:30"), new TimeOnly(9, 30)),
        ["BindMonth signal"] = t => t.Signal<string>(R.BindMonth, "", Typed("2026-12"), "2026-12"),
        ["BindMonth field"] = t => t.Field<string>(R.BindMonth, "", Typed("2026-12"), "2026-12"),
        ["BindMonth model string"] = t => t.Model<string>(m => R.BindMonth(m), "", Typed("2026-12"), "2026-12"),
        ["BindMonth model DateTime"] = t => t.Model<DateTime>(m => R.BindMonth(m), default, Typed("2026-12"), new DateTime(2026, 12, 1)),
        ["BindWeek signal"] = t => t.Signal<string>(R.BindWeek, "", Typed("2026-W49"), "2026-W49"),
        ["BindWeek field"] = t => t.Field<string>(R.BindWeek, "", Typed("2026-W49"), "2026-W49"),
        ["BindWeek model string"] = t => t.Model<string>(m => R.BindWeek(m), "", Typed("2026-W49"), "2026-W49"),
        ["BindWeek model DateTime"] = t => t.Model<DateTime>(m => R.BindWeek(m), default, Typed("2026-W49"), new DateTime(2026, 11, 30)),

        // contenteditable, and text with a format or culture.
        ["BindText model"] = t => t.Model<string>(m => R.BindText(m), "", Typed("hi"), "hi", "div"),
        ["BindFormatted int"] = t => t.Model<int>(m => R.BindFormatted(m, "N0", null), 0, Typed("1,234"), 1234),
        ["BindFormatted long"] = t => t.Model<long>(m => R.BindFormatted(m, "N0", null), 0, Typed("9,000,000,000"), 9_000_000_000L),
        ["BindFormatted double"] = t => t.Model<double>(m => R.BindFormatted(m, "N2", null), 0, Typed("1,234.50"), 1234.5),
        ["BindFormatted decimal"] = t => t.Model<decimal>(m => R.BindFormatted(m, "N2", null), 0, Typed("1,234.50"), 1234.5m),
        ["BindFormatted DateTime"] = t => t.Model<DateTime>(m => R.BindFormatted(m, "dd/MM/yyyy", null), default, Typed("07/12/2026"), new DateTime(2026, 12, 7)),
        ["BindFormatted DateTime without a format"] = t => t.Model<DateTime>(m => R.BindFormatted(m, null, null), default, Typed("2026-12-07 09:30"), Noon),
    };

    public static TheoryData<string> Names => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_binder_writes_what_its_element_sends(string name) => Cases[name](this);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_offered_option_runs_After_and_leaves_the_field_untouched(bool items)
    {
        var field = new Field<string>("");
        var after = new List<string>();
        var options = new BindOptions { After = () => after.Add(field.Value) };
        var select = Mount("select", items
            ? Binding.BindSelect(field, () => L("a", "b"), s => s, options)
            : R.BindSelect(field, options));

        Fire(select, Offered("b"));

        Assert.Equal(new[] { "b" }, after);
        Assert.False(field.Touched);
        Assert.Equal("b", select.Properties["value"]);
    }
}
