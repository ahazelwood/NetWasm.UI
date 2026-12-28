using NetWasmBench;

namespace NetWasm.UI.Tests;

/// <summary>
/// The "models" benchmark's edits (benchmarks/Shared/ModelCases.cs) against the fake DOM: each must leave the rows its
/// data says, in order, so the benchmarks time edits that render the right thing.
/// </summary>
public sealed class ModelCasesTests : RendererTest
{
    public static TheoryData<string> Names => new(ModelCases.Names);

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_case_renders_the_rows_its_data_holds(string name)
    {
        var app = new ModelsApp();
        App.Mount(app, "#app");
        const int n = 20;

        ModelCases.Prepare(app, name, n);
        ModelCases.Run(app, name, n);

        Assert.Equal(ModelCases.ExpectedCount(name, n), ModelCases.Count(app, name));
        var list = Dom.Query("ul", u => u.Attributes.TryGetValue("id", out var id) && id == ModelCases.Container(name))!;
        var shown = string.Concat(list.Children.Where(c => c.Kind == "element").Select(li => string.Concat(li.Descendants().Where(t => t.Kind == "text").Select(t => t.Text)) + "\n"));
        Assert.Equal(ModelCases.Expected(app, name), shown);
        if (name.StartsWith("edit", StringComparison.Ordinal))
        {
            Assert.Contains("edited\n", shown);
        }
    }
}
