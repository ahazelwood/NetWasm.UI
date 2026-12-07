using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Generic type inference: a generic component tag that gives no type arguments gets them from its attributes.
/// Rendered through the components generated from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    [Fact]
    public void Generic_tags_infer_their_type_arguments()
    {
        var host = new InferHost();
        App.Mount(host, "#app");

        Assert.Equal(new[] { "Ada", "Bo" }, Dom.QueryAll("b").Select(b => b.Children[0].Text));
        var items = Dom.QueryAll("li");
        Assert.Equal("true", items[1].Attributes["aria-selected"]);
        Fire(items[0], "click");
        Assert.Equal("Ada", host.Picked.Value);   // @bind-Selected is the host's signal

        var pills = Dom.QueryAll("span", Has("pills"));
        Assert.Equal("1+2", pills[0].Children[0].Text);
        Assert.Equal("1,2", pills[1].Children[0].Text);

        // A Prop<T> given an @expr is passed as a getter, so it still follows the parent's signal.
        host.Numbers.Value = new[] { 3 };
        Assert.Equal("3", pills[0].Children[0].Text);
    }

    [Fact]
    public void A_generic_parent_infers_a_child_from_its_own_type_parameter()
    {
        var parent = new GenericParent<int> { Items = new(new[] { 7, 8 }) };
        App.Mount(parent, "#app");

        Assert.Equal(new[] { "7", "8" }, Dom.QueryAll("i").Select(i => i.Children[0].Text));
    }

    [Fact]
    public void Inference_emits_a_generic_method_with_renamed_type_parameters()
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\Host.nwui",
            "<div><DataList Items=\"@names\" Busy=\"@true\" /></div>",
            "App",
            "C:\\p\\",
            genericComponents: new GenericComponent("DataList", new[] { "TItem" })
            {
                CanInfer = true,
                Constraints = " where TItem : notnull",
                Props = { ["Items"] = new InferableProp("global::System.Collections.Generic.IReadOnlyList<TItem>", reactive: false) },
            }.Serialize());

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("private static DataList<__nwTItem> __nwInfer0<__nwTItem>(global::System.Collections.Generic.IReadOnlyList<__nwTItem> __nwA0) where __nwTItem : notnull", result.Source);
        Assert.Contains("=> new DataList<__nwTItem> { Items = __nwA0 };", result.Source);
        Assert.Contains("global::NetWasm.UI.TemplateRuntime.With(__nwInfer0(", result.Source);
        Assert.Contains("__nwC.", result.Source);
    }

    [Theory]
    [InlineData("<div><Pair First=\"@a\" /></div>", "no attribute here sets a property that uses 'TSecond'")]
    [InlineData("<div><Pair First=\"@a\" TSecond=\"int\" /></div>", "give all of its type arguments")]
    [InlineData("<div><Pair First=\"@a\" Second=\"@b\" @ref=\"pair\" /></div>", "'@ref' on <Pair> needs its type arguments")]
    public void Inference_errors_say_why(string template, string message)
    {
        var pair = new GenericComponent("Pair", new[] { "TFirst", "TSecond" })
        {
            CanInfer = true,
            Props =
            {
                ["First"] = new InferableProp("TFirst", reactive: false),
                ["Second"] = new InferableProp("TSecond", reactive: false),
            },
        };

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\", genericComponents: pair.Serialize());

        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Fact]
    public void Inference_needs_every_required_property_among_the_inferring_attributes()
    {
        var box = new GenericComponent("Box", new[] { "T" }) { CanInfer = true, Props = { ["Value"] = new InferableProp("T", reactive: false) } };
        box.Required.Add("Label");

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", "<div><Box Value=\"@v\" Label=\"x\" /></div>", "App", "C:\\p\\", genericComponents: box.Serialize());

        Assert.Contains("required property 'Label'", result.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("IReadOnlyList<TItem>", "global::System.Collections.Generic.IReadOnlyList<TItem>")]
    [InlineData("Signal<IReadOnlyList<TItem>?>", "global::NetWasm.UI.Reactive.Signal<global::System.Collections.Generic.IReadOnlyList<TItem>?>")]
    [InlineData("Func<TItem, string>", "global::System.Func<TItem, string>")]
    [InlineData("TItem[]", "TItem[]")]
    [InlineData("(TItem Item, int Index)", "(TItem Item, int Index)")]
    [InlineData("Func<TItem, Content>", "global::System.Func<TItem, global::NetWasm.UI.Content>")]
    [InlineData("System.Collections.Generic.IReadOnlyList<TItem>", "global::System.Collections.Generic.IReadOnlyList<TItem>")]
    [InlineData("global::System.Func<TItem, bool>", "global::System.Func<TItem, bool>")]
    [InlineData("Fruit<TItem>", null)]
    [InlineData("IReadOnlyList<Fruit>", null)]
    [InlineData("My.IReadOnlyList<TItem>", null)]
    public void Template_property_types_are_qualified_from_well_known_names_only(string type, string? expected)
    {
        Assert.Equal(expected, GenericComponent.Qualify(type, new HashSet<string> { "TItem" }));
    }
}
