using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><c>@bind</c> on radio buttons (Templates/RadioGroup.nwui) and <see cref="Html.BindRadio(Signal{string}, string)"/>.</summary>
public class RadioBindTests : RendererTest
{
    private List<FakeDomHost.FakeNode> Radios(string name) =>
        Dom.QueryAll("input", n => n.Attributes.GetValueOrDefault("name") == name);

    private static string ValueOf(FakeDomHost.FakeNode node) =>
        node.Properties.TryGetValue("value", out var p) ? (string)p : node.Attributes.GetValueOrDefault("value") ?? "";

    private static bool IsChecked(FakeDomHost.FakeNode node) =>
        node.Properties.TryGetValue("checked", out var c) && (bool)c;

    private void Select(FakeDomHost.FakeNode radio) => Fire(radio, new DomEvent("change", ValueOf(radio), isChecked: true));

    [Fact]
    public void Each_button_keeps_its_own_value_and_the_one_matching_the_signal_is_checked()
    {
        App.Mount(new RadioGroup(), "#app");
        var sizes = Radios("size");

        Assert.Equal(new[] { "S", "M", "L" }, sizes.Select(ValueOf));
        Assert.Equal(new[] { false, true, false }, sizes.Select(IsChecked));
    }

    [Fact]
    public void Selecting_a_button_writes_its_value_and_unchecks_the_others()
    {
        var group = new RadioGroup();
        App.Mount(group, "#app");
        var sizes = Radios("size");

        Select(sizes[0]);

        Assert.Equal("S", group.Size.Value);
        Assert.Equal(new[] { true, false, false }, sizes.Select(IsChecked));
        Assert.Equal(new[] { "S", "M", "L" }, sizes.Select(ValueOf));
        Assert.Equal("S / ", Dom.Query("p")!.Children[0].Text + Dom.Query("p")!.Children[1].Text);
    }

    [Fact]
    public void A_button_whose_value_is_an_expression_writes_that_value()
    {
        var group = new RadioGroup();
        App.Mount(group, "#app");

        Select(Radios("size")[2]);

        Assert.Equal("L", group.Size.Value);
        Assert.True(IsChecked(Radios("size")[2]));
    }

    [Fact]
    public void Buttons_inside_foreach_bind_with_their_row_value_and_type_ignores_case()
    {
        var group = new RadioGroup();
        App.Mount(group, "#app");
        var colors = Radios("color");

        Assert.Equal(new[] { "red", "blue" }, colors.Select(ValueOf));
        Assert.Equal(new[] { false, false }, colors.Select(IsChecked));

        Select(colors[1]);

        Assert.Equal("blue", group.Color.Value);
        Assert.Equal(new[] { false, true }, colors.Select(IsChecked));
        Assert.Equal(new[] { "red", "blue" }, colors.Select(ValueOf));
    }

    [Fact]
    public void Setting_the_signal_from_code_moves_the_checked_button()
    {
        var group = new RadioGroup();
        App.Mount(group, "#app");

        group.Size.Value = "L";
        Scheduler.Flush();

        Assert.Equal(new[] { false, false, true }, Radios("size").Select(IsChecked));

        group.Size.Value = "XL";
        Scheduler.Flush();

        Assert.Equal(new[] { false, false, false }, Radios("size").Select(IsChecked));
    }

    [Fact]
    public void A_change_event_that_unchecks_a_button_does_not_write()
    {
        var group = new RadioGroup();
        App.Mount(group, "#app");

        Fire(Radios("size")[1], new DomEvent("change", "M", isChecked: false));

        Assert.Equal("M", group.Size.Value);
    }

    [Fact]
    public void BindRadio_works_from_csharp()
    {
        var plan = new Signal<string>("free");
        App.Mount(new Lambda(() => Div(
                Input(Type("radio"), Attr("name", "plan"), Value("free"), Spread(BindRadio(plan, "free"))),
                Input(Type("radio"), Attr("name", "plan"), Value("pro"), Spread(BindRadio(plan, () => "pro"))))), "#app");
        var radios = Radios("plan");

        Assert.Equal(new[] { true, false }, radios.Select(IsChecked));

        Select(radios[1]);

        Assert.Equal("pro", plan.Value);
        Assert.Equal(new[] { false, true }, radios.Select(IsChecked));
    }

    [Fact]
    public void Bind_on_a_radio_button_without_a_value_is_an_error()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<input type=\"radio\" @bind=\"x\" />", "App", "C:\\p\\");

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains("'value' attribute", result.Diagnostic.Message);
    }

    [Fact]
    public void Bind_on_other_inputs_still_uses_Bind()
    {
        var text = TemplateCompiler.Compile("C:\\p\\T.nwui", "<input @bind=\"x\" />", "App", "C:\\p\\", binding: On);
        var dynamic = TemplateCompiler.Compile("C:\\p\\D.nwui", "<input type=\"@t\" value=\"a\" @bind=\"x\" />", "App", "C:\\p\\", binding: On);

        foreach (var r in new[] { text, dynamic })
        {
            Assert.Null(r.Diagnostic);
            Assert.Contains("TemplateRuntime.Bind(x)", Code(r.Source));
            Assert.DoesNotContain("BindRadio", r.Source);
        }
    }

    [Fact]
    public void Bind_on_a_radio_button_passes_its_value_attribute()
    {
        var literal = TemplateCompiler.Compile("C:\\p\\R.nwui", "<input type=\"radio\" value=\"a&amp;b\" @bind=\"x\" />", "App", "C:\\p\\", binding: On);
        var code = TemplateCompiler.Compile("C:\\p\\S.nwui", "<input type=\"radio\" value=\"@v\" @bind=\"x\" />", "App", "C:\\p\\", binding: On);

        Assert.Contains("TemplateRuntime.BindRadio(x,()=>\"a&b\")", Code(literal.Source));
        Assert.Contains("TemplateRuntime.BindRadio(x,()=>(", Code(code.Source));
        Assert.Contains("AttrStr(v)", Code(code.Source));
    }

    [Fact]
    public void Without_model_binding_a_radio_button_uses_the_Html_binder_as_before()
    {
        var r = TemplateCompiler.Compile("C:\\p\\R.nwui", "<input type=\"radio\" value=\"a\" @bind=\"x\" />", "App", "C:\\p\\");

        Assert.Contains("global::NetWasm.UI.Html.BindRadio(x,()=>\"a\")", Code(r.Source));
    }

    // Model binding on, as <NetWasmUIModelBinding>true</NetWasmUIModelBinding> sets it.
    private static readonly BindSettings On = new(true, false, null);

    /// <summary>The generated source without <c>#line</c> directives and whitespace, for matching emitted calls.</summary>
    private static string Code(string? source)
    {
        var b = new System.Text.StringBuilder();
        foreach (var line in (source ?? string.Empty).Split('\n'))
        {
            if (!line.TrimStart().StartsWith("#line", StringComparison.Ordinal))
            {
                foreach (var c in line)
                {
                    if (!char.IsWhiteSpace(c))
                    {
                        b.Append(c);
                    }
                }
            }
        }

        return b.ToString();
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
