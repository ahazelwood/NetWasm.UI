using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><c>Html.Watch</c>, and the <c>[Watch]</c> and <c>[Effect]</c> methods of a template.</summary>
public class WatchTests : RendererTest
{
    [Fact]
    public void It_calls_with_the_new_and_old_value_and_not_at_the_start()
    {
        var log = new List<string>();
        var n = new Signal<int>(1);
        var other = new Signal<int>(0);
        Watch(() => n.Value * 10, (now, before) => log.Add(before + ">" + now + ":" + other.Value));
        Assert.Empty(log);

        n.Value = 2;
        other.Value = 5;     // only read in the handler
        n.Value = 3;
        Assert.Equal(["10>20:0", "20>30:5"], log);
    }

    [Fact]
    public void Several_writes_of_one_update_are_one_change_and_none_when_the_value_ends_the_same()
    {
        var log = new List<string>();
        var n = new Signal<int>(1);
        Watch(n, (now, before) => log.Add(before + ">" + now));
        Watch(() => n.Value > 0, now => log.Add("positive " + now));

        Scheduler.Batch(() => { n.Value = 2; n.Value = 3; });
        Scheduler.Batch(() => { n.Value = 9; n.Value = 3; });
        n.Value = -1;
        Assert.Equal(["1>3", "3>-1", "positive False"], log);
    }

    [Fact]
    public void Disposing_the_handle_or_the_component_stops_it()
    {
        var log = new List<string>();
        var n = new Signal<int>(0);
        var show = new Signal<bool>(true);
        var handle = Watch(n, now => log.Add("handle " + now));
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(new Lambda(() =>
        {
            Watch(n, now => log.Add("part " + now));
            return P();
        }))))), "#app");

        n.Value = 1;
        handle.Dispose();
        handle.Dispose();
        n.Value = 2;
        show.Value = false;
        n.Value = 3;
        Assert.Equal(["handle 1", "part 1", "part 2"], log);
    }

    [Fact]
    public void An_error_of_the_handler_goes_to_the_boundary_and_the_watch_goes_on()
    {
        var log = new List<string>();
        var n = new Signal<int>(0);
        App.OnError = ex => log.Add(ex.Message);
        try
        {
            Watch(n, (now, before) => throw new InvalidOperationException(before + ">" + now));
            n.Value = 1;
            n.Value = 2;
        }
        finally
        {
            App.OnError = null;
        }

        Assert.Equal(["0>1", "1>2"], log);
    }

    [Fact]
    public void The_handler_may_write_what_it_watches()
    {
        var log = new List<string>();
        var n = new Signal<int>(0);
        Watch(n, (now, before) =>
        {
            log.Add(before + ">" + now);
            n.Value = Math.Min(now, 5);
        });

        n.Value = 9;
        Assert.Equal(["0>9", "9>5"], log);
    }

    [Fact]
    public void A_templates_methods_start_after_OnInit_and_stop_with_it()
    {
        var host = new WatchHost();
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(host)))), "#app");
        Assert.Equal(["size 1"], host.Log);
        host.Log.Clear();

        host.Size = 2;
        Assert.Equal(["size 2", "1>2"], host.Log);
        host.Log.Clear();

        host.Name.Value = "b";
        Assert.Equal(["any", "name b2"], host.Log);
        host.Part.Open = true;
        Assert.Equal("any", host.Log[^1]);
        Assert.Equal(3, host.Log.Count);

        show.Value = false;
        host.Size = 3;
        host.Name.Value = "c";
        Assert.Equal(3, host.Log.Count);
    }

    [Theory]
    [InlineData("[Effect] void M(int n) { }", "can't have parameters")]
    [InlineData("[Effect] int M() => 1;", "must return void")]
    [InlineData("[Effect] void M<T>() { }", "no type parameters")]
    [InlineData("[Watch(nameof(N))] void M(int a, int b, int c) { }", "takes the new value and the old one")]
    [InlineData("[Watch(nameof(N))] async Task M() { }", "must return void")]
    [InlineData("[Watch] void M() { }", "needs the member to follow")]
    [InlineData("[Watch(\"N + 1\")] void M() { }", "needs the member to follow")]
    [InlineData("class Inner { [Effect] void M() { } }", "a type inside the component")]
    public void A_method_that_does_not_fit_is_an_error_at_its_name(string member, string message)
    {
        var t = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<p></p>\n@code {\n    int N = 1;\n    " + member + "\n}\n", "App", "C:\\p");

        Assert.Equal("NWUI025", t.Diagnostic!.Id);
        Assert.Contains(message, t.Diagnostic.Message);
        Assert.Equal(3, t.Diagnostic.Lines.Start.Line);
    }

    [Theory]
    [InlineData("[Effect] void M() { }", "new Effect(M);")]
    [InlineData("[Watch(\"X\")] void M() { }", "Watch(() => …, M);")]
    public void In_a_CSharp_file_the_attributes_are_an_error(string member, string instead)
    {
        CSharpGeneratorDriver.Create(new EffectMethodCheck())
            .RunGeneratorsAndUpdateCompilation(
                LazyComponentGeneratorTests.Compilation("App", "using NetWasm.UI.Reactive; class C { " + member + " }"), out _, out var diagnostics);

        var error = Assert.Single(diagnostics);
        Assert.Equal("NWUI025", error.Id);
        Assert.Contains(instead, error.GetMessage());
    }
}
