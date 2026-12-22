using System.Text.RegularExpressions;

namespace NetWasm.UI.Tests;

/// <summary>
/// The prerender host (build/prerender.mjs) stands in for dom.mjs's browser host while a page is prerendered, so it
/// must have every method that dom.mjs's exports call on the host: a missing one is a TypeError only when some
/// component happens to call it during a prerender.
/// </summary>
public class DomHostSurfaceTests
{
    [Fact]
    public void The_prerender_host_has_every_method_dom_mjs_calls_on_the_host()
    {
        var root = RepoRoot();
        var dom = File.ReadAllText(Path.Combine(root, "src", "NetWasm.UI.Browser", "dom.mjs"));
        var prerender = File.ReadAllText(Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "prerender.mjs"));

        // export function getText(id) { return host().getText(id); }
        var called = Regex.Matches(dom, @"^export function \w+\([^)]*\) \{ (?:return )?host\(\)\.(\w+)\(", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();
        Assert.Contains("getRect", called);   // the pattern still finds the delegating exports
        Assert.Contains("getText", called);

        // In the host object literal: "    getText: () => …," or "    applyBatch(bytes) {".
        var missing = called.Where(m => !Regex.IsMatch(prerender, @"^    (?:async )?" + m + @"(?:\s*:|\()", RegexOptions.Multiline)).ToList();
        Assert.Empty(missing);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NetWasm.UI.slnx not found above " + AppContext.BaseDirectory);
    }
}
