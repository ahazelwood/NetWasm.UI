using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// &lt;DynamicComponent&gt;: rendered through the components generated from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    private static Func<FakeDomHost.FakeNode, bool> HasClass(string cls) =>
        n => n.Attributes.GetValueOrDefault("class")?.Split(' ').Contains(cls) == true;

    // ---- <DynamicComponent> ----

    [Fact]
    public void Dynamic_rebuilds_only_when_the_factory_changes_and_passes_attributes_on()
    {
        ViewPane.Built = 0;
        EditPane.Built = 0;
        var host = new DynamicHost();
        App.Mount(host, "#app");

        var view = Dom.Query("p", HasClass("view"))!;
        Assert.Equal("<p class=\"view pane\" data-other=\"0\">view v0</p>", view.ToHtml());
        Fire(view, "click");
        Assert.Equal(1, host.Clicks.Value);

        // Other is read by the factory expression: it re-runs, picks the same method group, and keeps the component.
        host.Other.Value = 1;
        Assert.Same(view, Dom.Query("p", HasClass("view")));
        Assert.Equal(1, ViewPane.Built);
        Assert.Equal("1", view.Attributes["data-other"]);

        host.Editing.Value = true;
        Assert.Null(Dom.Query("p", HasClass("view")));
        var edit = Dom.Query("input")!;
        Assert.Equal("dark", edit.Properties["value"]);   // built where it is shown: sees the host's context
        Assert.Equal("edit pane", edit.Attributes["class"]);
        Assert.Equal(1, EditPane.Built);

        host.Editing.Value = false;
        Assert.Null(Dom.Query("input"));
        Assert.Equal(2, ViewPane.Built);
    }

    [Fact]
    public void Dynamic_with_a_null_factory_shows_nothing_until_it_gets_one()
    {
        var host = new DynamicHost();
        App.Mount(host, "#app");
        Assert.Single(Dom.QueryAll("p"));

        host.Other.Value = 100;
        Assert.Equal(2, Dom.QueryAll("p").Count);

        host.Other.Value = 0;
        Assert.Single(Dom.QueryAll("p"));
    }

    [Theory]
    [InlineData("<div><DynamicComponent /></div>", "needs Component=")]
    [InlineData("<div><DynamicComponent Component=\"Card\" /></div>", "needs Component=")]
    [InlineData("<div><DynamicComponent Component=\"@f\" Title=\"x\" /></div>", "set the component's properties in its factory")]
    [InlineData("<div><DynamicComponent Component=\"@f\"><p/></DynamicComponent></div>", "no child content")]
    [InlineData("<div><DynamicComponent Component=\"@f\" @ref=\"r\" /></div>", "not supported on <DynamicComponent>")]
    [InlineData("<DynamicComponent Component=\"@f\" />", "cannot be the only content")]
    public void Dynamic_errors(string template, string message)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.Contains(message, result.Diagnostic!.Message);
    }
}
