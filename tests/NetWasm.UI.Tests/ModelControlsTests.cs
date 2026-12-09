using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The binders that need more from the browser: <c>&lt;select&gt;</c>, <c>&lt;select multiple&gt;</c>, IME composition and
/// <c>contenteditable</c>, and the <see cref="DomEvent.IsComposing"/> and <see cref="DomEvent.Values"/> fields behind them.
/// </summary>
public class ModelControlsTests : RendererTest
{
    private sealed record Fruit(string Name);

    private static readonly IReadOnlyList<Fruit> Fruits = new[] { new Fruit("Apple"), new Fruit("Banana"), new Fruit("Cherry") };

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private FakeDomHost.FakeNode MountOne(string tag, params Content[] content)
    {
        App.Mount(new Lambda(() => new Element("main", new Element(tag, content))), "#app");
        return Dom.Query(tag)!;
    }

    private static string Prop(FakeDomHost.FakeNode node, string name) =>
        node.Properties.TryGetValue(name, out var v) ? (string)v : "";

    private static bool BoolProp(FakeDomHost.FakeNode node, string name) =>
        node.Properties.TryGetValue(name, out var v) && (bool)v;

    private static DomEvent Composing(string type, string value) => new(type, value) { IsComposing = true };

    [Theory]
    [InlineData("1,5", false, 0)]
    [InlineData("1,000", false, 0)]
    [InlineData("12.5", true, 12.5)]
    [InlineData("-3", true, -3)]
    [InlineData("1e2", true, 100)]
    public void Template_decimals_read_the_same_invariant_forms_as_doubles(string text, bool parses, double expected)
    {
        Assert.Equal(parses, NetWasm.UI.Binding.ParseDecimal(text, out var d));
        Assert.Equal(parses, NetWasm.UI.Binding.ParseDouble(text, out _));
        Assert.Equal((decimal)expected, parses ? d : 0m);
    }

    // ---- the wire format ----

    [Fact]
    public void IsComposing_and_Values_round_trip()
    {
        var e = new DomEvent("change", "a") { IsComposing = true, Values = new[] { "a", "ß", "" } };

        var back = DomEvent.Decode("change", e.Encode());

        Assert.True(back.IsComposing);
        Assert.Equal(new[] { "a", "ß", "" }, back.Values);
        Assert.Equal("a", back.Value);
    }

    [Fact]
    public void An_empty_values_list_is_kept_apart_from_no_list()
    {
        var empty = DomEvent.Decode("change", new DomEvent("change") { Values = Array.Empty<string>() }.Encode());
        var none = DomEvent.Decode("change", new DomEvent("change", "x").Encode());

        Assert.Empty(empty.Values);
        Assert.Empty(none.Values);
        Assert.False(none.IsComposing);
    }

    [Fact]
    public void Payloads_without_the_input_section_still_decode()
    {
        var older = new DomEvent("pointerdown") { TargetId = 7, PointerType = "pen" };

        var back = DomEvent.Decode("pointerdown", older.Encode());

        Assert.Equal(7, back.TargetId);
        Assert.Equal("pen", back.PointerType);
        Assert.False(back.IsComposing);
        Assert.Empty(back.Values);
    }

    [Fact]
    public void The_input_section_keeps_the_extended_fields()
    {
        var e = new DomEvent("input", "x") { TargetId = 3, NewState = "open", PointerType = "mouse", IsComposing = true };

        var back = DomEvent.Decode("input", e.Encode());

        Assert.Equal(3, back.TargetId);
        Assert.Equal("open", back.NewState);
        Assert.Equal("mouse", back.PointerType);
        Assert.True(back.IsComposing);
    }

    [Fact]
    public void A_handler_of_the_apps_own_sees_the_composition_without_any_binder()
    {
        // Input data is read when a handler asks for it, not only when a binder exists.
        var seen = new List<bool>();
        var input = MountOne("input", OnInput(e => seen.Add(e.IsComposing)));

        Fire(input, Composing("input", "k"));
        Fire(input, new DomEvent("input", "k"));

        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public void A_handler_of_the_apps_own_sees_the_selected_values_without_any_binder()
    {
        IReadOnlyList<string>? seen = null;
        var select = MountOne("select", OnChange(e => seen = e.Values));

        Fire(select, new DomEvent("change", "a") { Values = new[] { "a", "c" } });

        Assert.Equal(new[] { "a", "c" }, seen);
    }

    [Fact]
    public void Values_read_twice_or_from_a_copy_are_the_same()
    {
        var decoded = DomEvent.Decode("change", new DomEvent("change", "a") { Values = new[] { "a", "b" } }.Encode());
        var copy = decoded;

        Assert.Equal(new[] { "a", "b" }, copy.Values);
        Assert.Equal(new[] { "a", "b" }, decoded.Values);
        Assert.Same(decoded.Values, decoded.Values);
    }

    [Fact]
    public void A_copy_made_with_with_does_not_change_the_original()
    {
        var decoded = DomEvent.Decode("input", new DomEvent("input", "x") { IsComposing = true, Values = new[] { "x" } }.Encode());

        var notComposing = decoded with { IsComposing = false };
        var otherValues = decoded with { Values = new[] { "y" } };

        Assert.False(notComposing.IsComposing);
        Assert.Equal(new[] { "x" }, notComposing.Values);
        Assert.True(otherValues.IsComposing);
        Assert.Equal(new[] { "y" }, otherValues.Values);
        Assert.True(decoded.IsComposing);
        Assert.Equal(new[] { "x" }, decoded.Values);
    }

    [Fact]
    public void IsComposing_and_Values_set_in_either_order_are_both_kept()
    {
        var first = new DomEvent("input") { IsComposing = true, Values = new[] { "a" } };
        var second = new DomEvent("input") { Values = new[] { "a" }, IsComposing = true };

        Assert.True(first.IsComposing);
        Assert.Equal(new[] { "a" }, first.Values);
        Assert.True(second.IsComposing);
        Assert.Equal(new[] { "a" }, second.Values);
    }

    [Fact]
    public void NewState_and_input_data_set_in_any_order_are_all_kept()
    {
        var a = new DomEvent("toggle") { NewState = "open", IsComposing = true, Values = new[] { "a" } };
        var b = new DomEvent("toggle") { Values = new[] { "a" }, NewState = "open", IsComposing = true };
        var c = new DomEvent("toggle") { IsComposing = true, Values = new[] { "a" }, NewState = "open" };

        foreach (var e in new[] { a, b, c })
        {
            Assert.Equal("open", e.NewState);
            Assert.True(e.IsComposing);
            Assert.Equal(new[] { "a" }, e.Values);
        }
    }

    [Fact]
    public void NewState_and_input_data_survive_encoding_and_copies()
    {
        var decoded = DomEvent.Decode("toggle", new DomEvent("toggle") { NewState = "closed", Values = new[] { "x", "😀" } }.Encode());
        var reopened = decoded with { NewState = "open" };
        var composing = decoded with { IsComposing = true };

        Assert.Equal("closed", decoded.NewState);
        Assert.Equal(new[] { "x", "😀" }, decoded.Values);
        Assert.Equal("open", reopened.NewState);
        Assert.Equal(new[] { "x", "😀" }, reopened.Values);
        Assert.Equal("closed", composing.NewState);
        Assert.True(composing.IsComposing);
        Assert.False(decoded.IsComposing);
    }

    [Fact]
    public void A_toggle_event_has_its_NewState_and_no_input_data()
    {
        var decoded = DomEvent.Decode("toggle", new DomEvent("toggle") { NewState = "open", PointerType = "pen" }.Encode());

        Assert.Equal("open", decoded.NewState);
        Assert.Equal("pen", decoded.PointerType);
        Assert.False(decoded.IsComposing);
        Assert.Empty(decoded.Values);
        Assert.Equal(string.Empty, default(DomEvent).NewState);
    }

    [Fact]
    public void An_event_without_input_data_has_none()
    {
        var plain = new DomEvent("input", "x");
        var decoded = DomEvent.Decode("click", new DomEvent("click") { TargetId = 4 }.Encode());

        Assert.False(plain.IsComposing);
        Assert.Empty(plain.Values);
        Assert.False(decoded.IsComposing);
        Assert.Empty(decoded.Values);
        Assert.False(default(DomEvent).IsComposing);
        Assert.Empty(default(DomEvent).Values);
    }

    [Fact]
    public void A_row_events_input_data_is_read_after_its_header()
    {
        // A row's events arrive with the row's first node id and the listener's slot (5 bytes) before the payload.
        var payload = new DomEvent("change", "b") { Values = new[] { "b", "ç" } }.Encode();
        var withHeader = new byte[5 + payload.Length];
        payload.CopyTo(withHeader, 5);

        var e = DomEvent.Decode("change", withHeader, 5);

        Assert.Equal("b", e.Value);
        Assert.Equal(new[] { "b", "ç" }, e.Values);
    }

    // ---- IME composition ----

    [Fact]
    public void Text_binder_waits_for_the_composition_to_end()
    {
        var text = new Signal<string>("");
        var input = MountOne("input", Spread(Bind((Model<string>)text)));

        Fire(input, Composing("input", "k"));
        Fire(input, Composing("input", "か"));

        Assert.Equal("", text.Value);

        Fire(input, "compositionend", "か");

        Assert.Equal("か", text.Value);
    }

    [Fact]
    public void Composition_text_is_not_overwritten_by_the_model()
    {
        var text = new Signal<string>("x");
        var input = MountOne("input", Spread(Bind((Model<string>)text)));

        Fire(input, Composing("input", "xか"));
        Fire(input, "compositionend", "xか");

        Assert.Equal("xか", Prop(input, "value"));
        Assert.Equal("xか", text.Value);
    }

    [Fact]
    public void Number_binder_respects_composition_too()
    {
        var n = new Signal<int>(1);
        var input = MountOne("input", Spread(Bind(n)));

        Fire(input, Composing("input", "２"));
        Assert.Equal(1, n.Value);

        Fire(input, "compositionend", "2");
        Assert.Equal(2, n.Value);
    }

    // ---- select ----

    [Fact]
    public void Select_shows_the_key_of_the_model_and_a_change_picks_the_item()
    {
        var fruit = new Signal<Fruit>(Fruits[1]);
        var select = MountOne("select", Spread(BindSelect<Fruit>(fruit, () => Fruits, f => f.Name)));

        Assert.Equal("Banana", Prop(select, "value"));

        Fire(select, "change", "Cherry");

        Assert.Same(Fruits[2], fruit.Value);

        fruit.Value = Fruits[0];

        Assert.Equal("Apple", Prop(select, "value"));
    }

    [Fact]
    public void Select_ignores_a_key_that_is_not_an_item()
    {
        var fruit = new Signal<Fruit>(Fruits[1]);
        var select = MountOne("select", Spread(BindSelect<Fruit>(fruit, () => Fruits, f => f.Name)));

        Fire(select, "change", "Durian");

        Assert.Same(Fruits[1], fruit.Value);
    }

    [Fact]
    public void Select_reads_the_current_items_on_change()
    {
        var items = new Signal<IReadOnlyList<Fruit>>(new[] { Fruits[0] });
        var fruit = new Signal<Fruit>(Fruits[0]);
        var select = MountOne("select", Spread(BindSelect<Fruit>(fruit, () => items.Value, f => f.Name)));

        items.Value = Fruits;
        Fire(select, "change", "Cherry");

        Assert.Same(Fruits[2], fruit.Value);
    }

    [Fact]
    public void Select_of_an_enum_or_number()
    {
        var day = new Signal<DayOfWeek>(DayOfWeek.Monday);
        var days = Enum.GetValues<DayOfWeek>();
        var select = MountOne("select", Spread(BindSelect<DayOfWeek>(day, () => days, d => ((int)d).ToString())));

        Assert.Equal("1", Prop(select, "value"));

        Fire(select, "change", "5");

        Assert.Equal(DayOfWeek.Friday, day.Value);
    }

    [Fact]
    public void Select_with_a_field_gets_its_attributes_and_is_touched_on_change()
    {
        var fruit = new Field<Fruit>(Fruits[0]);
        var select = MountOne("select", Spread(BindSelect<Fruit>(fruit, () => Fruits, f => f.Name)));

        Assert.Equal(fruit.Id, select.Attributes["id"]);

        Fire(select, "change", "Banana");

        Assert.True(fruit.Touched);
    }

    [Fact]
    public void Select_arguments_are_checked()
    {
        var fruit = new Signal<Fruit>(Fruits[0]);
        Assert.Throws<ArgumentNullException>(() => BindSelect<Fruit>(fruit, null!, f => f.Name));
        Assert.Throws<ArgumentNullException>(() => BindSelect<Fruit>(fruit, () => Fruits, null!));
    }

    // ---- select multiple ----

    [Fact]
    public void Multiple_select_writes_the_selected_items_in_item_order()
    {
        var basket = new Signal<IReadOnlyList<Fruit>>(Array.Empty<Fruit>());
        var select = MountOne("select", Spread(BindMultiple<Fruit>(basket, () => Fruits, f => f.Name)));

        Assert.True(select.Attributes.ContainsKey("multiple"));

        Fire(select, new DomEvent("change", "Cherry") { Values = new[] { "Cherry", "Apple", "Durian" } });

        Assert.Equal(new[] { Fruits[0], Fruits[2] }, basket.Value);

        Fire(select, new DomEvent("change") { Values = Array.Empty<string>() });

        Assert.Empty(basket.Value);
    }

    [Fact]
    public void Options_show_the_items_in_the_list_with_one_binder_on_the_select()
    {
        var basket = new Signal<IReadOnlyList<Fruit>>(new[] { Fruits[1] });
        App.Mount(new Lambda(() => Html.Select(
            Spread(BindMultiple<Fruit>(basket, () => Fruits, f => f.Name)),
            Each(() => Fruits, f => f.Name, f => Option(Value(f.Name), f.Name)))), "#app");
        var options = Dom.QueryAll("option");

        Assert.Equal(new[] { false, true, false }, options.Select(o => o.IsSelected));

        basket.Value = new[] { Fruits[0], Fruits[2] };

        Assert.Equal(new[] { true, false, true }, options.Select(o => o.IsSelected));
    }

    [Fact]
    public void Options_added_later_show_the_selection()
    {
        var items = new Signal<IReadOnlyList<string>>(new[] { "a" });
        var picked = new Signal<IReadOnlyList<string>>(new[] { "b" });
        App.Mount(new Lambda(() => Html.Select(
            Spread(BindMultiple(picked)),
            Each(() => items.Value, x => x, x => Option(Value(x), x)))), "#app");

        items.Value = new[] { "a", "b", "c" };

        Assert.Equal(new[] { false, true, false }, Dom.QueryAll("option").Select(o => o.IsSelected));
    }

    [Fact]
    public void Multiple_select_sends_the_keys_of_the_list_and_nothing_per_option()
    {
        var picked = new Signal<IReadOnlyList<int>>(new[] { 2, 30 });
        var select = MountOne("select", Spread(BindMultiple(picked)), Option(Value("2"), "two"), Option(Value("30"), "thirty"));

        Assert.Equal(new HashSet<string> { "2", "30" }, select.SelectedValues);
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetBoolProperty");
    }

    public static TheoryData<string, string[], string[]> TypedLists => new()
    {
        // type, option values in the DOM, the values the user picks
        { "int", new[] { "1", "-2", "300" }, new[] { "-2", "300" } },
        { "long", new[] { "9007199254740993", "1" }, new[] { "9007199254740993" } },
        { "double", new[] { "0.1", "1.5", "1E+21" }, new[] { "0.1", "1E+21" } },
        { "decimal", new[] { "0.10", "12.5", "-3" }, new[] { "0.10", "-3" } },
        { "DateTime", new[] { "2026-12-07T09:30", "2024-02-29T00:00", "2026-01-01T23:59:59.5" }, new[] { "2024-02-29T00:00", "2026-01-01T23:59:59.5" } },
        { "string", new[] { "", " a ", "ß" }, new[] { "", "ß" } },
    };

    /// <summary>
    /// A typed list round-trips through option values: a change parses the picked strings, and the model's values,
    /// formatted again, select exactly those options.
    /// </summary>
    [Theory]
    [MemberData(nameof(TypedLists))]
    public void Typed_lists_round_trip_through_option_values(string type, string[] optionValues, string[] picked)
    {
        var options = optionValues.Select(v => (Content)Option(Value(v), v)).ToArray();
        FakeDomHost.FakeNode select;
        Func<object> value;
        switch (type)
        {
            case "int": { var s = new Signal<IReadOnlyList<int>>(Array.Empty<int>()); select = MountOne("select", options.Prepend(Spread(BindMultiple(s))).ToArray()); value = () => s.Value; break; }
            case "long": { var s = new Signal<IReadOnlyList<long>>(Array.Empty<long>()); select = MountOne("select", options.Prepend(Spread(BindMultiple(s))).ToArray()); value = () => s.Value; break; }
            case "double": { var s = new Signal<IReadOnlyList<double>>(Array.Empty<double>()); select = MountOne("select", options.Prepend(Spread(BindMultiple(s))).ToArray()); value = () => s.Value; break; }
            case "decimal": { var s = new Signal<IReadOnlyList<decimal>>(Array.Empty<decimal>()); select = MountOne("select", options.Prepend(Spread(BindMultiple(s))).ToArray()); value = () => s.Value; break; }
            case "DateTime": { var s = new Signal<IReadOnlyList<DateTime>>(Array.Empty<DateTime>()); select = MountOne("select", options.Prepend(Spread(BindMultiple(s))).ToArray()); value = () => s.Value; break; }
            default: { var s = new Signal<IReadOnlyList<string>>(Array.Empty<string>()); select = MountOne("select", options.Prepend(Spread(BindMultiple(s))).ToArray()); value = () => s.Value; break; }
        }

        Fire(select, new DomEvent("change") { Values = picked });

        Assert.Equal(picked.Length, ((System.Collections.ICollection)value()).Count);
        Assert.Equal(picked, Dom.QueryAll("option").Where(o => o.IsSelected).Select(o => o.OptionValue));
    }

    [Fact]
    public void Typed_values_are_parsed_without_the_culture()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var prices = new Signal<IReadOnlyList<decimal>>(new[] { 1.5m });
            var select = MountOne("select", Spread(BindMultiple(prices)));

            Assert.Equal(new HashSet<string> { "1.5" }, select.SelectedValues);

            Fire(select, new DomEvent("change") { Values = new[] { "2.25" } });

            Assert.Equal(new[] { 2.25m }, prices.Value);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Values_that_do_not_parse_are_left_out()
    {
        var picked = new Signal<IReadOnlyList<int>>(Array.Empty<int>());
        var select = MountOne("select", Spread(BindMultiple(picked)));

        Fire(select, new DomEvent("change") { Values = new[] { "1", "x", "", "2.5", "3" } });

        Assert.Equal(new[] { 1, 3 }, picked.Value);
    }

    [Fact]
    public void Multiple_select_of_an_enum_uses_a_key()
    {
        var days = new Signal<IReadOnlyList<DayOfWeek>>(new[] { DayOfWeek.Monday });
        var all = Enum.GetValues<DayOfWeek>();
        var select = MountOne("select", Spread(BindMultiple<DayOfWeek>(days, () => all, d => ((int)d).ToString())));

        Assert.Equal(new HashSet<string> { "1" }, select.SelectedValues);

        Fire(select, new DomEvent("change") { Values = new[] { "5", "0" } });

        Assert.Equal(new[] { DayOfWeek.Sunday, DayOfWeek.Friday }, days.Value);
    }

    [Fact]
    public void Multiple_select_with_a_field_is_touched_on_change()
    {
        var basket = new Field<IReadOnlyList<Fruit>>(Array.Empty<Fruit>());
        var select = MountOne("select", Spread(BindMultiple<Fruit>(basket, () => Fruits, f => f.Name)));

        Fire(select, new DomEvent("change") { Values = new[] { "Apple" } });

        Assert.Equal(new[] { Fruits[0] }, basket.Value);
        Assert.True(basket.Touched);
        Assert.Equal(basket.Id, select.Attributes["id"]);
    }

    // ---- a single select, date and time inputs, typed values as text ----

    [Fact]
    public void A_single_select_binds_a_number_with_Bind()
    {
        var size = new Signal<double>(1.5);
        var select = MountOne("select", Spread(Bind(size)), Option(Value("1.5"), "M"), Option(Value("2.25"), "L"));

        Assert.Equal("1.5", Prop(select, "value"));

        Fire(select, "change", "2.25");

        Assert.Equal(2.25, size.Value);
    }

    [Fact]
    public void A_date_input_shows_and_reads_yyyy_MM_dd()
    {
        var day = new Signal<DateTime>(new DateTime(2024, 2, 29, 15, 45, 0));
        var input = MountOne("input", Type("date"), Spread(BindDate(day)));

        Assert.Equal("2024-02-29", Prop(input, "value"));

        Fire(input, "input", "2026-12-07");

        Assert.Equal(new DateTime(2026, 12, 7), day.Value);
        Assert.Equal(DateTimeKind.Unspecified, day.Value.Kind);
    }

    [Theory]
    [InlineData("2026-02-29")]
    [InlineData("2026-13-01")]
    [InlineData("26-12-07")]
    [InlineData("2026-12-07T10:00")]
    [InlineData("")]
    public void A_date_that_is_not_one_leaves_the_model(string text)
    {
        var day = new Signal<DateTime>(new DateTime(2000, 1, 1));
        var input = MountOne("input", Type("date"), Spread(BindDate(day)));

        Fire(input, "input", text);

        Assert.Equal(new DateTime(2000, 1, 1), day.Value);
    }

    [Theory]
    [InlineData("09:05", 9, 5, 0, 0, "09:05")]
    [InlineData("23:59:59", 23, 59, 59, 0, "23:59:59")]
    [InlineData("00:00:01.5", 0, 0, 1, 500, "00:00:01.500")]
    public void A_time_input_shows_and_reads_HH_mm(string text, int h, int m, int sec, int ms, string shown)
    {
        var time = new Signal<TimeSpan>(TimeSpan.Zero);
        var input = MountOne("input", Type("time"), Spread(BindTime(time)));

        Assert.Equal("00:00", Prop(input, "value"));

        Fire(input, "change", text);

        Assert.Equal(new TimeSpan(0, h, m, sec, ms), time.Value);
        Assert.Equal(shown, Prop(input, "value"));
    }

    [Theory]
    [InlineData("24:00")]
    [InlineData("9:05")]
    [InlineData("09:60")]
    [InlineData("09:05:00.1234")]
    [InlineData("09:05:1")]
    [InlineData("09:05:6x")]
    [InlineData("09:05:60")]
    [InlineData("09:05-10")]
    [InlineData("0x:05")]
    public void A_time_that_is_not_one_leaves_the_model(string text)
    {
        var time = new Signal<TimeSpan>(TimeSpan.FromHours(1));
        var input = MountOne("input", Type("time"), Spread(BindTime(time)));

        Fire(input, "input", text);

        Assert.Equal(TimeSpan.FromHours(1), time.Value);
    }

    [Fact]
    public void BindMultiple_with_items_rejects_null_items_and_key()
    {
        var list = (Model<IReadOnlyList<Fruit>>)new Signal<IReadOnlyList<Fruit>>(Array.Empty<Fruit>());

        Assert.Throws<ArgumentNullException>(() => BindMultiple(list, null!, f => f.Name));
        Assert.Throws<ArgumentNullException>(() => BindMultiple(list, () => Fruits, null!));
    }

    [Fact]
    public void BindOptions_keeps_its_AfterAsync()
    {
        Func<Task> save = () => Task.CompletedTask;

        Assert.Same(save, new BindOptions { AfterAsync = save }.AfterAsync);
        Assert.Null(new BindOptions().AfterAsync);
    }

    [Fact]
    public void The_fake_host_reads_an_unbound_options_selected_state_from_its_property_or_attribute()
    {
        App.Mount(new Lambda(() => new Element("main",
            Select(Option(Value("a"), "A"), Option(Value("b"), Attr("selected", ""), "B")),
            Div(Option(Value("c"), Attr("selected", ""), "C")))), "#app");
        var options = Dom.QueryAll("option");

        Assert.Equal(new[] { false, true, true }, options.Select(o => o.IsSelected));
    }

    // ---- attribute values: ModelAttrStr (model binding) and AttrStr (everything else) ----

    [Fact]
    public void Template_attribute_values_use_the_forms_the_binders_read()
    {
        Assert.Equal("2026-12-07T09:30", TemplateRuntime.ModelAttrStr(new DateTime(2026, 12, 7, 9, 30, 0)));
        Assert.Equal("2026-12-07T09:30:05", TemplateRuntime.ModelAttrStr(new DateTime(2026, 12, 7, 9, 30, 5)));
        Assert.Equal("2026-12-07T09:30:05.250", TemplateRuntime.ModelAttrStr(new DateTime(2026, 12, 7, 9, 30, 5, 250)));
        Assert.Equal("2026-12-07T00:00", TemplateRuntime.ModelAttrStr((DateTime?)new DateTime(2026, 12, 7)));
        Assert.Null(TemplateRuntime.ModelAttrStr((DateTime?)null));
        Assert.Equal("0001-01-01T00:00", TemplateRuntime.ModelAttrStr(DateTime.MinValue));
        Assert.Equal("2026-12-07", TemplateRuntime.ModelAttrStr(new DateOnly(2026, 12, 7)));
        Assert.Equal("2026-12-07", TemplateRuntime.ModelAttrStr((DateOnly?)new DateOnly(2026, 12, 7)));
        Assert.Null(TemplateRuntime.ModelAttrStr((DateOnly?)null));
        Assert.Equal("09:30", TemplateRuntime.ModelAttrStr(new TimeOnly(9, 30)));
        Assert.Equal("23:59:59.999", TemplateRuntime.ModelAttrStr(new TimeOnly(23, 59, 59, 999)));
        Assert.Equal("09:30", TemplateRuntime.ModelAttrStr((TimeOnly?)new TimeOnly(9, 30)));
        Assert.Null(TemplateRuntime.ModelAttrStr((TimeOnly?)null));
    }

    [Fact]
    public void The_model_attribute_helper_writes_everything_else_as_attr_str_does()
    {
        Assert.Equal("1.5", TemplateRuntime.ModelAttrStr(1.5));
        Assert.Equal("0.10", TemplateRuntime.ModelAttrStr(0.10m));
        Assert.Equal("-2", TemplateRuntime.ModelAttrStr(-2));
        Assert.Equal("9007199254740993", TemplateRuntime.ModelAttrStr(9007199254740993L));
        Assert.Equal("true", TemplateRuntime.ModelAttrStr(true));
        Assert.Equal("false", TemplateRuntime.ModelAttrStr((bool?)false));
        Assert.Null(TemplateRuntime.ModelAttrStr((bool?)null));
        Assert.Equal("a b", TemplateRuntime.ModelAttrStr("a b"));
        Assert.Null(TemplateRuntime.ModelAttrStr((string?)null));
        Assert.Equal("Monday", TemplateRuntime.ModelAttrStr(DayOfWeek.Monday));
        Assert.Equal("01:00:00", TemplateRuntime.ModelAttrStr(TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Without_model_binding_date_attributes_keep_their_culture_form()
    {
        // Templates built without NetWasmUIModelBinding call AttrStr, which writes dates as it did before.
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var when = new DateTime(2026, 12, 7, 21, 51, 39);
            Assert.Equal(when.ToString(), TemplateRuntime.AttrStr(when));
            Assert.Equal("07.12.2026 21:51:39", TemplateRuntime.AttrStr(when));
            Assert.Equal(when.ToString(), TemplateRuntime.AttrStr((DateTime?)when));
            Assert.Null(TemplateRuntime.AttrStr((DateTime?)null));
            Assert.Equal(new DateOnly(2026, 12, 7).ToString(), TemplateRuntime.AttrStr(new DateOnly(2026, 12, 7)));
            Assert.Equal(new TimeOnly(9, 30).ToString(), TemplateRuntime.AttrStr(new TimeOnly(9, 30)));
            Assert.Equal("true", TemplateRuntime.AttrStr(true));
            Assert.Null(TemplateRuntime.AttrStr((bool?)null));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Template_attribute_values_ignore_the_culture()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            Assert.Equal("1.5", TemplateRuntime.AttrStr(1.5));
            Assert.Equal("1.5", TemplateRuntime.ModelAttrStr(1.5));
            Assert.Equal("2026-12-07T09:30", TemplateRuntime.ModelAttrStr(new DateTime(2026, 12, 7, 9, 30, 0)));
            Assert.Equal("2026-12-07", TemplateRuntime.ModelAttrStr(new DateOnly(2026, 12, 7)));
            Assert.Equal("09:30", TemplateRuntime.ModelAttrStr(new TimeOnly(9, 30)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    // ---- contenteditable ----

    [Fact]
    public void BindText_shows_the_model_and_writes_what_is_typed_without_rewriting_the_element()
    {
        var note = new Signal<string>("Hello");
        var div = MountOne("div", Spread(BindText(note)));

        Assert.Equal("Hello", Prop(div, "innerText"));
        Dom.Log.Clear();

        Fire(div, "input", "Hello w");

        Assert.Equal("Hello w", note.Value);
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetProperty");
    }

    [Fact]
    public void BindText_shows_a_change_from_elsewhere()
    {
        var note = new Signal<string>("Hello");
        var div = MountOne("div", Spread(BindText(note)));

        Fire(div, "input", "Hello w");
        note.Value = "Reset";

        Assert.Equal("Reset", Prop(div, "innerText"));
    }

    [Fact]
    public void BindText_keeps_line_breaks_both_ways()
    {
        var note = new Signal<string>("One\nTwo");
        var div = MountOne("div", Spread(BindText(note)));

        // Shown through innerText, which turns each \n into a <br>.
        Assert.Equal("One\nTwo", Prop(div, "innerText"));
        Dom.Log.Clear();

        Fire(div, "input", "One\nTwo\nThree");

        Assert.Equal("One\nTwo\nThree", note.Value);
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetProperty");

        Fire(div, "blur", "One\nTwo\nThree");

        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetProperty");
    }

    [Fact]
    public void BindText_with_trim_keeps_the_typed_text_until_blur()
    {
        var note = new Signal<string>("");
        var div = MountOne("div", Spread(BindText(((Model<string>)note).Modify(new ModelModifier<string>(static v => v.Trim())))));
        Dom.Log.Clear();

        Fire(div, "input", "Ada ");

        Assert.Equal("Ada", note.Value);
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetProperty");

        Fire(div, "blur", "Ada ");

        Assert.Equal("Ada", Prop(div, "innerText"));
    }

    [Fact]
    public void BindText_waits_for_the_composition_to_end()
    {
        var note = new Signal<string>("");
        var div = MountOne("div", Spread(BindText(note)));

        Fire(div, Composing("input", "か"));
        Assert.Equal("", note.Value);

        Fire(div, "compositionend", "か");
        Assert.Equal("か", note.Value);
    }

    [Fact]
    public void BindText_runs_after_in_the_same_batch()
    {
        var note = new Signal<string>("");
        var saved = new List<string>();
        var div = MountOne("div", Spread(BindText(note, new BindOptions { After = () => saved.Add(note.Value) })));

        Fire(div, "input", "a");

        Assert.Equal(new[] { "a" }, saved);
    }
}
