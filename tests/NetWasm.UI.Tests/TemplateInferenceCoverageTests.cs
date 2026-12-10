using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Generic type inference: the inference data read from a template's <c>@typeparam</c> and <c>@code</c>, from C#
/// symbols and from the serialized form, and the less common attribute shapes of an inferred tag.
/// </summary>
public partial class TemplateTests
{
    private const string ListOf = "global::System.Collections.Generic.IReadOnlyList";

    [Fact]
    public void A_template_component_reads_its_constraints_props_and_code_members()
    {
        const string text = """
            @typeparam T where T : notnull, IReadOnlyList<int>
            @prop T First = default!;
            @code {
                public required Func<T, string> Show { get; set; }
                public T Seed { get; init; } = default!;
                public Prop<IReadOnlyList<T>> Rows { get; set; }
                public NetWasm.UI.Prop<T> Picked { get; set; }
                public static T Shared { get; set; } = default!;
                public T Hidden { get; private set; } = default!;
                public Fruit<T>[] Baskets { get; set; } = null!;
                public (T, Fruit) Mixed { get; set; }
            }
            <div></div>
            """;

        var g = GenericComponent.ParseAll(TemplateCompiler.GenericComponentOf("C:\\p\\Grid.nwui", text))["Grid"];

        Assert.True(g.CanInfer);
        Assert.Equal($" where T : notnull, {ListOf}<int>", g.Constraints);
        Assert.Equal(new[] { "Show" }, g.Required);
        Assert.Equal(new[] { "Seed" }, g.InitOnly);
        Assert.Equal(
            new[]
            {
                "First=T(reactive)",
                "Picked=T(reactive)",
                $"Rows={ListOf}<T>(reactive)",
                "Seed=T",
                "Show=global::System.Func<T, string>",
            },
            g.Props.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value.Type + (p.Value.Reactive ? "(reactive)" : string.Empty)));
    }

    [Theory]
    [InlineData("@typeparam T where T : Fruit")]    // a type this file can't qualify
    [InlineData("@typeparam T where T")]            // no ':'
    public void A_template_component_with_a_constraint_it_cant_repeat_doesnt_infer(string typeparam)
    {
        var all = TemplateCompiler.GenericComponentOf("C:\\p\\Grid.nwui", typeparam + "\n@prop T Value = default!;\n<div></div>");

        Assert.False(GenericComponent.ParseAll(all)["Grid"].CanInfer);
        var parent = TemplateCompiler.Compile("C:\\p\\App.nwui", "<div><Grid Value=\"@v\" /></div>", "App", "C:\\p\\", genericComponents: all);
        Assert.Contains("a constraint of its type parameters names a type this template can't see", parent.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("Fruit<TItem>[]")]
    [InlineData("(TItem, Fruit)")]
    [InlineData("TItem*")]
    public void Template_property_types_built_on_unknown_types_arent_qualified(string type)
    {
        Assert.Null(GenericComponent.Qualify(type, new HashSet<string> { "TItem" }));
    }

    [Fact]
    public void A_csharp_component_reads_unmanaged_and_skips_static_and_untyped_members()
    {
        var compilation = CSharpCompilation.Create(
            "T",
            new[]
            {
                CSharpSyntaxTree.ParseText("""
                    public class Base<T> { public static T Shared { get; set; } = default!; public T Inherited { get; set; } = default!; }
                    public class Un<T> : Base<T> where T : unmanaged { public dynamic Loose { get; set; } = null!; public T Value { get; set; } }
                    """),
            },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var g = GenericComponent.FromSymbol(compilation.GetTypeByMetadataName("Un`1")!);

        Assert.Equal(" where T : unmanaged", g.Constraints);
        Assert.Equal(new[] { "Inherited", "Value" }, g.Props.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void Serialized_components_merge_the_two_sides_of_one_class_and_drop_clashing_names()
    {
        // A template and a hand-written C# part of the same class: each side knows its own members.
        var template = new GenericComponent("Grid", new[] { "T" }) { CanInfer = true, Props = { ["Rows"] = new InferableProp(ListOf + "<T>", reactive: true) } };
        template.Required.Add("Rows");
        var code = new GenericComponent("Grid", new[] { "T" })
        {
            CanInfer = true,
            Constraints = " where T : class",
            Props = { ["Rows"] = new InferableProp("T", reactive: false), ["Key"] = new InferableProp("global::System.Func<T, int>", reactive: false) },
        };
        code.InitOnly.Add("Key");
        var refused = new GenericComponent("Grid", new[] { "T" }) { CanInfer = false };

        // Two classes named Cell with different type parameters: the name is left to the C# compiler.
        var one = new GenericComponent("Cell", new[] { "T" }) { CanInfer = true };
        var two = new GenericComponent("Cell", new[] { "T", "U" }) { CanInfer = true };

        var all = GenericComponent.ParseAll(string.Join("\n", template.Serialize(), string.Empty, code.Serialize(), one.Serialize(), two.Serialize()) + "\n");

        Assert.Equal(new[] { "Grid" }, all.Keys);
        var grid = all["Grid"];
        Assert.True(grid.CanInfer);
        Assert.Equal(" where T : class", grid.Constraints);
        Assert.Equal(new[] { "Rows" }, grid.Required);
        Assert.Equal(new[] { "Key" }, grid.InitOnly);
        Assert.Equal(ListOf + "<T>", grid.Props["Rows"].Type);   // the first side's wins
        Assert.Equal("global::System.Func<T, int>", grid.Props["Key"].Type);

        var merged = GenericComponent.ParseAll(code.Serialize() + "\n" + template.Serialize() + "\n" + refused.Serialize())["Grid"];
        Assert.Equal(" where T : class", merged.Constraints);
        Assert.False(merged.CanInfer);
    }

    [Fact]
    public void A_lambda_for_a_non_func_delegate_infers_nothing()
    {
        var box = new GenericComponent("Box", new[] { "T" })
        {
            CanInfer = true,
            Props = { ["Value"] = new InferableProp("T", reactive: false), ["Done"] = new InferableProp("global::System.Action<T>", reactive: false) },
        };

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<div><Box Done=\"@(x => Log(x))\" /></div>", "App", "C:\\p\\", genericComponents: box.Serialize());

        Assert.Contains("no attribute here sets a property that uses 'T' (Done, Value)", result.Diagnostic!.Message);
    }

    [Theory]
    // The lambda's return type is the Func's last top-level type argument, commas inside it included.
    [InlineData("global::System.Func<int, global::System.Collections.Generic.KeyValuePair<T, string>>", true)]
    [InlineData("global::System.Func<global::System.Collections.Generic.KeyValuePair<T, int>, (int, string)>", false)]
    public void A_lambda_infers_from_the_whole_return_type_of_its_func(string type, bool infers)
    {
        var box = new GenericComponent("Box", new[] { "T" }) { CanInfer = true, Props = { ["Make"] = new InferableProp(type, reactive: false) } };

        var result = TemplateCompiler.Compile("C:\\p\\App.nwui", "<div><Box Make=\"@(i => pair)\" /></div>", "App", "C:\\p\\", genericComponents: box.Serialize());

        if (infers)
        {
            Assert.Null(result.Diagnostic);
            Assert.Contains("__nwInfer0", result.Source);
        }
        else
        {
            Assert.Contains("no attribute here sets a property that uses 'T' (Make)", result.Diagnostic!.Message);
        }
    }

    [Fact]
    public void An_inferred_tag_at_the_root_of_a_foreach_body_keeps_its_key_out_of_the_inference()
    {
        var (generator, errors, inferred, source) = CompileInferred("""
            <ul>
                @foreach (var i in list) {
                    <Box @key="i" Value="@i" />
                }
            </ul>
            """);

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(new[] { "__nwInfer0<int>" }, inferred);
        Assert.DoesNotContain("@key", source);
    }

    [Fact]
    public void Bind_to_a_prop_of_a_signal_infers_from_the_signal_it_is_given()
    {
        var (generator, errors, inferred, _) = CompileInferred("<div><PropSignal @bind-S=\"count\" /></div>");

        Assert.Empty(generator);
        Assert.Empty(errors);
        Assert.Equal(new[] { "__nwInfer0<int>" }, inferred);
    }
}
