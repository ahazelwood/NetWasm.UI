using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Model binding in a template (<c>ModelBinds.nwui</c>, built with <c>NetWasmUIModelBinding</c> on): the generator's
/// two passes, binding plain properties and <c>@foreach</c> rows, a component's <see cref="Model{T}"/>,
/// <c>@bind:format</c> and <c>@bind:culture</c>, enums, an async <c>@bind:after</c> and a typed form field.
/// </summary>
public class ModelBindTemplateTests : RendererTest
{
    private readonly List<Exception> errors = new();

    private ModelBinds Mount()
    {
        App.OnError = errors.Add;
        var view = new ModelBinds();
        App.Mount(view, "#app");
        return view;
    }

    private FakeDomHost.FakeNode ById(string id) =>
        Dom.Query("input", n => n.Attributes.TryGetValue("id", out var v) && v == id)
        ?? Dom.Query("select", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    private List<FakeDomHost.FakeNode> ByClass(string cls) =>
        Dom.QueryAll("input", n => n.Attributes.TryGetValue("class", out var v) && v == cls);

    private static string Prop(FakeDomHost.FakeNode node, string name) =>
        node.Properties.TryGetValue(name, out var v) ? v.ToString()! : "";

    private static bool Checked(FakeDomHost.FakeNode node) =>
        node.Properties.TryGetValue("checked", out var v) && v is true;

    private void Type(FakeDomHost.FakeNode node, string text)
    {
        Fire(node, "input", text);
        Fire(node, "change", text);
    }

    private void Check(FakeDomHost.FakeNode node, bool on) =>
        Fire(node, new DomEvent("change", Prop(node, "value"), isChecked: on));

    // ---- @bind on values that aren't signals ----

    [Fact]
    public void A_plain_property_is_shown_and_assigned()
    {
        var view = Mount();
        var name = ById("name");

        Assert.Equal("Ada", Prop(name, "value"));

        Type(name, "Grace");

        Assert.Equal("Grace", view.Person.Name);
    }

    [Fact]
    public void A_plain_number_property_on_a_number_input_is_parsed()
    {
        var view = Mount();
        var age = ById("age");

        Assert.Equal("36", Prop(age, "value"));

        Type(age, "37");

        Assert.Equal(37, view.Person.Age);
    }

    [Fact]
    public void Each_row_of_a_foreach_binds_its_own_item()
    {
        var view = Mount();
        var rows = ByClass("row");

        Assert.Equal(new[] { "one", "two" }, rows.Select(r => Prop(r, "value")));

        Type(rows[1], "deux");
        Type(ById("first-row"), "un");

        Assert.Equal(new[] { "un", "deux" }, view.Rows.Select(r => r.Title));
    }

    [Fact]
    public void A_component_model_binds_a_plain_property_or_a_signal()
    {
        var view = Mount();
        var editors = ByClass("model-editor");

        Assert.Equal(new[] { "Ada", "ace" }, editors.Select(e => Prop(e, "value")));

        Type(editors[0], "Lin");
        Type(editors[1], "pro");

        Assert.Equal("Lin", view.Person.Name);
        Assert.Equal("pro", view.Nick.Value);
    }

    [Fact]
    public void A_model_passed_on_to_an_inferred_generic_tag_infers_from_it()
    {
        // ModelForward has a Model<string> of its own and passes it on: TValue is string, and writes reach the source.
        App.OnError = errors.Add;
        var nick = new Signal<string>("ace");
        App.Mount(new ModelForward { Value = nick }, "#app");
        var editor = ByClass("g-model-editor").Single();
        var type = Dom.Query("span", n => n.Attributes.TryGetValue("class", out var v) && v == "g-model-type")!;

        Assert.Equal(("String", "ace"), (type.Children[0].Text, Prop(editor, "value")));

        Type(editor, "pro");

        Assert.Equal("pro", nick.Value);
        Assert.Empty(errors);
    }

    // #92 follow-up: on a generic tag whose TValue is inferred from @bind-Value (GenericModelBinds.nwui).
    [Fact]
    public void A_generic_component_infers_its_type_from_a_bound_model_and_writes_back()
    {
        App.OnError = errors.Add;
        var view = new GenericModelBinds();
        App.Mount(view, "#app");
        var editors = ByClass("g-model-editor");
        var types = Dom.QueryAll("span", n => n.Attributes.TryGetValue("class", out var v) && v == "g-model-type");

        Assert.Equal(new[] { "String", "Int32", "String", "String", "Int32" }, types.Select(t => t.Children[0].Text));
        Assert.Equal(new[] { "Ada", "36", "Ada", "ace", "2" }, editors.Select(e => Prop(e, "value")));

        Type(editors[0], "Lin");
        Assert.Equal("Lin", view.Person.Name);
        Type(editors[1], "41");
        Assert.Equal(41, view.Person.Age);
        Type(editors[2], "Mae");
        Assert.Equal("Mae", view.Person.Name);
        Type(editors[3], "pro");
        Assert.Equal("pro", view.Nick.Value);
        Type(editors[4], "7");
        Assert.Equal(7, view.Quantity.Value);
        Assert.Empty(errors);
    }

    // ---- @bind:format and @bind:culture ----

    [Fact]
    public void A_format_shows_the_number_and_reads_it_back()
    {
        var view = Mount();
        var price = ById("price");

        Assert.Equal("1,234.50", Prop(price, "value"));

        Type(price, "2,000.25");

        Assert.Equal(2000.25m, view.Price.Value);
        Assert.Equal("2,000.25", Prop(price, "value"));
    }

    // With a format or culture, text is read as loosely as .NET formats it: separators, a sign in parentheses, the
    // culture's currency symbol and an exponent are all taken, so what a format such as "N2" or "C" shows reads back.
    [Theory]
    [InlineData("(5.00)", -5)]
    [InlineData("1e3", 1000)]
    [InlineData("¤7", 7)]
    [InlineData(" 1,2,3 ", 123)]
    public void A_formatted_number_is_read_in_any_form_the_culture_formats(string text, double expected)
    {
        var view = Mount();
        var price = ById("price");

        Type(price, text);

        Assert.Equal((decimal)expected, view.Price.Value);
    }

    [Fact]
    public void A_culture_given_as_a_format_provider_sets_the_separators()
    {
        var view = Mount();
        var comma = ById("comma");

        Assert.Equal("2,5", Prop(comma, "value"));

        Type(comma, "3,75");

        Assert.Equal(3.75, view.Amount.Value);
    }

    [Fact]
    public void A_date_format_must_match_and_text_that_does_not_keeps_the_value()
    {
        var view = Mount();
        var due = ById("due");

        Assert.Equal("07/12/2026", Prop(due, "value"));

        Fire(due, "change", "2026-12-24");
        Assert.Equal(new DateTime(2026, 12, 7), view.Due.Value);
        Assert.Equal("07/12/2026", Prop(due, "value"));

        Fire(due, "change", "24/12/2026");
        Assert.Equal(new DateTime(2026, 12, 24), view.Due.Value);
    }

    // ---- enums ----

    [Fact]
    public void A_select_of_an_enum_uses_member_names()
    {
        var view = Mount();
        var color = ById("color");

        Assert.Equal("Green", Prop(color, "value"));

        Fire(color, "change", "Blue");
        Assert.Equal(ModelBinds.Shade.Blue, view.Color.Value);

        // A number is read too, and text that isn't a member leaves the value as it is.
        Fire(color, "change", "0");
        Assert.Equal(ModelBinds.Shade.Red, view.Color.Value);
        Fire(color, "change", "Purple");
        Assert.Equal(ModelBinds.Shade.Red, view.Color.Value);
    }

    [Fact]
    public void A_multiple_select_of_an_enum_writes_the_selected_members()
    {
        var view = Mount();
        var colors = ById("colors");

        Assert.Equal(new[] { "Blue" }, colors.SelectedValues!);

        Fire(colors, new DomEvent("change") { Values = new[] { "Red", "Blue" } });

        Assert.Equal(new[] { ModelBinds.Shade.Red, ModelBinds.Shade.Blue }, view.Colors.Value);
    }

    [Fact]
    public void Radio_buttons_and_checkboxes_bind_an_enum_by_name()
    {
        var view = Mount();
        var shades = ByClass("shade");
        var lists = ByClass("shades");

        Assert.Equal(new[] { true, false, false }, shades.Select(Checked));

        Check(shades[2], true);
        Check(lists[1], true);
        Check(lists[0], true);

        Assert.Equal(ModelBinds.Shade.Blue, view.Picked.Value);
        Assert.Equal(new[] { ModelBinds.Shade.Green, ModelBinds.Shade.Red }, view.Shades.Value);
    }

    // ---- async @bind:after ----

    [Fact]
    public void An_async_after_starts_after_the_write_and_reports_a_failure()
    {
        var view = Mount();

        Type(ById("draft"), "x");

        Assert.Equal("x", view.Draft.Value);
        Assert.Equal(1, view.Saves);
        Assert.Empty(errors);

        view.Saving!.SetException(new InvalidOperationException("offline"));

        var error = Assert.Single(errors);
        Assert.Equal("offline", error.Message);
    }

    [Fact]
    public void An_async_after_that_succeeds_reports_nothing()
    {
        var view = Mount();

        Type(ById("draft"), "x");
        view.Saving!.SetResult(true);

        Assert.Empty(errors);
    }

    // ---- a typed form field ----

    [Fact]
    public void A_typed_form_field_binds_with_its_id_and_validity()
    {
        var view = Mount();
        var qty = Dom.Query("input", n => n.Attributes.TryGetValue("id", out var v) && v == view.Quantity.Id)!;

        Assert.Equal("1", Prop(qty, "value"));

        Type(qty, "12");

        Assert.Equal(12, view.Quantity.Value);
        Assert.True(view.Quantity.Touched);
        Assert.Equal("true", qty.Attributes["aria-invalid"]);
    }

    // ---- DateOnly and TimeOnly ----

    [Fact]
    public void Date_and_time_inputs_bind_DateOnly_and_TimeOnly()
    {
        var view = Mount();
        var day = ById("day");
        var at = ById("at");

        Assert.Equal("2026-12-07", Prop(day, "value"));
        Assert.Equal("09:30", Prop(at, "value"));
        Assert.Equal("2026-12-07", Dom.Query("time", _ => true)!.Attributes["datetime"]);

        Type(day, "2027-01-31");
        Type(at, "17:05:30");

        Assert.Equal(new DateOnly(2027, 1, 31), view.Day.Value);
        Assert.Equal(new TimeOnly(17, 5, 30), view.At.Value);
    }

    // ---- files ----

    [Fact]
    public void A_drop_zone_in_a_template_takes_files_through_attributes()
    {
        var view = Mount();
        var drop = Dom.Query("div", n => n.Attributes.TryGetValue("id", out var v) && v == "drop")!;

        Fire(drop, new DomEvent("drop") { Files = new[] { new BrowserFile("a.png", 1), new BrowserFile("b.png", 2) } });

        Assert.Equal(2, view.Dropped);
    }
}
