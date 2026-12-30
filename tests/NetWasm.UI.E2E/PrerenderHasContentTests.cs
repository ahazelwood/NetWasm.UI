using System.Diagnostics;
using System.Text.Json;

namespace NetWasm.UI.E2E;

/// <summary>
/// Publish-time prerendering runs the app against the in-memory host of build/prerender.mjs, and slot fallback content
/// asks that host <c>hasContent</c> after the build. It must answer the shared cases as dom.mjs and FakeDomHost do (and
/// exist at all: without it, prerendering a page with a passed slot that has fallback content throws).
/// </summary>
public sealed class PrerenderHasContentTests
{
    [Fact]
    public void The_prerender_host_answers_the_shared_has_content_cases_as_dom_mjs_does()
    {
        var root = AppServerFixture.FindRepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "prerender.mjs"));
        // The script runs a route when imported; keep its functions only and export the host.
        var entry = source.IndexOf("const args = parseArgs(process.argv", StringComparison.Ordinal);
        Assert.True(entry > 0, "prerender.mjs entry point not found");

        var dir = Directory.CreateTempSubdirectory("nwui-prerender-").FullName;
        try
        {
            File.Copy(Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "pages.mjs"), Path.Combine(dir, "pages.mjs"));   // which it imports
            File.WriteAllText(Path.Combine(dir, "host.mjs"), source[..entry] + "\nexport { createPrerenderHost };\n");
            File.WriteAllText(
                Path.Combine(dir, "cases.json"),
                JsonSerializer.Serialize(NetWasm.UI.Tests.HasContentCases.All.Select(c => new { c.Name, Ops = c.Ops.Select(b => (int)b), c.Start, c.End })));
            File.WriteAllText(Path.Combine(dir, "run.mjs"), """
                import { readFileSync } from "node:fs";
                import { createPrerenderHost } from "./host.mjs";
                const cases = JSON.parse(readFileSync(new URL("./cases.json", import.meta.url), "utf8"));
                const out = {};
                for (const c of cases) {
                  const dom = createPrerenderHost({ path: "/", base: "" });
                  dom.host.applyBatch(new Uint8Array(c.Ops));
                  out[c.Name] = dom.host.hasContent(c.Start, c.End);
                }
                console.log(JSON.stringify(out));
                """);

            var psi = new ProcessStartInfo("node", "run.mjs")
            {
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var node = Process.Start(psi)!;
            var stdout = node.StandardOutput.ReadToEnd();
            var stderr = node.StandardError.ReadToEnd();
            node.WaitForExit();
            Assert.True(node.ExitCode == 0, stderr);

            var answers = JsonSerializer.Deserialize<Dictionary<string, bool>>(stdout)!;
            var wrong = NetWasm.UI.Tests.HasContentCases.All.Where(c => answers[c.Name] != c.Expected).Select(c => c.Name).ToList();
            Assert.Empty(wrong);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
