using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// C# of recent versions in each place a template takes C#: it compiles, and means what it means in a C# file. What needs
/// the compiler of the SDK (C# 14) is in <c>Templates/NewerCSharp.nwui</c>, as these tests compile with the Roslyn package.
/// </summary>
public class NewerCSharpTests
{
    private const string Code = """

        @code {
            [Reactive] public partial Item? Selected { get; set; }
            [Reactive] public partial object? Shape { get; set; }
            [Reactive] public partial int Count { get; set; }
            public Item[]? Items { get; set; }
            public Item One { get; } = new();
            public (string Key, int Value)[] Pairs { get; set; } = [("a", 1)];
            public Dictionary<string, Item> Map { get; } = new();
            public string Text(params ReadOnlySpan<string> parts) => string.Concat(parts!);
            public void Save() { }
            public Slot? Header { get; set; }
        }
        """;

    private const string Types = """
        global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading.Tasks;
        global using NetWasm.UI; global using NetWasm.UI.Reactive; global using NetWasm.UI.Dom;
        namespace App;

        [Reactive]
        public partial class Item { public partial string Name { get; set; } public partial int Size { get; set; } public Item? Next { get; set; } public string[]? Tags { get; set; } }
        public record Circle(double Radius);
        public record Pair(int Number, string Label);
        public record Square(double Side, string Label);
        public interface IClock { string Now { get; } }
        """;

    // @name, @a.b, @a[0]
    [Theory]
    [InlineData("<p>@Items?[0].Name</p>", "Items?[0].Name")]
    [InlineData("<p>@Items?[0]?.Name</p>", "Items?[0]?.Name")]
    [InlineData("<p>@Items![0].Name</p>", "Items![0].Name")]
    [InlineData("<p>@Items![0]!.Name</p>", "Items![0]!.Name")]
    [InlineData("<p>@Items![^1].Name</p>", "Items![^1].Name")]
    [InlineData("<p>@Selected?.Tags?[0]</p>", "Selected?.Tags?[0]")]
    [InlineData("<p title=\"@Items?[0].Name\">x</p>", "Items?[0].Name")]
    [InlineData("<p title=\"a @Items![0].Name b\">x</p>", "Items![0].Name")]
    [InlineData("<p>@Selected!.Next!.Name!</p>", "Selected!.Next!.Name")]
    [InlineData("<p>@Text([\"a\", .. One.Tags ?? []])</p>", "Text([\"a\",..One.Tags??[]])")]
    [InlineData("<p>@(Shape switch { Circle { Radius: > 1 and < 9 } c => $\"{c.Radius:0.0}\", Square(_, var l) => l, null => \"-\", _ => \"?\" })</p>", "Square(_,varl)=>l")]
    [InlineData("<p>@(Items is [var first, .., { Name: \"z\" }] ? first.Name : \"\")</p>", "Itemsis[varfirst,..,{Name:\"z\"}]")]
    [InlineData("<p>@($$\"\"\"{ \"a\": {{One.Name}} } ) \"\"\")</p>", "$$\"\"\"{\"a\":{{One.Name}}})\"\"\"")]
    [InlineData("<p>@($\"{(Count > 1 ? \"a\" : \"b\")}\")</p>", "$\"{(Count>1?\"a\":\"b\")}\"")]
    [InlineData("<p>@(\"\\e[0m\")</p>", "\"\\e[0m\"")]
    [InlineData("<p class=\"@(Count is >= 5 and < 10 or 20 ? \"on\" : \"off\")\">x</p>", "Countis>=5and<10or20")]
    [InlineData("<p style=\"width: @(Count switch { < 5 => 1, _ => 2 })px\">x</p>", "Countswitch{<5=>1,_=>2}")]
    [InlineData("<p title=\"@((Shape as Square)?.Label ?? \"\")\">x</p>", "(ShapeasSquare)?.Label??\"\"")]
    public void An_expression(string markup, string expected) => Works(markup, expected);

    // Text that only looks like more of the expression.
    [Theory]
    [InlineData("<p>@One.Name?</p>", "One.Name)")]
    [InlineData("<p>@One.Name!</p>", "One.Name)")]
    [InlineData("<p>@One.Name? [x]</p>", "One.Name)")]
    [InlineData("<p>@One.Name?.</p>", "One.Name)")]
    public void Punctuation_after_an_expression_is_text(string markup, string expected) => Works(markup, expected);

    [Theory]
    [InlineData("@if (Selected is { } item) { <b>@item.Name</b> }")]
    [InlineData("@if (Selected is { } item) { <b title=\"@item.Name\">x</b> } else { <i>none</i> }")]
    [InlineData("@if (Selected is { Name: var name, Size: > 1 }) { <b>@name</b> }")]
    [InlineData("@if (Shape is Circle c) { <b>@c.Radius</b> } else if (Shape is Square(var side, _)) { <b>@side</b> } else { <i>x</i> }")]
    [InlineData("@if (Shape is Circle c && c.Radius > 1) { <button @onclick=\"@(() => Count = (int)c.Radius)\">x</button> }")]
    [InlineData("@if (Items is [var first, ..]) { <input @bind=\"first.NameSignal\" /> }")]
    [InlineData("@if (Map.TryGetValue(\"a\", out var found)) { <b>@found.Name</b> }")]
    [InlineData("@if (Selected is not { } item) { <i>none</i> } else { <b>@item.Name</b> }")]
    [InlineData("@if (Selected is null) { <i>none</i> } else if (Selected.Tags is [_, ..]) { <b>x</b> }")]
    [InlineData("@if (Shape is not (Circle or Square)) { <b>x</b> }")]
    public void An_if(string markup) => Works("<div>" + markup + "</div>");

    // A block that doesn't use the variable compiles as it does without one, and stays while the condition holds.
    [Theory]
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <p>No item selected</p> }")]
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <p class=\"item\">none</p> }")]
    [InlineData("@if (Selected is { } a && a.Size > 1) { <b>big</b> } else { <a href=\"/\">none</a> }")]
    [InlineData("@if (Selected is { Size: > 1 } p) { <p>x</p> } else { <p>y</p> }")]
    [InlineData("@if (Selected is { Size: var n } && n > 1 || Count > 1) { <b>n is big</b> }")]
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <p>@Items!.Count(item => item.Size > 1)</p> }")]
    [InlineData("@if (Selected is { } Name && Name.Size > 1) { <b>big</b> } else { <p>@One.Name</p> }")]
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <p>@One.Name</p> <!-- no item --> }")]
    [InlineData("@if (Selected is { } item) { <p>An item is selected</p> }")]
    // Names of members, arguments and types.
    [InlineData("@if (Selected is { } Name && Name.Size > 1) { <b>big</b> } else { <p>@One?.Name @(One is { Name: \"a\" }) @(One is { Name.Length: 1 })</p> }")]
    [InlineData("@if (Selected is { } Name && Name.Size > 1) { <b>big</b> } else { <button @onclick=\"Selected = new Item { Name = nameof(Item) }\">x</button> }")]
    [InlineData("@if (Selected is { } Name && Name.Size > 1) { <b>big</b> } else { <p>@((Name: 1, 2).Item1)</p> }")]
    [InlineData("@if (Selected is { } Circle && Circle.Size > 1) { <b>big</b> } else { <p>@(Shape is Circle ? 1 : 2) @(new Circle(1).Radius) @(((Circle)Shape!).Radius)</p> }")]
    // Names that the block declares again.
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <p>@foreach (var item in Items!) { <b @key=\"item.Name\">@item.Name</b> }</p> }")]
    [InlineData("@if (Selected is { } key && key.Size > 1) { <b>big</b> } else { <p>@foreach (var (key, _) in Pairs) { <b @key=\"key\">@key</b> }</p> }")]
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <p>@if (One.Next is { } item) { <b>@item.Name</b> }</p> }", "Match(")]
    [InlineData("@if (Selected is { } c && c.Size > 1) { <b>big</b> } else { <p>@switch (Shape) { case Circle c when c.Radius > 1: <b>@c.Radius</b> default: <i>c</i> }</p> }")]
    [InlineData("@if (Selected is { } c && c.Size > 1) { <b>big</b> } else { <p>@(Shape is Circle c ? c.Radius : 0) @(Shape switch { Circle c => c.Radius, _ => 0 })</p> }")]
    [InlineData("@if (Selected is { } t && t.Size > 1) { <b>big</b> } else { <p>@((from t in One.Tags ?? [] let u = t select t + u).Count())</p> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <button @onclick=\"var n = Count; foreach (var i in new[] { 1 }) n += i; Count = n\">x</button> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <button @onclick=\"static int Twice(int n) => n * 2; Count = Twice(1)\">x</button> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <button @onclick=\"try { Save(); } catch (Exception n) { Count = n.HResult; }\">x</button> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <button @onclick=\"foreach (var n in new[] { 1 }) { Count += n; }\">x</button> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <p>@((from a in Items! join n in Items! on a.Size equals n.Size select n.Name).Count())</p> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <p>@((from a in Items! join b in Items! on a.Size equals b.Size into n select n.Count()).Sum())</p> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <p>@((from a in Items! select a.Size into n where n > 1 select n).Count())</p> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <p>@switch (One.Next is { } n ? n.Size : 0) { case 0: <i>n</i> default: <b>x</b> }</p> }")]
    [InlineData("@if (Selected is { } n && n.Size > 1) { <b>big</b> } else { <p>n: @if (Count > 1) { <b>x</b> } else { <i>n</i> }</p> }")]
    [InlineData("@if (Selected is { } item && item.Size > 1) { <b>big</b> } else { <Cells><template slot=\"Cell\" context=\"item\"><b>@item.Name</b></template></Cells> }")]
    [InlineData("@if (Selected is { } tab && tab.Size > 1) { <b>big</b> } else { <div><KeepAlive key=\"@Count\" context=\"tab\"><p>@tab</p></KeepAlive></div> }")]
    [InlineData("@if (Selected is { } error && error.Size > 1) { <b>big</b> } else { <div><ErrorBoundary><p>x</p><template slot=\"Fallback\"><p>@error.Exception.Message</p></template></ErrorBoundary></div> }")]
    // Read as text, not as C#.
    [InlineData("@if (Selected is { } change && change.Size > 1) { <b>big</b> } else { <input @bind=\"One.NameSignal\" @bind:event=\"change\" /> }")]
    [InlineData("@if (Selected is { } Enter && Enter.Size > 1) { <b>big</b> } else { <input @onkeydown:keys=\"Enter\" @onkeydown=\"Save\" /> }")]
    public void An_if_whose_block_does_not_use_the_variable(string markup, string? other = null)
    {
        var source = Works("<div>" + markup + "</div>", "When(()=>");
        if (other is null)
        {
            Assert.DoesNotContain("Match(()=>", source);
        }
    }

    // Wherever the block's C# can use it, the variable is there.
    [Theory]
    [InlineData("<p title=\"a @item.Name b\">x</p>")]
    [InlineData("<p class=\"@(item.Size > 1 ? \"on\" : \"off\")\">x</p>")]
    [InlineData("<p>@($\"a {item.Name}\")</p>")]
    [InlineData("<p>@nameof(item)</p>")]
    [InlineData("<p>@(new { item }.item.Name)</p>")]
    [InlineData("<p>@(Items!.Count(x => x == item))</p>")]
    [InlineData("<p>@(Items!.Count(item => item.Size > 1) + item.Size)</p>")]
    [InlineData("<p>@((from t in item.Tags ?? [] select t).Count())</p>")]
    [InlineData("<p>@(Shape switch { Item item => 1, _ => item.Size })</p>")]
    [InlineData("<input @bind=\"item.NameSignal\" />")]
    [InlineData("<button @onclick=\"item.Size++\">x</button>")]
    [InlineData("<button @onclick=\"Save(); item.Size = 1\">x</button>")]
    [InlineData("<button @onclick=\"@(async () => { await Task.Yield(); item.Size++; })\">x</button>")]
    [InlineData("<button @onclick=\"await Task.Delay(item.Size)\">x</button>")]
    [InlineData("<button @onclick=\"foreach (var t in item.Tags!) { Count += t.Length; }\">x</button>")]
    [InlineData("<p>@if (item.Size > 1) { <b>x</b> }</p>")]
    [InlineData("<p>@if (Count > 1) { <b>x</b> } else { <b>@item.Name</b> }</p>")]
    [InlineData("<p>@switch (item.Size) { case 1: <b>x</b> }</p>")]
    [InlineData("<p>@switch (Count) { case var n when n > item.Size: <b>x</b> default: <i>y</i> }</p>")]
    [InlineData("<p>@switch (Count) { case 1: <b>x</b> default: <i>@item.Name</i> }</p>")]
    [InlineData("<p>@foreach (var t in item.Tags ?? []) { <b>@t</b> }</p>")]
    [InlineData("<p>@foreach (var t in Items!) { <b @key=\"(t, item)\">@t.Name</b> }</p>")]
    [InlineData("<Row Name=\"@item.Name\" />")]
    [InlineData("<p>@render(item.Name)</p>")]
    [InlineData("<p>@render(Header) { <b>@item.Name</b> }</p>")]
    [InlineData("<Cells><template slot=\"Cell\" context=\"cell\"><b>@cell.Name @item.Name</b></template></Cells>")]
    [InlineData("<div><KeepAlive key=\"@item.Name\"><p>x</p></KeepAlive></div>")]
    [InlineData("<div><ErrorBoundary><p>x</p><template slot=\"Fallback\"><p>@item.Name</p></template></ErrorBoundary></div>")]
    public void An_if_whose_block_uses_the_variable(string block) =>
        Works("<div>@if (Selected is { } item) { " + block + " }</div>", "Match(()=>");

    [Fact]
    public void A_condition_is_matched_again_with_the_variables_it_uses_itself() =>
        Works("<div>@if (Selected is not { } item) { <i>none</i> } else if (item.Next is { } next) { <b>@next.Name</b> } else { <p>no item</p> }</div>", "Match(()=>");

    [Fact]
    public void An_if_with_a_variable_can_animate_out() =>
        Works("<div>@if (Selected is { } item) animate-exit { <b>@item.Name</b> }</div>", "AnimatedMatch(");

    [Theory]
    [InlineData("case Circle { Radius: > 1 } c: <b>@c.Radius</b>")]
    [InlineData("case Circle(var r): <b>@r</b> default: <i>x</i>")]
    [InlineData("case Square { Label: { Length: > 3 } l }: <b>@l</b>")]
    [InlineData("case Square { Label.Length: > 3 }: <b>x</b>")]
    [InlineData("case Square(> 1 and < 5, \"a\" or \"b\"): <b>x</b>")]
    [InlineData("case int and (> 1 or < -5): <b>x</b> case not null: <i>x</i>")]
    [InlineData("case string and ['a', .. var rest]: <b>@rest</b>")]
    [InlineData("case Circle c when c.Radius is > 1 and < 3: <b>@c.Radius</b>")]
    [InlineData("case (int a, int b): <b>@a</b>")]
    [InlineData("case Circle c when (Count > 1 ? c.Radius : 0) > 1: <b>x</b>")]
    [InlineData("case \"\"\"a:b\"\"\": <b>x</b>")]
    public void A_switch(string cases) => Works("<div>@switch (Shape) { " + cases + " }</div>");

    [Fact]
    public void A_switch_on_a_tuple() => Works("<div>@switch ((Shape, Count)) { case (Circle c, > 1): <b>@c.Radius</b> case (_, 0): <i>x</i> }</div>");

    [Theory]
    [InlineData("@foreach (var (key, value) in Pairs) { <li>@key @value</li> }")]
    [InlineData("@foreach (var (key, value) in Pairs) { <li @key=\"key\" title=\"@key\" @onclick=\"@(() => Count = value)\">@value</li> }")]
    [InlineData("@foreach (var (key, item) in Map.ToArray()) { <li>@key <input @bind=\"item.NameSignal\" /></li> }")]
    [InlineData("@foreach (var (key, _) in Pairs) { <li>@key</li> }")]
    [InlineData("@foreach ((string key, int value) in Pairs) { <li>@key @value</li> }")]
    [InlineData("@foreach ((string key, var value) in Pairs) { <li>@if (value > 1) { <b>@key</b> }</li> }")]
    [InlineData("@foreach (var ((a, b), c) in new[] { ((1, 2), 3) }) { <li>@a @b @c</li> }")]
    [InlineData("@foreach (var (key, value) in Pairs) { <Row Name=\"@key\" @key=\"value\" /> }")]
    [InlineData("@foreach (var größe in Pairs) { <li>@größe.Key</li> }")]
    [InlineData("@foreach (var (i, item) in Items!.Index().ToArray()) { <li>@i @item.Name</li> }")]
    [InlineData("@foreach (var (index, item) in Items!.Select((item, i) => (i, item)).ToArray()) { <li>@index @item.Name</li> }")]
    [InlineData("@foreach (var n in (int[])[1, 2, .. Enumerable.Range(3, 2)]) { <li>@n</li> }")]
    [InlineData("@foreach ((string Key, int Value) pair in Pairs) { <li>@pair.Key</li> }")]
    [InlineData("@foreach (Item? item in Items!) { <li>@item?.Name</li> }")]
    [InlineData("@foreach (int? n in new int?[] { 1, null }) { <li @key=\"n ?? 0\">@n</li> }")]
    [InlineData("@foreach (var (key, (name, _)) in new[] { (1, (\"a\", 2)) }) { <li>@key @name</li> }")]
    [InlineData("@foreach (var (radius, label) in new[] { new Pair(1, \"a\") }) { <li>@radius @label</li> }")]
    [InlineData("@foreach (var item in Items ?? []) { <li>@item.Name</li> }")]
    public void A_foreach(string markup) => Works("<ul>" + markup + "</ul>");

    [Theory]
    [InlineData("Count++")]
    [InlineData("Selected ??= new()")]
    [InlineData("(Count, One.Size) = (One.Size, Count)")]
    [InlineData("Selected?.Next?.Tags?.CopyTo(new string[1], 0)")]
    [InlineData("@(static (_) => { })")]
    [InlineData("if (Shape is Circle { Radius: var r }) Count = (int)r; else Save()")]
    [InlineData("var (a, b) = Pairs[0]; Count = b")]
    [InlineData("Count = Shape switch { Circle c => (int)c.Radius, _ => 0 }")]
    [InlineData("int[] all = [1, .. new[] { 2 }]; Count = all[^1]")]
    [InlineData("static int Twice(int x) => x * 2; Count = Twice(Count)")]
    [InlineData("One.Name = Text('a' + string.Empty)")]
    public void A_handler(string code) => Works("<button @onclick=\"" + code + "\">x</button>");

    [Theory]
    [InlineData("@prop int[] Numbers = [1, 2];")]
    [InlineData("@prop (int X, string Y) Pair = (1, \"a\");")]
    [InlineData("@prop required (int X, string Y) Pair;")]
    [InlineData("@prop Func<int, int> Map2 = static x => x + 1;")]
    [InlineData("@prop Func<int, int>? Map2;")]
    [InlineData("@prop string Raw = \"\"\"a \"b\" c\"\"\";")]
    [InlineData("@prop int[] Numbers = [];")]
    [InlineData("@prop Func<int, int>? Map2 = x => x;")]
    [InlineData("@prop List<int> Numbers = new();")]
    [InlineData("@prop Dictionary<string, List<int?>> Lists = new() { [\"a\"] = [1, null] };")]
    [InlineData("@prop bool Big = 1 >= 0;")]
    [InlineData("@prop string größe = \"a\";")]
    [InlineData("@using Pair2 = (int X, string Y)\n@prop Pair2 P;")]
    [InlineData("@using static System.Math")]
    [InlineData("@using Names = System.Collections.Generic.List<string>\n@prop Names N = [];")]
    [InlineData("@inject IClock Clock")]
    [InlineData("@event (int X, int Y) Moved;")]
    [InlineData("@typeparam T where T : struct, INumber<T>")]
    [InlineData("@typeparam T where T : notnull, allows ref struct")]
    public void A_declaration(string line) => Works("@using System.Numerics\n" + line + "\n<p>x</p>");

    [Theory]
    [InlineData("public required string Must { get; init; }")]
    [InlineData("private readonly System.Threading.Lock gate = new(); public void Go() { lock (gate) { } }")]
    [InlineData("public partial string Later { get; } public partial string Later { get => \"a\"; }")]
    [InlineData("public const string Json = $$\"\"\"{ \"a\": \"}\" }\"\"\";")]
    [InlineData("public ReadOnlySpan<byte> Bytes => \"}{\"u8;")]
    [InlineData("private sealed record Point(int X, int Y = 0); private readonly Point p = new(1) { Y = 2 };")]
    [InlineData("private sealed class Named(string name) { public string Name => name; }")]
    [InlineData("private static T Add<T>(T a, T b) where T : System.Numerics.INumber<T> => a + b;")]
    [InlineData("private static char Brace => '}';")]
    public void Members_of_the_code_block(string member) => Works("<p>x</p>\n@code { " + member + " }");

    [Theory]
    [InlineData("<Row Name=\"@(Selected?.Name ?? \"-\")\" />")]
    [InlineData("<Row Numbers=\"@([1, 2, .. new[] { 3 }])\" />")]
    [InlineData("<Row Numbers=\"@Items?[0].Tags?.Select(t => t.Length).ToArray()\" />")]
    [InlineData("<Row Pair=\"@((1, \"a\"))\" />")]
    [InlineData("<Row Name=\"@(Count is > 1 and < 5 ? \"a\" : \"b\")\" />")]
    [InlineData("<Primary Name=\"a\" />")]
    public void A_component(string markup) => Works("<div>" + markup + "</div>");

    private static string Works(string template, string? expected = null)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        const string components = """
            namespace App;
            public sealed class Row : Component
            {
                public string Name { get; set; } = "";
                public int[]? Numbers { get; set; }
                public (int X, string Y) Pair { get; set; }
                protected override Node Build() => Html.P();
            }

            public sealed class Cells : Component
            {
                public Slot<Item>? Cell { get; set; }
                protected override Node Build() => Html.P();
            }

            public sealed class Primary(IClock clock) : Component
            {
                public string Name { get; set; } = "";
                protected override Node Build() => Html.P(clock.Now);
            }
            """;
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(Types, parse), CSharpSyntaxTree.ParseText(components, parse) },
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Append(typeof(Component).Assembly.Location)
                .Distinct().Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var text = template.Contains("@code") ? template : template + Code;
        CSharpGeneratorDriver.Create(
                new[] { new TemplateGenerator().AsSourceGenerator(), new ReactiveGenerator().AsSourceGenerator(), new ReactiveClassGenerator().AsSourceGenerator() },
                new[] { new InMemoryText(text) },
                parse,
                new Options(new() { ["build_property.RootNamespace"] = "App", ["build_property.ProjectDir"] = "C:\\p\\",
                    // The options of @bind need it; the other templates are compiled without, as most apps are.
                    ["build_property.NetWasmUIModelBinding"] = template.Contains("@bind:") ? "true" : "false" }))
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var found);

        // Warnings in the template count: its author can't change the generated code they'd come from.
        var problems = found.Concat(output.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error
            || (d.Severity == DiagnosticSeverity.Warning && d.Location.GetMappedLineSpan().Path.EndsWith("Host.nwui", StringComparison.Ordinal)))
            .Select(d => d.Id + " " + d.GetMessage()).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        var source = string.Concat(output.SyntaxTrees.Single(t => t.FilePath.EndsWith("Host.nwui.g.cs", StringComparison.Ordinal)).ToString().Split('\n')
            .Where(line => !line.TrimStart().StartsWith("#line", StringComparison.Ordinal))
            .SelectMany(line => line.Where(c => !char.IsWhiteSpace(c))));
        Assert.Contains(expected ?? string.Empty, source);
        return source;
    }

    private sealed class InMemoryText(string text) : AdditionalText
    {
        public override string Path => "C:\\p\\Host.nwui";

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class Options(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values(new());

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Values(new());
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
