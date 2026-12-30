using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Html.OnFormReset: a control that keeps its value in a signal hears of its form's reset.</summary>
public class FormResetTests
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    // A control that logs its id when its form is reset.
    private static Element Control(string tag, string id, List<string> log, params Content[] content)
    {
        var control = new Element(tag, [Id(id), .. content]);
        OnFormReset(control, () => log.Add(id));
        return control;
    }

    [Fact]
    public void Only_the_controls_of_the_form_hear_of_its_reset()
    {
        var log = new List<string>();
        using var r = TestRenderer.Render(new Lambda(() => Div(
            Form(Id("one"), Div(Control("div", "inside", log)), Control("input", "elsewhere", log, Attr("form", "two")),
                Control("input", "dangling-inside", log, Attr("form", "none"))),   // not the form around it either
            Form(Id("two"), Control("div", "other", log)),
            Control("output", "tied", log, Attr("form", "one")),
            Control("div", "loose", log, Attr("form", "one")),   // no form control, so the attribute means nothing
            Control("input", "dangling", log, Attr("form", "none")))));

        r.ResetForm(r.Find("#one"));
        Assert.Equal(new[] { "inside", "tied" }, log);

        log.Clear();
        r.ResetForm(r.Find("#two"));
        Assert.Equal(new[] { "elsewhere", "other" }, log.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_form_hears_of_its_own_reset()
    {
        var log = new List<string>();
        using var r = TestRenderer.Render(new Lambda(() => Div(
            Control("form", "one", log, Input(Attr("name", "form"))), Control("form", "two", log))));

        r.ResetForm(r.Find("#one"));

        Assert.Equal(new[] { "one" }, log);
    }

    [Fact]
    public void The_form_is_looked_up_at_each_reset()
    {
        var log = new List<string>();
        var form = new Signal<string>("one");
        using var r = TestRenderer.Render(new Lambda(() => Div(
            Form(Id("one")), Form(Id("two")), Control("output", "tied", log, Attr("form", () => form.Value)))));

        form.Value = "two";
        r.ResetForm(r.Find("#one"));
        Assert.Empty(log);
        r.ResetForm(r.Find("#two"));

        Assert.Equal(new[] { "tied" }, log);
    }

    [Fact]
    public void The_handler_runs_after_the_reset_listeners_and_the_browsers_own_reset()
    {
        var log = new List<string>();
        var text = new Signal<string>("start");
        TestRenderer? r = null;
        using var rendered = TestRenderer.Render(new Lambda(() =>
        {
            var root = Form(On("reset", () => log.Add("event " + r!.Find("input").Value)),
                Input(Attr("value", "start"), Value(() => text.Value), OnInput(e => text.Value = e.Value)));
            OnFormReset(root, () => log.Add("handler " + r!.Find("input").Value));
            return root;
        }));
        r = rendered;
        r.Input(r.Find("input"), "typed");

        r.ResetForm(r.Find("form"));

        Assert.Equal(new[] { "event typed", "handler start" }, log);
    }

    [Fact]
    public void Its_writes_are_one_update_and_reach_the_page()
    {
        var a = new Signal<int>(1);
        var b = new Signal<int>(1);
        var runs = 0;
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var root = Form(P(Text(() =>
            {
                runs++;
                return $"{a.Value} {b.Value}";
            })));
            OnFormReset(root, () =>
            {
                a.Value = 0;
                b.Value = 0;
            });
            return root;
        }));
        runs = 0;

        r.ResetForm(r.Find("form"));

        Assert.Equal("0 0", r.Find("p").Text);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void It_ends_with_the_branch_that_added_it_and_when_disposed()
    {
        var log = new List<string>();
        var shown = new Signal<bool>(true);
        IDisposable? extra = null;
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var root = Form(When(() => shown.Value, () => Control("div", "branch", log)));
            extra = OnFormReset(root, () => log.Add("extra"));
            return root;
        }));

        r.ResetForm(r.Find("form"));
        Assert.Equal(2, log.Count);

        shown.Value = false;
        log.Clear();
        r.ResetForm(r.Find("form"));
        Assert.Equal(new[] { "extra" }, log);

        extra!.Dispose();
        extra.Dispose();
        log.Clear();
        r.ResetForm(r.Find("form"));
        Assert.Empty(log);
    }

    [Fact]
    public void A_control_removed_by_an_earlier_handler_does_not_hear_of_the_reset()
    {
        var log = new List<string>();
        var shown = new Signal<bool>(true);
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var root = Form(Id("form"));
            OnFormReset(root, () => shown.Value = false);
            return root.Add(When(() => shown.Value, () => Control("div", "branch", log)));
        }));

        r.ResetForm(r.Find("form"));

        Assert.Empty(log);
    }

    [Fact]
    public void Added_and_disposed_in_one_update_it_never_reaches_the_host()
    {
        var log = new List<string>();
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var root = Form();
            OnFormReset(root, () => log.Add("gone")).Dispose();
            return root;
        }));

        r.ResetForm(r.Find("form"));

        Assert.Empty(log);
    }

    [Fact]
    public void Added_in_OnMount_or_a_handler_it_works_and_goes_with_its_component()
    {
        var log = new List<string>();
        var shown = new Signal<bool>(true);
        using var r = TestRenderer.Render(new Lambda(() => Form(When(() => shown.Value, () => new Lambda(() =>
        {
            Element root = null!;
            root = Div(Button(Type("button"), OnClick(() => OnFormReset(root, () => log.Add("handler")))));
            OnMount(() => OnFormReset(root, () => log.Add("mount")));
            return root;
        }).Render()))));
        r.Click(r.Find("button"));

        r.ResetForm(r.Find("form"));
        Assert.Equal(new[] { "mount", "handler" }, log);

        shown.Value = false;
        log.Clear();
        r.ResetForm(r.Find("form"));
        Assert.Empty(log);
    }

    [Fact]
    public void The_handlers_error_goes_to_the_boundary_around_the_component()
    {
        using var r = TestRenderer.Render(new Lambda(() => Form(ErrorBoundary(
            () => new Lambda(() =>
            {
                var root = Div("fine");
                OnFormReset(root, () => throw new InvalidOperationException("no reset"));
                return root;
            }).Render(),
            error => P(error.Message)))));

        r.ResetForm(r.Find("form"));

        Assert.Equal("no reset", r.Find("p").Text);
    }

    [Fact]
    public void A_reset_puts_the_forms_own_controls_back_to_their_attributes()
    {
        using var r = TestRenderer.Render(new Lambda(() => Div(
            Form(
                Input(Id("text"), Attr("value", "start")),
                Input(Id("box"), Type("checkbox"), Checked(() => true)),
                Input(Id("hidden"), Type("hidden"), Value(() => "kept"))),
            Input(Id("outside"), Attr("value", "start")))));
        r.Input(r.Find("#text"), "typed");
        r.Input(r.Find("#outside"), "typed");

        r.ResetForm(r.Find("form"));

        Assert.Equal("start", r.Find("#text").Value);
        Assert.Null(r.Find("#box").GetProperty("checked"));
        Assert.Equal("kept", r.Find("#hidden").Value);
        Assert.Equal("typed", r.Find("#outside").Value);
    }

    [Fact]
    public void Wrong_arguments_are_refused()
    {
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            var root = Div();
            Assert.Throws<ArgumentNullException>(() => OnFormReset(null!, () => { }));
            Assert.Throws<ArgumentNullException>(() => OnFormReset(root, null!));
            return root;
        }));

        Assert.Throws<ArgumentException>(() => r.ResetForm(r.Find("div")));
        Assert.Throws<ArgumentNullException>(() => r.ResetForm(null!));
    }

    [Fact]
    public async Task On_a_server_it_does_nothing()
    {
        var log = new List<string>();
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Form(Control("div", "control", log))))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("<form><div id=\"control\"></div></form>", result.Html);
        Assert.Empty(log);
    }
}

/// <summary>Html.OnFormReset with a host that can't tell of resets.</summary>
public class FormResetHostTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed class PlainHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }

    [Fact]
    public void Without_support_in_the_host_adding_and_disposing_do_nothing()
    {
        Renderer.Initialize(new PlainHost());
        IDisposable? added = null;
        App.Mount(new Lambda(() =>
        {
            var root = Form();
            added = OnFormReset(root, () => throw new InvalidOperationException("no host can call it"));
            return root;
        }), "#app");

        added!.Dispose();
    }

    [Fact]
    public void Removing_the_component_ends_the_hosts_registration()
    {
        var shown = new Signal<bool>(true);
        App.Mount(new Lambda(() => Form(When(() => shown.Value, () => new Lambda(() =>
        {
            var root = Div();
            OnFormReset(root, () => { });
            return root;
        }).Render()))), "#app");
        Assert.Single(Dom.FormResets);

        shown.Value = false;

        Assert.Empty(Dom.FormResets);
    }
}
