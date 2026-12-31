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
    public void Code_can_use_the_event_as_e()
    {
        var button = Dom.Query("button", n => n.Attributes.GetValueOrDefault("class") == "ev")!;
        Fire(button, "click");
        Fire(button, "focus");
        Fire(Dom.QueryAll("li", _ => true)[1], new DomEvent("keydown", key: "Home"));
        Assert.Equal(new[] { "click", "click", "focus2", "yHome" }, host.Log);

        var events = HandlerEvents.All[2];
        events.OnPick!("v");
        Assert.Equal("v2", host.Log[^1]);
        Assert.True(events.OnCheck!("long"));
        Assert.False(events.OnCheck!("s"));
    }

    [Theory]
    [InlineData("OnKey(e, 1)", "e => ")]
    [InlineData("OnKey(e.Key)", "e => ")]
    [InlineData("OnKey($\"{e}\")", "e => ")]
    [InlineData("N = e.X; Save()", "e => {")]
    [InlineData("await Save(e)", "async e => ")]
    [InlineData("OnKey(x.e)", null)]
    [InlineData("OnKey(x?.e)", null)]
    [InlineData("OnKey(e: 1)", null)]
    [InlineData("Set(new P { e = 1 })", null)]
    [InlineData("Each(e => Save(e))", null)]
    [InlineData("var e = 1; Save(e)", null)]
    [InlineData("if (Find(out var e)) { Save(e); }", null)]
    [InlineData("Save(the, me, E, e1, \"e\")", null)]
    public void Only_a_name_e_the_code_does_not_declare_is_the_event(string code, string? prefix) =>
        Assert.Equal(prefix, HandlerCode.Of(code)!.WithEvent(code)?.Prefix);

    [Theory]
    [InlineData("<Item OnSelect=\"@Add(e.Length)\" OnTest=\"@IsOne(e)\" />")]
    [InlineData("<Row Value=\"@N\" OnPick=\"@Add(e)\" />")]
    [InlineData("<Link href=\"/a\" @onclick=\"Text(e.Type)\">a</Link>")]
    [InlineData("<p @onclick=\"await Later(e)\">x</p>")]
    // An 'e' of the template's own is still what it means.
    [InlineData("@foreach (var e in new[] { 1, 2 }) { <p @onclick=\"Add(e)\" @key=\"e\">x</p> }")]
    [InlineData("@foreach (var e in new[] { 1, 2 }) { <Item OnSelect=\"@Add(e)\" @key=\"e\" /> }")]
    [InlineData("@foreach (var (e, n) in new[] { (1, 2) }) { <p @onclick=\"Add(e)\" @key=\"n\">x</p> }")]
    [InlineData("@foreach ((int e, int n) in new[] { (1, 2) }) { <Item OnSelect=\"@Add(e)\" @key=\"n\" /> }")]
    [InlineData("@foreach (string? e in new[] { \"a\" }) { <p @onclick=\"Text(e!)\">x</p> }")]
    [InlineData("@if (Any is int e) { <p @onclick=\"Add(e)\">x</p> }")]
    [InlineData("@if (Any is not int e) { <p>x</p> } else { <Item OnSelect=\"@Add(e)\" /> }")]
    [InlineData("@switch (Any) { case int e: <p @onclick=\"Add(e)\">x</p> }")]
    // One that only a lambda declares is not in scope in the handler.
    [InlineData("@if (Has(e => e == 1)) { <p @onclick=\"Text(e.Type)\">x</p> }")]
    [InlineData("<ErrorBoundary><p>a</p><template slot=\"Fallback\" context=\"e\"><p @onclick=\"Text(e.Message)\">x</p></template></ErrorBoundary>")]
    public void The_event_is_e_unless_the_template_uses_the_name(string markup) => Assert.Empty(Errors(markup));

    [Theory]
    [InlineData("", "int e = 1;")]
    [InlineData("public partial class Host { int e = 1; }", "")]
    public void A_member_called_e_is_not_the_event(string code, string member) =>
        Assert.Empty(ErrorsWith("<p @onclick=\"Add(e)\">x</p>\n", code, member));

    private static List<Diagnostic> ErrorsWith(string markup, string code, string member) => ErrorsOf(markup, Members.Replace("int N = 1;", "int N = 1; " + member), code);

    [Theory]
    [InlineData("Make(1)")]
    [InlineData("Make(1) ?? Do")]
    [InlineData("() => Do()")]
    [InlineData("new Action(Do)")]
    [InlineData("busy ? Do : null")]
    [InlineData("(Action)Do")]
    [InlineData("count.Value++")]
    [InlineData("await Save()")]
    [InlineData("Save(); Close()")]
    public void Line_breaks_and_a_comment_after_the_value_change_nothing(string code)
    {
        var plain = HandlerCode.Of(code);
        foreach (var after in new[] { "\n", "\r\n  ", "\n\n", " // why\n", "\n// why\n", " /* why */\n" })
        {
            var run = HandlerCode.Of("\n  " + code + after);
            Assert.Equal((plain?.Prefix, plain?.Suffix, plain?.MayReturnHandler), (run?.Prefix, run?.Suffix, run?.MayReturnHandler));
        }

        Assert.Equal("e => ", HandlerCode.Of("Log(e)\n")!.WithEvent("Log(e)\n")!.Prefix);
    }

    [Theory]
    [InlineData("<Item OnSelect=\"@(\n  MakeText()\n)\" />")]
    [InlineData("<Item OnSelect=\"@(\n  s => Add(1) // why\n)\" />")]
    [InlineData("<p @onclick=\"\n  Make()\n\">x</p>")]
    [InlineData("<p @onclick=\"\n  N > 1 ? Make() : null\n\">x</p>")]
    [InlineData("<input @bind=\"Name\" @bind:after=\"\n  Make()\n\" />")]
    [InlineData("<input @bind=\"Name\" @bind:after=\"\n  () => Add(1)\n\" />")]
    public void A_value_on_lines_of_its_own_compiles(string markup) => Assert.Empty(Errors(markup));

    // What a template's 'e' can be besides a member: the generator sees none of these in the template's own text.
    [Theory]
    [InlineData("", "public partial class Host(Ed e) { }")]
    [InlineData("@using static Names\n", "")]
    [InlineData("@using static global::Deep.Outer.Names\n", "")]
    [InlineData("", "global using static Names;")]
    [InlineData("", "global using e = Letters;")]
    public void An_e_from_elsewhere_is_not_the_event(string usings, string code)
    {
        const string types = " public class Ed { } public static class Names { public static readonly Ed e = new(); } public static class Letters { }"
            + " namespace Deep { public static class Outer { public static class Names { public static readonly Ed e = new(); } } }";

        // The use of the event is what would compile if the name were taken for it.
        var taken = ErrorsUsing(usings, "<p @onclick=\"Text(e.Type)\">x</p>", Members, code + types);
        Assert.NotEmpty(taken);
        if (!code.Contains("using e"))
        {
            Assert.Empty(ErrorsUsing(usings, "<p @onclick=\"TakeEd(e)\">x</p>", Members.Replace("int N = 1;", "int N = 1; void TakeEd(Ed x) { }"), code + types));
        }
    }

    [Theory]
    [InlineData("enum e { A }")]
    [InlineData("static class e { public const int A = 1; }")]
    public void A_type_called_e_in_the_code_block_is_not_the_event(string type) =>
        Assert.Empty(ErrorsOf("<p @onclick=\"Add((int)e.A)\">x</p>", Members.Replace("int N = 1;", "int N = 1; " + type), ""));

    [Fact]
    public void A_using_static_without_an_e_leaves_the_event() =>
        Assert.Empty(ErrorsUsing("@using static Names\n@using static Missing.From.Here\n", "<p @onclick=\"Text(e.Type)\">x</p>", Members, "public static class Names { public static int f; }")
            .Where(static d => d.Id != "CS0246"));

    [Fact]
    public void A_call_with_the_event_that_returns_a_handler_is_an_error()
    {
        Assert.Contains(Errors("<Item OnSelect=\"@MakeFrom(e.Length)\" />"), d => d.Id == "CS0619");
        Assert.Contains(Errors("<p @onclick=\"MakeFrom(e.Key!.Length)\">x</p>"), d => d.Id == "CS0619");
        Assert.Empty(Errors("<Item OnSelect=\"@(MakeFrom(e.Length);)\" />"));
    }

    [Theory]
    [InlineData("<Own\n  OnDone=\"@Text(e)\" />")]
    [InlineData("<Own\n  @ondone=\"Text(e)\" />")]
    [InlineData("<Two\n  OnPair=\"@Text(e)\" />")]
    public void An_event_without_one_value_says_so_at_the_attribute(string markup)
    {
        var errors = Errors(markup, Project + " public class Two : NetWasm.UI.Component { public System.Action<int, int>? OnPair { get; set; }" + Build);
        Assert.NotEmpty(errors);
        Assert.All(errors, d => Assert.Equal(("C:\\p\\Host.nwui", 2), (d.Location.GetMappedLineSpan().Path, d.Location.GetMappedLineSpan().StartLinePosition.Line)));
    }

    [Theory]
    [InlineData("<Row Value=\"@N\" OnPick=\"@MakeLong()\" />")]
    [InlineData("<Pair First=\"@N\" OnPick=\"@MakeLong()\" OnDrop=\"@Add(1)\" />")]
    [InlineData("<Pair First=\"@N\" OnPick=\"@Add(1)\" OnDrop=\"@MakeLong()\" />")]
    [InlineData("<Pair First=\"@N\" OnPick=\"@MakeLong()\" OnDrop=\"@MakeLong()\" />")]
    [InlineData("<Pair First=\"@N\" OnPick=\"@Add(1)\" OnDrop=\"@Text(\"\")\" />")]
    public void A_returned_handler_takes_part_in_the_inference(string markup) =>
        Assert.Empty(ErrorsOf(markup, Members.Replace("int N = 1;", "int N = 1; System.Action<long> MakeLong() => _ => { };"),
            "public sealed class Pair<T> : NetWasm.UI.Component { public T First { get; set; } = default!; public System.Action<T>? OnPick { get; set; } public System.Action<T>? OnDrop { get; set; }" + Build));

    [Fact]
    public void Components_of_the_project_with_one_name_are_told_apart()
    {
        const string code = "namespace A { public class Dup : NetWasm.UI.Component { public System.Action? OnSel { get; set; }" + Build + " }"
            + " namespace B { public class Dup : NetWasm.UI.Component { public bool OnSel { get; set; }" + Build + " }"
            + " namespace C { public class Dup : A.Dup { } }"
            + " namespace D { public class Dup { public bool OnOther { get; set; } } }";

        Assert.Empty(ErrorsUsing("", "<B.Dup OnSel=\"@IsOne(1)\" /><A.Dup OnSel=\"@Add(1)\" /><C.Dup OnSel=\"@Add(1)\" />", Members, code));
        Assert.Empty(ErrorsUsing("@using B\n", "<Dup OnSel=\"@IsOne(1)\" />", Members, code));
        Assert.Empty(ErrorsUsing("@using X = B.Dup\n@using Y = A.Dup\n", "<X OnSel=\"@IsOne(1)\" /><Y OnSel=\"@Add(1)\" />", Members, code));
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
          System.Action<string> MakeFrom(int n) => s => { };
          System.Predicate<int> MakeMatch() => n => true;
          object Any => 1;
          bool Has(System.Func<int, bool> f) => f(1);
          void Text(string s) { }
          System.Threading.Tasks.Task Later(NetWasm.UI.DomEvent e) => System.Threading.Tasks.Task.CompletedTask;
        }
        """;

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    private static List<Diagnostic> Errors(string markup) => ErrorsOf(markup, Members, "");

    private static List<Diagnostic> Errors(string markup, string code, params string[] libraries) => ErrorsOf(markup, Members, code, libraries);

    private static List<Diagnostic> ErrorsOf(string markup, string members, string code, params string[] libraries) =>
        ErrorsUsing("@using Kit\n", markup, members, code, libraries);

    private static List<Diagnostic> ErrorsUsing(string usings, string markup, string members, string code, params string[] libraries)
    {
        var references = libraries.Prepend(Kit).Select((l, i) => LazyComponentGeneratorTests.Library("Kit" + i, "#nullable enable\n" + l)).ToArray();
        CSharpGeneratorDriver.Create(
                new[] { new TemplateGenerator().AsSourceGenerator() },
                new AdditionalText[] { new Text("C:\\p\\Host.nwui", usings + "<div>" + markup + "</div>\n" + members) },
                optionsProvider: LazyComponentGeneratorTests.ModelBindingOptions)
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

    private const string Meter = "namespace Other { public class Meter : NetWasm.UI.Component { public bool OnSelect { get; set; }" + Build + " }";

    [Fact]
    public void An_alias_in_the_template_means_the_component_it_names()
    {
        Assert.Empty(ErrorsUsing("@using Choice = Kit.Item\n", "<Choice OnSelect=\"@Add(1)\" />", Members, ""));
        Assert.Empty(ErrorsUsing("@using Choice = global::Mine.Own\n", "<Choice OnDone=\"@Add(1)\" />", Members,
            "namespace Mine { public class Own : NetWasm.UI.Component { public System.Action? OnDone { get; set; }" + Build + " }"));
        Assert.Empty(ErrorsUsing("@using Item = Other.Meter\n", "<Item OnSelect=\"@IsOne(1)\" />", Members, "", Meter));
    }

    [Fact]
    public void A_global_alias_wins_over_a_librarys_component_of_that_name() =>
        Assert.Empty(ErrorsUsing("", "<Item OnSelect=\"@IsOne(1)\" />", Members, "global using Item = Other.Meter;", Meter));

    [Fact]
    public void A_full_name_means_the_librarys_component_beside_an_own_one()
    {
        const string own = "public class Item : NetWasm.UI.Component { public System.Action? OnDone { get; set; } public System.Action? OnClick { get; set; } public bool OnSelect { get; set; }" + Build;
        const string other = "namespace Other { public class Item : NetWasm.UI.Component { public bool OnDone { get; set; } public bool OnClick { get; set; }" + Build + " }";

        Assert.Empty(ErrorsUsing("", "<Other.Item OnDone=\"@IsOne(1)\" OnClick=\"@IsOne(1)\" />", Members, own, other));
        Assert.Empty(ErrorsUsing("@using Choice = Other.Item\n", "<Choice OnDone=\"@IsOne(1)\" />", Members, own, other));
        Assert.Empty(ErrorsUsing("", "<Item OnDone=\"@Add(1)\" OnClick=\"@Add(1)\" />", Members, own, other));

        // Code to run in the library's, though the project's own takes a value there.
        Assert.Empty(ErrorsUsing("", "<Kit.Item OnSelect=\"@Add(1)\" />", Members, own));
    }
}
