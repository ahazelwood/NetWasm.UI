using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>OnSelect="@Go(item)"</c>: a component's <c>On…</c> delegate property takes code to run, as <c>@on…</c> does, also
/// one whose name is a DOM event's and one of a library's component. And <c>@bind:after="Save(item)"</c>.
/// </summary>
public class CallbackCodeTests : RendererTest
{
    private readonly CallbackHost host = new();

    public CallbackCodeTests()
    {
        HandlerEvents.All.Clear();
        App.Mount(host, "#app");
    }

    private FakeDomHost.FakeNode Input(string cls) => Dom.Query("input", n => n.Attributes.GetValueOrDefault("class") == cls)!;

    [Fact]
    public void Code_runs_on_each_call_and_not_before()
    {
        var e = HandlerEvents.All[0];
        Assert.Equal(0, host.Total.Value);

        e.OnPick!("ignored");
        host.Step = 30;
        e.OnPick!("ignored");
        Assert.Equal(32, host.Total.Value);
        e.OnPair!("ignored", 9);
        e.OnCleared!();
        Assert.Equal(35, host.Total.Value);
        Assert.True(e.OnCheck!("ignored"));

        var save = e.OnSave!();
        Assert.False(save.IsCompleted);
        host.Gate.SetResult();
        Assert.True(save.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_handler_is_passed_as_before()
    {
        var e = HandlerEvents.All[1];
        var made = host.Made;

        e.OnPick!("p");
        e.OnPick!("q");
        e.OnPair!("a", 1);
        Assert.Equal(new[] { "p2", "q2", "a1" }, host.Log);
        Assert.Equal(made, host.Made);

        host.Total.Value = 5;
        e.OnCleared!();
        Assert.Equal(0, host.Total.Value);
    }

    [Fact]
    public void An_inferred_tag_and_a_library_component_run_code()
    {
        Fire(Dom.Query("button", n => n.Attributes.GetValueOrDefault("class") == "gp")!, "click");
        Assert.Equal(2, host.Total.Value);

        Fire(Dom.Query("button", n => n.Attributes.ContainsKey("aria-expanded"))!, "click");
        Assert.Equal(new[] { "toggled" }, host.Log);
    }

    [Fact]
    public void Bind_after_runs_code_after_each_write()
    {
        Assert.Empty(host.Log);
        Fire(Input("in-y"), "input", "a");
        host.Step = 3;
        Fire(Input("in-x"), "input", "b");
        Fire(Input("two"), "input", "c");
        Assert.Equal(new[] { "y2", "x3", "1", "2" }, host.Log);
        Assert.Equal("c", host.Name.Value);
    }

    [Fact]
    public void Bind_after_takes_a_returned_handler_and_a_task()
    {
        var made = host.Made;
        Fire(Input("made"), "input", "a");
        Fire(Input("made"), "input", "b");
        Fire(Input("made-task"), "input", "c");
        Assert.Equal(new[] { "made", "made", "task" }, host.Log);
        Assert.Equal(made, host.Made);

        Fire(Input("async"), "input", "d");
        Assert.Equal(3, host.Log.Count);
        host.Gate.SetResult();
        Assert.Equal("async", host.Log[^1]);
    }

    [Fact]
    public void A_delegate_bind_after_does_not_take_is_an_error() =>
        Assert.Contains(Errors("<input @bind=\"Name\" @bind:after=\"MakeNumber()\" />"), e => e.Id == "CS0619");

    // ---- what counts as code ----

    private const string Build = " protected override NetWasm.UI.Node Build() => null!; }";

    private const string Kit =
        "using System; namespace Kit { public abstract class Base : NetWasm.UI.Component { public Action<string>? OnSelect { get; set; } }"
        + " public class Item : Base { public Func<int, bool>? OnTest { get; init; } public bool OnTop { get; set; } public Predicate<int>? OnMatch { get; set; }"
        + " public Action? OnHidden { internal get; set; } public Func<string>? TextOf { get; set; }" + Build
        + " public sealed class Row<T> : Base { public T Value { get; set; } = default!; public Action<T>? OnPick { get; set; } public Action<T>? OnFixed { get; init; }" + Build + " }";

    private const string Members = """

        @code {
          int N = 1;
          NetWasm.UI.Reactive.Signal<string> Name = new("");
          void Add(int n) => N += n;
          bool IsOne(int n) => n == 1;
          string Say() => "";
          System.Action Make() => () => { };
          System.Action<string> MakeText() => s => { };
          System.Action<int> MakeNumber() => n => { };
          System.Predicate<int> MakeMatch() => n => true;
        }
        """;

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private static List<Diagnostic> Errors(string markup, string code = "", params string[] libraries)
    {
        var references = libraries.Prepend(Kit).Select((l, i) => LazyComponentGeneratorTests.Library("Kit" + i, "#nullable enable\n" + l)).ToArray();
        CSharpGeneratorDriver.Create(
                new[] { new TemplateGenerator().AsSourceGenerator() },
                new AdditionalText[] { new Text("C:\\p\\Host.nwui", "@using Kit\n<div>" + markup + "</div>\n" + Members) })
            .RunGeneratorsAndUpdateCompilation(LazyComponentGeneratorTests.Compilation("App", "#nullable enable\n" + code, references), out var output, out var generated);
        return generated.Concat(output.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

    [Theory]
    [InlineData("<Item OnSelect=\"@Add(1)\" />")]                         // inherited in the library, a DOM event's name
    [InlineData("<Item OnSelect=\"@(N++)\" OnTest=\"@IsOne(N)\" />")]
    [InlineData("<Item OnSelect=\"@MakeText()\" />")]
    [InlineData("<Item OnSelect=\"@(s => Add(1))\" OnTest=\"@IsOne\" />")]
    [InlineData("<Kit.Item OnSelect=\"@Add(1)\" />")]
    [InlineData("<Item OnTop=\"@IsOne(1)\" OnMatch=\"@MakeMatch()\" />")]     // On… properties that take a value
    [InlineData("<Item OnHidden=\"@Make()\" TextOf=\"@Say\" />")]
    [InlineData("<Row Value=\"@N\" OnPick=\"@Add(1)\" OnSelect=\"@Add(2)\" />")]
    [InlineData("<Row Value=\"@N\" OnPick=\"@MakeNumber()\" OnFixed=\"@MakeNumber()\" />")]
    [InlineData("<Row OnPick=\"@MakeNumber()\" />")]                       // the handler's type gives T
    [InlineData("<Row T=\"int\" OnPick=\"@Add(1)\" OnFixed=\"@Add(1)\" />")]
    [InlineData("@foreach (var i in new[] { 1, 2 }) { <Item OnSelect=\"@Add(i)\" @key=\"i\" /> }")]
    [InlineData("<Own OnSelect=\"@Add(1)\" OnClick=\"@Make()\" OnDone=\"@Add(1)\" />")]
    [InlineData("<Mine OnSelect=\"@Add(1)\" />")]                         // inherited from a library's component
    [InlineData("<Alias OnSelect=\"@Add(1)\" />")]
    public void Compiles(string markup) => Assert.Empty(Errors(markup, Project));

    private const string Project =
        "public class Own : NetWasm.UI.Component { public System.Action<int>? OnSelect { get; set; } public System.Action? OnClick { get; set; } public System.Action? OnDone { get; set; }" + Build
        + " public class Mine : Kit.Item { } public class Alias : Kit.Item { }";

    [Theory]
    [InlineData("<Item TextOf=\"@Say()\" />")]          // not an On… property: its value is wanted, not code
    [InlineData("<Item OnHidden=\"@Add(1)\" />")]       // can't be read, so its type isn't known
    [InlineData("<Item OnSelect=\"@Make()\" />")]       // a delegate for another event
    [InlineData("<Row Value=\"@N\" OnFixed=\"@Add(1)\" />")]
    public void Still_errors(string markup) => Assert.NotEmpty(Errors(markup));

    [Fact]
    public void The_projects_component_and_a_library_that_disagrees_keep_the_value()
    {
        const string own = "public class Item : NetWasm.UI.Component { public bool OnSelect { get; set; }" + Build;
        const string other = "namespace Other { public class Item : NetWasm.UI.Component { public bool OnSelect { get; set; }" + Build + " }";

        Assert.Empty(Errors("<Item OnSelect=\"@IsOne(1)\" />", own));
        Assert.Empty(Errors("<Other.Item OnSelect=\"@IsOne(1)\" />", "", other));
        Assert.Empty(Errors("<Item OnSelect=\"@MakeText()\" />", "", other));
    }
}
