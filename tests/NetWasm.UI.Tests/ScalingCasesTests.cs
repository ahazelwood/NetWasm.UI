using NetWasm.UI.Server;
using NetWasmBench;

namespace NetWasm.UI.Tests;

/// <summary>
/// The "scaling" benchmark's cases (benchmarks/Shared/ScalingCases.cs) against the fake DOM: each must leave what it
/// should, so the benchmarks time work that does the right thing.
/// </summary>
public sealed class ScalingCasesTests : RendererTest
{
    private sealed class Root : Component
    {
        protected override Node Build() => ScalingCases.View();
    }

    [Fact]
    public void Every_case_runs_and_leaves_what_it_should()
    {
        App.Mount(new Root(), "#app");
        var empty = Dom.Html;
        var lines = new List<string>();

        ScalingCases.Run("", 3, [20, 200], [10, 100], line =>
        {
            lines.Add(line);
            CheckPage(line);
        });

        Assert.All(lines, line => Assert.DoesNotContain("WRONG", line));
        foreach (var kind in new[] { "subscribers", "channel", "list", "memory", "menu" })
        {
            Assert.Contains(lines, line => line.Contains("\t" + kind + ":", StringComparison.Ordinal));
        }

        Assert.Equal(empty, Dom.Html);   // nothing is left on the page for the next case
    }

    // The benchmark looks at its data; that the page shows it is checked here, before the next case changes it.
    private void CheckPage(string line)
    {
        var (n, name) = (int.Parse(line.Split('\t')[0]), line.Split('\t')[1]);
        string[] Texts(string tag, Func<FakeDomHost.FakeNode, bool> which) => Dom.QueryAll(tag, which)
            .Select(e => string.Concat(e.Descendants().Where(t => t.Kind == "text").Select(t => t.Text))).ToArray();
        if (name.StartsWith("list:", StringComparison.Ordinal))
        {
            Assert.Equal(ScalingCases.ListTitles(), Texts("li", _ => true));
        }

        var options = Dom.QueryAll("div", e => e.Attributes.TryGetValue("role", out var role) && role is ("option" or "menuitem"));
        if (name.StartsWith("menu: close", StringComparison.Ordinal))
        {
            Assert.Empty(options);
        }
        else if (name == "menu: replace the items")
        {
            Assert.Equal(Enumerable.Range(n, n).Select(i => "item " + i), options.Select(o => string.Concat(o.Descendants().Where(t => t.Kind == "text").Select(t => t.Text))));
        }
        else if (name == "menu: type a word that 1 in 7 match")
        {
            Assert.Equal((n + 6) / 7, options.Count(o => !o.Attributes.ContainsKey("hidden")));
        }
    }

    [Fact]
    public void A_filter_runs_only_the_cases_whose_name_has_it()
    {
        App.Mount(new Root(), "#app");
        var lines = new List<string>();

        ScalingCases.Run("list: sort", 3, [20], [10], lines.Add);

        Assert.StartsWith("20\tlist: sort\t", Assert.Single(lines));
    }

    [Fact]
    public async Task The_page_the_browser_hydrates_has_its_rows()
    {
        var result = await ServerRenderer.RenderAsync(() => new ScalingApp(), new ServerRenderOptions { Path = "/rows/30", BasePath = "/" });

        Assert.Contains("<h1>30 rows</h1>", result.Html);
        Assert.Equal(31, result.Html.Split("<li").Length);
    }
}
