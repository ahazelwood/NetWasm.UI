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
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: On);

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
    [InlineData("<input @bind=\"x\" @bind:after=\"Save\" @bind:debounce=\"300\" />", "TemplateRuntime.Bind(x,newglobal::NetWasm.UI.BindOptions{After=global::NetWasm.UI.TemplateRuntime.After(Save),Debounce=300})")]
    [InlineData("<select multiple @bind=\"x\" @bind:after=\"Save\"></select>", "TemplateRuntime.BindMultiple(x,newglobal::NetWasm.UI.BindOptions{After=global::NetWasm.UI.TemplateRuntime.After(Save)})")]
    [InlineData("<input type=\"radio\" value=\"a\" @bind=\"x\" @bind:after=\"Save\" />", "TemplateRuntime.BindRadio(x,()=>\"a\",newglobal::NetWasm.UI.BindOptions{After=global::NetWasm.UI.TemplateRuntime.After(Save)})")]
    [InlineData("<input type=\"radio\" value=\"a\" @bind=\"x\" />", "TemplateRuntime.BindRadio(x,()=>\"a\")")]
    // @bind:format is text, @bind:culture a C# expression; both choose the formatted binder.
    [InlineData("<input @bind=\"x\" @bind:format=\"N2\" />", "TemplateRuntime.BindFormatted(x,\"N2\",null)")]
    [InlineData("<input @bind=\"x\" @bind:culture=\"Culture\" />", "TemplateRuntime.BindFormatted(x,null,Culture)")]
    [InlineData("<input type=\"text\" @bind=\"x\" @bind:format=\"dd/MM/yyyy\" @bind:culture=\"Culture\" @bind:event=\"change\" />", "TemplateRuntime.BindFormatted(x,\"dd/MM/yyyy\",Culture,newglobal::NetWasm.UI.BindOptions{Event=\"change\"})")]
    [InlineData("<textarea @bind=\"x\" @bind:format=\"N0\"></textarea>", "TemplateRuntime.BindFormatted(x,\"N0\",null)")]
    public void Bind_options_become_a_BindOptions(string markup, string expected)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: On);

        Assert.Null(r.Diagnostic);
        Assert.Contains(expected, Code(r.Source));
    }

    [Theory]
    [InlineData("<input @bind:after=\"Save\" />", "needs '@bind'")]
    [InlineData("<input type=\"number\" @bind=\"x\" @bind:format=\"N2\" />", "text inputs and textareas only")]
    [InlineData("<input type=\"date\" @bind=\"x\" @bind:culture=\"Culture\" />", "text inputs and textareas only")]
    [InlineData("<select @bind=\"x\" @bind:format=\"d\"></select>", "text inputs and textareas only")]
    [InlineData("<input @bind=\"x\" @bind:delay=\"3\" />", "Unknown binding option")]
    [InlineData("<input @bind=\"x\" @bind:event=\"blur\" />", "\"input\" or \"change\"")]
    [InlineData("<input @bind=\"x\" @bind:event=\"change\" @bind:debounce=\"300\" />", "can't be combined")]
    [InlineData("<input @bind=\"x\" @bind:format=\"\" />", "needs a C# value")]
    // Vue's v-model modifiers, written either way, say what to use instead.
    [InlineData("<input @bind=\"x\" @bind:number />", "isn't needed")]
    [InlineData("<input @bind.number=\"x\" />", "isn't needed")]
    [InlineData("<input @bind.lazy=\"x\" />", "@bind:event=\"change\"")]
    [InlineData("<input @bind=\"x\" @bind:trim />", "Modify")]
    [InlineData("<input @bind.foo=\"x\" />", "Unknown binding modifier")]
    // An option written without a value says what one looks like.
    [InlineData("<input @bind=\"x\" @bind:event />", "e.g. @bind:event=\"change\"")]
    [InlineData("<input @bind=\"x\" @bind:after />", "e.g. @bind:after=\"Save\"")]
    [InlineData("<input @bind=\"x\" @bind:debounce />", "e.g. @bind:debounce=\"300\"")]
    [InlineData("<input @bind=\"x\" @bind:format />", "e.g. @bind:format=\"N2\"")]
    [InlineData("<input @bind=\"x\" @bind:culture />", "e.g. @bind:culture=\"Culture\"")]
    [InlineData("<input @bind=\"x\" @bind:event=\"change\" @bind:event=\"input\" />", "given twice")]
    public void Bind_options_that_cannot_work_are_reported(string markup, string message)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: On);

        Assert.NotNull(r.Diagnostic);
        Assert.Contains(message, r.Diagnostic!.Message);
    }

    // ---- the typed pass ----

    [Fact]
    public void The_typed_pass_reports_a_template_error_as_the_final_pass_would()
    {
        const string markup = "<div><input @bind=\"x\" @bind:delay=\"3\" /></div>";
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("T");

        var typed = TemplateCompiler.CompileWithTypes("C:/p/T.nwui", markup, "App", "C:/p/", null, null, null, null, compilation, default);

        Assert.Null(typed.Source);
        Assert.Equal(TemplateCompiler.Compile("C:/p/T.nwui", markup, "App", "C:/p/", binding: On).Diagnostic, typed.Diagnostic);
    }

    [Fact]
    public void The_typed_pass_passes_an_expression_of_unknown_type_as_it_is()
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("T");

        var typed = TemplateCompiler.CompileWithTypes("C:/p/T.nwui", "<div><input @bind=\"Missing\" /></div>", "App", "C:/p/", null, null, null, null, compilation, default);

        Assert.Null(typed.Diagnostic);
        Assert.Contains("TemplateRuntime.Bind(Missing)", Code(typed.Source));
    }

    [Fact]
    public void A_template_input_is_compared_by_value()
    {
        TemplateInput Input(string text = "<div></div>", bool binding = true, string generics = "", string events = "", string props = "") =>
            new("C:/p/T.nwui", text, "App", "C:/p/", binding, "", "", generics, events, props);

        Assert.Equal(Input(), Input());
        Assert.Equal(Input().GetHashCode(), Input().GetHashCode());
        Assert.True(Input().Equals((object)Input()));
        Assert.NotEqual(Input(), Input(text: "<p></p>"));
        Assert.NotEqual(Input(), Input(binding: false));
        Assert.NotEqual(Input(), Input(generics: "G"));
        Assert.NotEqual(Input(), Input(events: "Picker.Choose"));
        Assert.NotEqual(Input(), Input(props: "Dialog.Open"));
        Assert.False(Input().Equals(null));
        Assert.False(Input().Equals("text"));
    }

    // ---- the NetWasmUIModelBinding switch ----

    [Fact]
    public void Without_model_binding_bind_emits_the_Html_binder_as_before()
    {
        foreach (var markup in new[] { "<input @bind=\"x\" />", "<input type=\"number\" @bind=\"x\" />", "<select multiple @bind=\"x\"></select>" })
        {
            var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\");

            Assert.Null(r.Diagnostic);
            Assert.Contains("global::NetWasm.UI.Html.Spread(global::NetWasm.UI.Html.Bind(x))", Code(r.Source));
            Assert.DoesNotContain("TemplateRuntime.Bind", r.Source);
        }
    }

    [Fact]
    public void Without_model_binding_bind_options_ask_for_the_property()
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", "<input @bind=\"x\" @bind:event=\"change\" />", "App", "C:\\p\\");

        Assert.Contains("<NetWasmUIModelBinding>true</NetWasmUIModelBinding>", r.Diagnostic!.Message);
    }

    // ---- @bind on any assignable expression ----

    [Fact]
    public void A_bound_value_that_is_not_a_signal_is_read_and_assigned_through_a_model()
    {
        const string markup = "<div><input @bind=\"form.Name\" /><input @bind=\"name\" /><Editor @bind-Value=\"form.Age\" /></div>";
        var nameAt = markup.IndexOf("@bind=\"form.Name\"", StringComparison.Ordinal);
        var ageAt = markup.IndexOf("@bind-Value", StringComparison.Ordinal);

        // As if the first pass found form.Name and form.Age to be plain values, and name a signal.
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: new BindSettings(true, false, new[] { nameAt, ageAt }));
        var code = Code(r.Source);

        Assert.Null(r.Diagnostic);
        Assert.Contains("TemplateRuntime.Bind(global::NetWasm.UI.TemplateRuntime.Assign(()=>form.Name,__nwuiValue=>form.Name=__nwuiValue))", code);
        Assert.Contains("TemplateRuntime.Bind(name)", code);
        Assert.Contains("Value=global::NetWasm.UI.TemplateRuntime.Assign(()=>form.Age,__nwuiValue=>form.Age=__nwuiValue)", code);
    }

    [Fact]
    public void The_first_pass_marks_each_bound_expression_with_where_it_is()
    {
        const string markup = "<div><input @bind=\"form.Name\" /><Editor @bind-Value=\"count\" /></div>";

        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: new BindSettings(true, true, null));
        var code = Code(r.Source);

        Assert.Contains("privatestaticT__NwUiProbe<T>(Tvalue,intat)=>value;", code);
        Assert.Contains("__NwUiProbe(form.Name," + markup.IndexOf("@bind=", StringComparison.Ordinal) + ")", code);
        Assert.Contains("Value=__NwUiProbe(count," + markup.IndexOf("@bind-Value", StringComparison.Ordinal) + ")", code);
    }

    // ---- @bind- on a generic tag that infers its type arguments from it (#92 follow-up) ----

    private const string Inferred = "<div><GEditor @bind-Value=\"P.Name\" /></div>";

    private static readonly int InferredAt = Inferred.IndexOf("@bind-Value", StringComparison.Ordinal);

    private static string CompiledInferred(BindSettings? binding)
    {
        var r = TemplateCompiler.Compile(
            "C:\\p\\T.nwui",
            Inferred,
            "App",
            "C:\\p\\",
            genericComponents: new GenericComponent("GEditor", new[] { "TValue" })
            {
                CanInfer = true,
                Props = { ["Value"] = new InferableProp("global::NetWasm.UI.Model<TValue>", reactive: false) },
            }.Serialize(),
            binding: binding);
        Assert.Null(r.Diagnostic?.Message);
        return Code(r.Source);
    }

    [Fact]
    public void An_inferred_tag_passes_an_assigned_bound_value_as_a_model()
    {
        var code = CompiledInferred(new BindSettings(true, false, new[] { InferredAt }));

        Assert.Contains("__nwInfer0(global::NetWasm.UI.TemplateRuntime.Assign(()=>P.Name,__nwuiValue=>P.Name=__nwuiValue))", code);
        Assert.Contains("GEditor<__nwTValue>__nwInfer0<__nwTValue>(global::NetWasm.UI.Model<__nwTValue>__nwA0)", code);
    }

    [Fact]
    public void An_inferred_tag_passes_a_bound_signal_or_field_through_ModelOf()
    {
        // Not assigned: the first pass found a signal, field or model, which C# can't infer TValue from as it is.
        Assert.Contains("__nwInfer0(global::NetWasm.UI.TemplateRuntime.ModelOf(P.Name))", CompiledInferred(On));
    }

    [Fact]
    public void An_inferred_tags_bound_value_is_probed_in_the_first_pass()
    {
        Assert.Contains("__nwInfer0(__NwUiProbe(P.Name," + InferredAt + "))", CompiledInferred(new BindSettings(true, true, null)));
    }

    [Fact]
    public void Without_model_binding_an_inferred_tag_passes_a_bound_value_to_a_model_through_ModelOf()
    {
        // Without model binding the value is a signal, form field or model, which C# can't infer TValue from as it is.
        var code = CompiledInferred(null);

        Assert.Contains("__nwInfer0(global::NetWasm.UI.TemplateRuntime.ModelOf(P.Name))", code);
        Assert.DoesNotContain("Assign(", code);
    }

    [Fact]
    public void Without_model_binding_an_inferred_tag_passes_a_bound_value_to_another_property_as_before()
    {
        var r = TemplateCompiler.Compile(
            "C:\\p\\T.nwui",
            Inferred,
            "App",
            "C:\\p\\",
            genericComponents: new GenericComponent("GEditor", new[] { "TValue" })
            {
                CanInfer = true,
                Props = { ["Value"] = new InferableProp("global::NetWasm.UI.Reactive.Signal<TValue>", reactive: false) },
            }.Serialize());
        var code = Code(r.Source);

        Assert.Contains("__nwInfer0(P.Name)", code);
        Assert.DoesNotContain("ModelOf", code);
    }

    [Fact]
    public void Without_model_binding_an_inferred_tag_infers_from_a_bound_signal_form_field_or_model()
    {
        // The generator as a build runs it, without NetWasmUIModelBinding: the generated code must compile.
        const string editor = """
            public sealed class GEditor<TValue> : NetWasm.UI.Component
            {
                public NetWasm.UI.Model<TValue> Value { get; set; }
                protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Span();
            }
            """;
        const string host = """
            <div>
                <GEditor @bind-Value="Name" />
                <GEditor @bind-Value="Quantity" />
                <GEditor @bind-Value="Value" />
            </div>
            @code {
                public NetWasm.UI.Reactive.Signal<string> Name { get; } = new("Ada");
                public NetWasm.UI.Forms.Form Order { get; } = new();
                public NetWasm.UI.Forms.Field<int> Quantity => quantity ??= Order.Field(1);
                private NetWasm.UI.Forms.Field<int>? quantity;
                public NetWasm.UI.Model<double> Value { get; set; }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (Microsoft.CodeAnalysis.MetadataReference)Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(path))
            .Append(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "T",
            new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(editor) },
            references,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        var run = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver
            .Create(new[] { Microsoft.CodeAnalysis.GeneratorExtensions.AsSourceGenerator(new TemplateGenerator()) }, new Microsoft.CodeAnalysis.AdditionalText[] { new Text("C:\\p\\Host.nwui", host) })
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        var source = Code(run.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString());
        Assert.Contains("__nwInfer0(global::NetWasm.UI.TemplateRuntime.ModelOf(Name))", source);
        Assert.Contains("__nwInfer1(global::NetWasm.UI.TemplateRuntime.ModelOf(Quantity))", source);
        Assert.Contains("__nwInfer2(global::NetWasm.UI.TemplateRuntime.ModelOf(Value))", source);
    }

    private sealed class Text(string path, string text) : Microsoft.CodeAnalysis.AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    // Every way the generator writes an attribute value: a plain attribute, value, text around the expression, an
    // attribute of a @foreach row, and a radio button's value.
    [Theory]
    [InlineData("<time datetime=\"@When\">x</time>")]
    [InlineData("<input value=\"@When\" />")]
    [InlineData("<a title=\"due @When\">x</a>")]
    [InlineData("<ul>@foreach (var d in Days) {<li @key=\"d\" data-d=\"@d\">x</li>}</ul>")]
    public void Only_model_binding_writes_attribute_values_with_the_iso_helper(string markup)
    {
        var off = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\");
        var on = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: On);

        Assert.Null(off.Diagnostic);
        Assert.Null(on.Diagnostic);
        Assert.Contains("TemplateRuntime.AttrStr(", Code(off.Source));
        Assert.DoesNotContain("ModelAttrStr", Code(off.Source));
        Assert.Contains("TemplateRuntime.ModelAttrStr(", Code(on.Source));
        Assert.DoesNotContain("TemplateRuntime.AttrStr(", Code(on.Source));
    }

    [Fact]
    public void A_bound_radio_buttons_value_is_written_with_the_iso_helper()
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", "<input type=\"radio\" value=\"@Day\" @bind=\"x\" />", "App", "C:\\p\\", binding: On);

        Assert.Null(r.Diagnostic);
        Assert.Contains("TemplateRuntime.ModelAttrStr(Day)", Code(r.Source));
    }

    [Fact]
    public void A_boolean_attribute_is_a_toggle_with_or_without_model_binding()
    {
        const string markup = "<button disabled=\"@Busy\">x</button>";

        Assert.DoesNotContain("AttrStr", Code(TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\").Source));
        Assert.DoesNotContain("AttrStr", Code(TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: On).Source));
    }

    // ---- an id written on an input bound to a field ----

    private static string Compiled(string markup, BindSettings? binding = null)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: binding);
        Assert.Null(r.Diagnostic);
        return r.Source!;
    }

    // Without NetWasmUIModelBinding the field's id replaces a written one, as it always did: no new code.
    [Theory]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" /></div>")]
    [InlineData("<div>@if (A) {<input id=\"email\" @bind=\"Email\" />}</div>")]
    [InlineData("<div><Card Title=\"t\"><input id=\"email\" @bind=\"Email\" /></Card></div>")]
    [InlineData("<div>@render(Header) {<input id=\"email\" @bind=\"Email\" />}</div>")]
    public void Without_model_binding_a_written_id_is_not_given_to_the_field(string markup)
    {
        Assert.DoesNotContain("__nwId", Compiled(markup));
        Assert.DoesNotContain("FormField", Compiled(markup));
        Assert.Contains("__nwId", Compiled(markup, On));
    }

    // Inside @foreach every row would get the same id, so the field keeps its own: in a row, in an @if in a row, in a
    // nested loop and in a component's content in a row.
    [Theory]
    [InlineData("<div>@foreach (var f in Fs) {<input id=\"x\" @bind=\"f\" />}</div>")]
    [InlineData("<div>@foreach (var f in Fs) {<p>@if (A) {<input id=\"x\" @bind=\"f\" />}</p>}</div>")]
    [InlineData("<div>@foreach (var g in Gs) {<p>@foreach (var f in g) {<input id=\"x\" @bind=\"f\" />}</p>}</div>")]
    [InlineData("<div>@foreach (var f in Fs) {<Card Title=\"t\"><input id=\"x\" @bind=\"f\" /></Card>}</div>")]
    [InlineData("<div><Card Title=\"t\">@foreach (var f in Fs) {<input id=\"x\" @bind=\"f\" />}</Card></div>")]
    public void Inside_foreach_a_written_id_is_not_given_to_the_field(string markup)
    {
        Assert.DoesNotContain("__nwId", Compiled(markup, On));
    }

    [Fact]
    public void After_a_foreach_a_written_id_is_given_to_the_field_again()
    {
        const string markup = "<div>@foreach (var f in Fs) {<input id=\"x\" @bind=\"f\" />}<section>@if (A) {<input id=\"y\" @bind=\"F\" />}</section></div>";

        var code = Compiled(markup, On);

        Assert.Contains("\"y\"", code[code.IndexOf("__nwId", StringComparison.Ordinal)..]);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, @"FormField __nwId\d+ \?"));
    }

    [Fact]
    public void A_dynamic_id_is_not_given_to_the_field()
    {
        Assert.DoesNotContain("__nwId", Compiled("<div><input id=\"@Id\" @bind=\"Email\" /></div>", On));
    }

    // An empty or blank id would give the label an empty for and the error element "-error": the field keeps its own.
    [Theory]
    [InlineData("<div><input id=\"\" @bind=\"Email\" /></div>")]
    [InlineData("<div><input id=\"  \" @bind=\"Email\" /></div>")]
    [InlineData("<div>@if (A) {<input id=\"\" @bind=\"Email\" />}</div>")]
    public void An_empty_written_id_is_not_given_to_the_field(string markup)
    {
        Assert.DoesNotContain("__nwId", Compiled(markup, On));
    }

    [Fact]
    public void A_written_id_with_any_characters_is_given_to_the_field_as_written()
    {
        var code = Compiled("<div><input id=\"名前-😀&quot;x\" @bind=\"Email\" /></div>", On);

        Assert.Contains(".Id = \"名前-😀\\\"x\";", code);
    }

    [Theory]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" /><p><input id=\"email\" @bind=\"Other\" /></p></div>")]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" />@if (A) {<input id=\"email\" @bind=\"Other\" />}</div>")]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" /><Card Title=\"t\"><input id=\"email\" @bind=\"Other\" /></Card></div>")]
    [InlineData("<div>@if (A) {<input id=\"email\" @bind=\"Email\" />}@if (B) {<input id=\"email\" @bind=\"Other\" />}</div>")]
    [InlineData("<div>@if (A) {<p><input id=\"email\" @bind=\"Email\" />@if (B) {<input id=\"email\" @bind=\"Other\" />}</p>}</div>")]
    [InlineData("<div>@if (A) {<input id=\"email\" @bind=\"Email\" />} else {<p>x</p>}@if (B) {<input id=\"email\" @bind=\"Other\" />} else {<p>y</p>}</div>")]
    [InlineData("<div><Card Title=\"t\">@if (A) {<input id=\"email\" @bind=\"Email\" />}</Card>@if (A) {<input id=\"email\" @bind=\"Other\" />}</div>")]
    // A slot's fallback content shows next to the rest of the template.
    [InlineData("<div><input id=\"email\" @bind=\"Email\" />@render(Header) {<p><input id=\"email\" @bind=\"Other\" /></p>}</div>")]
    [InlineData("<div>@render(Header) {<input id=\"email\" @bind=\"Email\" />}@render(Footer) {<input id=\"email\" @bind=\"Other\" />}</div>")]
    // A @switch case is built next to the rest of the template, and next to the cases of another @switch.
    [InlineData("<div><input id=\"email\" @bind=\"Email\" />@switch (M) { case 1: <input id=\"email\" @bind=\"Other\" /> }</div>")]
    [InlineData("<div>@switch (M) { case 1: <input id=\"email\" @bind=\"Email\" /> }@switch (N) { case 1: <input id=\"email\" @bind=\"Other\" /> }</div>")]
    [InlineData("<div>@switch (M) { case 1: <p><input id=\"email\" @bind=\"Email\" />@if (A) {<input id=\"email\" @bind=\"Other\" />}</p> }</div>")]
    public void One_written_id_on_two_bound_inputs_that_can_be_on_the_page_together_is_an_error(string markup)
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\", binding: On);

        Assert.Equal("NWUI002", r.Diagnostic!.Id);
        Assert.Contains("'email'", r.Diagnostic.Message);
        Assert.Equal(markup.LastIndexOf("id=", StringComparison.Ordinal), r.Diagnostic.Span.Start);

        // Without model binding the written id isn't given to the field, so nothing changes there.
        Assert.Null(TemplateCompiler.Compile("C:\\p\\T.nwui", markup, "App", "C:\\p\\").Diagnostic);
    }

    // The two are in different branches of one @if/else chain or cases of one @switch, the ids differ, only one input is bound, or the other
    // is in @foreach rows, whose fields keep generated ids: no error.
    [Theory]
    [InlineData("<div>@if (A) {<input id=\"email\" @bind=\"Email\" />} else {<input id=\"email\" @bind=\"Other\" />}</div>")]
    [InlineData("<div>@if (A) {<input id=\"email\" @bind=\"Email\" />} else if (B) {<p>x</p>} else {<p><input id=\"email\" @bind=\"Other\" /></p>}</div>")]
    [InlineData("<div>@if (A) {<p>@if (B) {<input id=\"email\" @bind=\"Email\" />} else {<input id=\"email\" @bind=\"Other\" />}</p>}</div>")]
    [InlineData("<div>@if (A) {<p><input id=\"email\" @bind=\"Email\" /></p>} else {<p>@if (B) {<input id=\"email\" @bind=\"Other\" />}</p>}</div>")]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" /><input id=\"Email\" @bind=\"Other\" /></div>")]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" /><input id=\"email\" /></div>")]
    [InlineData("<div>@switch (M) { case 1: <input id=\"email\" @bind=\"Email\" /> case 2: case 3: <p><input id=\"email\" @bind=\"Other\" /></p> }</div>")]
    [InlineData("<div>@switch (M) { case 1: <p>x</p> default: <p>@if (A) {<input id=\"email\" @bind=\"Email\" />} else {<input id=\"email\" @bind=\"Other\" />}</p> }</div>")]
    [InlineData("<div>@if (A) {<input id=\"email\" @bind=\"Email\" />} else {<p>@switch (M) { case 1: <input id=\"email\" @bind=\"Other\" /> }</p>}</div>")]
    [InlineData("<div><input id=\"email\" @bind=\"Email\" /><ul>@foreach (var f in Fields) {<li><input id=\"email\" @bind=\"f\" /></li>}</ul></div>")]
    public void One_written_id_that_is_not_on_two_bound_inputs_built_together_compiles(string markup)
    {
        Assert.Contains("__nwId", Compiled(markup, On));
    }

    // Model binding on, as <NetWasmUIModelBinding>true</NetWasmUIModelBinding> sets it, without a first pass.
    private static readonly BindSettings On = new(true, false, null);
}
