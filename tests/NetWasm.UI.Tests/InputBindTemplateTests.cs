using NetWasm.UI.Dom;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary><c>@bind</c> in a template on each kind of input (<c>InputBinds.nwui</c>).</summary>
public class InputBindTemplateTests : RendererTest
{
    private InputBinds Mount()
    {
        var view = new InputBinds();
        App.Mount(view, "#app");
        return view;
    }

    private FakeDomHost.FakeNode ById(string id) =>
        Dom.Query("input", n => n.Attributes.TryGetValue("id", out var v) && v == id)
        ?? Dom.Query("div", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    private List<FakeDomHost.FakeNode> ByClass(string cls) =>
        Dom.QueryAll("input", n => n.Attributes.TryGetValue("class", out var v) && v == cls);

    private static string Prop(FakeDomHost.FakeNode node, string name) =>
        node.Properties.TryGetValue(name, out var v) ? v.ToString()! : "";

    private static bool Checked(FakeDomHost.FakeNode node) =>
        node.Properties.TryGetValue("checked", out var v) && v is true;

    private void Check(FakeDomHost.FakeNode node, bool on) =>
        Fire(node, new DomEvent("change", Prop(node, "value"), isChecked: on));

    [Fact]
    public void A_checkbox_binds_a_bool()
    {
        var view = Mount();
        var agree = ById("agree");

        Assert.False(Checked(agree));

        Check(agree, true);

        Assert.True(view.Agree.Value);
    }

    [Fact]
    public void Checkboxes_with_a_value_bind_a_list_of_strings()
    {
        var view = Mount();

        Assert.True(Checked(ById("tag-red")));
        Assert.False(Checked(ById("tag-green")));

        Check(ById("tag-green"), true);
        Assert.Equal(new[] { "red", "green" }, view.Tags.Value);
        Assert.Equal(1, view.Saves);

        Check(ById("tag-red"), false);
        Assert.Equal(new[] { "green" }, view.Tags.Value);
    }

    [Fact]
    public void Checkboxes_with_a_value_bind_a_list_of_numbers()
    {
        var view = Mount();
        var picks = ByClass("pick");

        Assert.Equal(new[] { false, true, false }, picks.Select(Checked));

        Check(picks[2], true);
        Check(picks[1], false);

        Assert.Equal(new[] { 3 }, view.Picks.Value);
        Assert.Equal(new[] { false, false, true }, picks.Select(Checked));
    }

    [Fact]
    public void A_radio_group_binds_a_number()
    {
        var view = Mount();
        var sizes = ByClass("size");

        Assert.Equal(new[] { false, true, false }, sizes.Select(Checked));

        Check(sizes[2], true);

        Assert.Equal(40, view.Size.Value);
        Assert.Equal(new[] { false, false, true }, sizes.Select(Checked));
    }

    [Fact]
    public void A_radio_group_binds_a_bool()
    {
        var view = Mount();

        Assert.True(Checked(ById("flag-no")));

        Check(ById("flag-yes"), true);

        Assert.True(view.Flag.Value);
    }

    [Fact]
    public void A_radio_button_with_options_follows_its_reactive_value()
    {
        var view = Mount();
        var live = ById("live");

        view.Choice.Value = "b";
        Check(live, true);

        Assert.Equal("b", view.Picked.Value);
        Assert.Equal(1, view.Saves);
        Assert.True(Checked(live));

        view.Choice.Value = "c";
        Assert.False(Checked(live));
    }

    [Fact]
    public void Range_inputs_bind_numbers()
    {
        var view = Mount();

        Assert.Equal("7", Prop(ById("volume"), "value"));
        Assert.Equal("0.5", Prop(ById("ratio"), "value"));

        Fire(ById("volume"), "input", "11");
        Fire(ById("ratio"), "input", "0.75");

        Assert.Equal(11, view.Volume.Value);
        Assert.Equal(0.75, view.Ratio.Value);
    }

    [Fact]
    public void Color_and_email_inputs_bind_strings()
    {
        var view = Mount();

        Assert.Equal("#336699", Prop(ById("color"), "value"));

        Fire(ById("color"), "input", "#ff0000");
        Fire(ById("email"), "input", "ada@example.com");

        Assert.Equal("#ff0000", view.Color.Value);
        Assert.Equal("ada@example.com", view.Email.Value);
    }

    [Fact]
    public void Month_and_week_inputs_use_their_own_forms()
    {
        var view = Mount();

        Assert.Equal("2026-12", Prop(ById("month"), "value"));
        Assert.Equal("2026-W53", Prop(ById("week"), "value"));

        Fire(ById("month"), "input", "2027-02");
        Fire(ById("week"), "input", "2027-W01");

        Assert.Equal(new DateTime(2027, 2, 1), view.Month.Value);
        Assert.Equal(new DateTime(2027, 1, 4), view.Week.Value);
    }

    [Fact]
    public void A_contenteditable_element_binds_its_text()
    {
        var view = Mount();
        var note = ById("note");

        Assert.Equal("Hello", Prop(note, "textContent"));

        Fire(note, "input", "Hello there");

        Assert.Equal("Hello there", view.Note.Value);
    }

    // ---- the ISO week form, which has the awkward edges ----

    [Theory]
    [InlineData(2027, 1, 1, "2026-W53")]   // a Friday: belongs to the last week of 2026
    [InlineData(2026, 12, 28, "2026-W53")]
    [InlineData(2025, 12, 29, "2026-W01")] // a Monday in December that starts 2026's first week
    [InlineData(2024, 12, 30, "2025-W01")]
    [InlineData(2021, 1, 3, "2020-W53")]
    [InlineData(2026, 6, 15, "2026-W25")]
    public void Weeks_follow_ISO_8601(int y, int m, int d, string week)
    {
        Assert.Equal(week, ValueText.FormatWeek(new DateTime(y, m, d)));
        Assert.True(ValueText.TryParseWeek(week, out var monday));
        Assert.Equal(DayOfWeek.Monday, monday.DayOfWeek);
        Assert.Equal(week, ValueText.FormatWeek(monday));
    }

    [Theory]
    [InlineData("2027-W53")] // 2027 has 52 weeks
    [InlineData("2026-W54")]
    [InlineData("2026-W00")]
    [InlineData("2026-W1")]
    [InlineData("2026W01")]
    [InlineData("2026-13")]
    public void Weeks_and_months_that_are_not_one_are_rejected(string text)
    {
        Assert.False(ValueText.TryParseWeek(text, out _));
        Assert.False(ValueText.TryParseMonth(text, out _));
    }
}
