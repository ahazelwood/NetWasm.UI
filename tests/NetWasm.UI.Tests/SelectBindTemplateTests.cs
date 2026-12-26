using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@bind</c> on a <c>&lt;select&gt;</c> in a project without <c>NetWasmUIModelBinding</c>. This project has it on, so
/// the templates here are compiled at run time. A browser drops a select's value that none of its options has at that
/// moment, which <see cref="FakeDomHost"/> doesn't copy, so these tests check the order the browser gets.
/// </summary>
public class SelectBindTemplateTests : RendererTest
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();

    private static string Source(string template, bool modelBinding = false)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Page.nwui", template, "SelectPages", "C:\\p\\",
            binding: modelBinding ? new BindSettings(true, false, null) : null);
        Assert.Null(result.Diagnostic);
        return result.Source!;
    }

    private Component Mount(string template)
    {
        const string usings = "global using System; global using System.Collections.Generic; global using System.Linq;";
        var compilation = CSharpCompilation.Create(
            "SelectPages" + Guid.NewGuid().ToString("N"),
            new[] { Source(template), usings }.Select(s => CSharpSyntaxTree.ParseText(s, new CSharpParseOptions(LanguageVersion.Preview))),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var page = (Component)Activator.CreateInstance(Assembly.Load(stream.ToArray()).GetType("SelectPages.Page")!)!;
        App.Mount(page, "#app");
        return page;
    }

    private static T Get<T>(Component page, string name) => (T)page.GetType().GetProperty(name)!.GetValue(page)!;

    /// <summary>Checks that every select got its value once its options were in it, with their values and texts.</summary>
    private void AssertValueSetAfterOptions(string expected, int selects = 1)
    {
        var all = Dom.QueryAll("select", _ => true);
        Assert.Equal(selects, all.Count);
        foreach (var select in all)
        {
            Assert.Equal(expected, select.Properties["value"]);
            Assert.Contains(select.Descendants(), n => n.Tag == "option" && n.OptionValue == expected);
            var inside = select.Descendants().Select(n => n.Id).ToHashSet();
            var set = Dom.Log.FindLastIndex(l => l.Item1 == "SetProperty" && l.Item2.StartsWith(select.Id + " value=", StringComparison.Ordinal));
            var options = Dom.Log.FindLastIndex(l => l.Item1 is "SetProperty" or "SetText" or "AppendChild" or "InsertBefore"
                && l.Item2.Split(' ') is var p
                && int.TryParse(l.Item1 is "AppendChild" or "InsertBefore" ? p[2] : p[0], out var id) && inside.Contains(id));
            Assert.True(set > options, "The value was set before an option was ready:\n" + string.Join("\n", Dom.Log));
        }
    }

    [Fact]
    public void Fixed_options_come_before_the_value()
    {
        var page = Mount("""
            <div><select id="kind" @bind="Kind"><option value="plain">plain (fast)</option><option value="reactive">reactive (live)</option></select></div>
            @code { public Signal<string> Kind { get; } = new("reactive"); }
            """);

        AssertValueSetAfterOptions("reactive");

        Fire(Dom.Query("select")!, "input", "plain");
        Assert.Equal("plain", Get<Signal<string>>(page, "Kind").Value);
    }

    [Theory]
    [InlineData("@foreach (var k in Kinds) { <option value=\"@k\" @key=\"k\">Kind @k</option> }")]
    [InlineData("@foreach (var k in Kinds) { <option @key=\"k\">@k</option> }")]
    [InlineData("<option value=\"\">none</option>@foreach (var k in Kinds) { <option value=\"@k\" @key=\"k\">Kind @k</option> }<option value=\"z\">last</option>")]
    [InlineData("<optgroup label=\"All\">@foreach (var k in Kinds) { <option value=\"@k\" @key=\"k\">Kind @k</option> }</optgroup>")]
    [InlineData("@if (Kinds.Count > 0) { <option value=\"b\">Kind b</option> }")]
    [InlineData("<option>@Kinds[1]</option>")]
    public void Options_from_code_come_before_the_value(string options)
    {
        Mount($$"""
            <div><select @bind="Kind">{{options}}</select></div>
            @code { public Signal<string> Kind { get; } = new("b"); public List<string> Kinds { get; } = new() { "a", "b" }; }
            """);

        AssertValueSetAfterOptions("b");
    }

    [Theory]
    [InlineData("<option value=\"a\">Kind a</option><option value=\"b\">Kind b</option>")]
    [InlineData("<option>@row</option><optgroup label=\"More\"><option>@Kinds[1]</option></optgroup>")]
    [InlineData("@foreach (var k in Kinds) { <option @key=\"k\">@k</option> }")]
    public void A_select_in_a_row_gets_its_value_after_its_options(string options)
    {
        Mount($$"""
            <div>@foreach (var row in Rows) { <p @key="row">@row <select title="@row" @bind="Kind">{{options}}</select></p> }</div>
            @code
            {
                public Signal<string> Kind { get; } = new("b");
                public List<string> Kinds { get; } = new() { "a", "b" };
                public List<string> Rows { get; } = new() { "1", "2" };
            }
            """);

        AssertValueSetAfterOptions("b", selects: 2);
        Assert.Equal(new[] { "1", "2" }, Dom.QueryAll("select", _ => true).Select(s => s.Attributes["title"]));
    }

    [Theory]
    [InlineData("value=\"@Kind.Value\"")]
    [InlineData("@attributes=\"Extra\" @bind=\"Kind\"")]
    [InlineData("@bind=\"Name\"")]
    public void The_value_attribute_a_splat_and_a_form_field_wait_for_the_options_too(string attributes)
    {
        Mount($$"""
            <div><select {{attributes}}><option value="a">Kind a</option><option value="b">Kind b</option></select></div>
            @code
            {
                public Signal<string> Kind { get; } = new("b");
                public NetWasm.UI.Forms.Field<string> Name { get; } = new("b");
                public Content[] Extra { get; } = { NetWasm.UI.Html.Attr("title", "t") };
            }
            """);

        AssertValueSetAfterOptions("b");
    }

    // The browser module that applies the value again is a download, so only a select brings it.
    [Theory]
    [InlineData("<option value=\"a\">A</option>")]
    [InlineData("@foreach (var k in kinds) { <option @key=\"k\">@k</option> }")]
    [InlineData("<KindOptions />")]
    public void Only_a_select_uses_the_browser_module(string options)
    {
        var source = Source($"<div><select @bind=\"kind\">{options}</select><input @bind=\"kind\" /></div>");

        Assert.Equal(1, CountOf(source, "TemplateRuntime.BindSelect("));
        Assert.Equal(1, CountOf(source, "Html.Bind("));
    }

    // The event binding.mjs sends when the value is empty and no option is.
    [Theory]
    [InlineData("Signal<string>", "Kind.Value")]
    [InlineData("NetWasm.UI.Forms.Field<string>", "Kind.Value")]
    public void An_offered_option_is_written(string type, string read)
    {
        var page = Mount($$"""
            <div><select @bind="Kind"><option value="a">Kind a</option></select></div>
            @code { public {{type}} Kind { get; } = new(""); public string Read => {{read}}; }
            """);

        Fire(Dom.Query("select")!, "nwui-default-option", "a");

        Assert.Equal("a", Get<string>(page, "Read"));
        Assert.Equal("a", Dom.Query("select")!.Properties["value"]);
    }

    [Fact]
    public void A_multiple_select_keeps_its_binder()
    {
        var source = Source("<select multiple @bind=\"kind\">@foreach (var k in kinds) { <option @key=\"k\">@k</option> }</select>");

        Assert.Equal(1, CountOf(source, "Html.Bind("));
        Assert.DoesNotContain("BindSelect", source);
    }

    private static int CountOf(string text, string part) => text.Split(part).Length - 1;
}
