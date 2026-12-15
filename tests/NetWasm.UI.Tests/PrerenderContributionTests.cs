using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NetWasm.UI.Tests;

/// <summary>
/// What a package's own JavaScript can do while a route prerenders: <c>globalThis.nwuiPrerender</c>. A stand-in app
/// module sends one render batch (an element, an anchor comment, a mount) the way the runtime does, then calls the hook;
/// <c>prerender.mjs --render</c> runs it in Node and the serialized page comes back in the result file.
/// </summary>
public class PrerenderContributionTests
{
    private const string App = """
        const w = [];
        const u8 = n => w.push(n);
        const i32 = n => { for (let i = 0; i < 4; i++) w.push((n >> (8 * i)) & 255); };
        const str = s => { const b = new TextEncoder().encode(s); i32(b.length); w.push(...b); };
        const element = (id, tag) => { u8(1); i32(id); str(tag); };
        const append = (parent, child) => { u8(9); i32(parent); i32(child); };

        export async function open() {
          return {
            async start() {
              const hook = globalThis.nwuiPrerender;
              // 1: an empty <div>; 2: a <section> holding an anchor comment (3) and <p>x</p> (4, with its text 5); both mounted
              element(1, "div"); element(2, "section"); u8(3); i32(3); append(2, 3);
              element(4, "p"); u8(2); i32(5); str("x"); append(4, 5); append(2, 4);
              element(6, "div"); for (const id of [1, 2, 6]) { u8(15); i32(id); str("#app"); }
              globalThis.__nwuiPrerenderHost.applyBatch(new Uint8Array(w));

              const parsed = hook.parse(globalThis.__html);
              globalThis.__results = {
                version: hook.version,
                options: hook.options,
                frozen: Object.isFrozen(hook) && Object.isFrozen(hook.options),
                unknown: hook.insert(99, parsed),
                intoElement: hook.insert(1, parsed),
                intoFilled: hook.insert(1, parsed),
                intoText: hook.insert(5, parsed),
                beforeAnchor: hook.insert(3, hook.parse("<i>a</i><!-- c -->b"), { before: true }),
                hostile: hook.insert(6, [
                  { type: "element", tag: "textarea", children: [{ type: "text", data: "</textarea><b>" }] },
                  { type: "comment", data: "--><script>1</script>" },
                  { type: "comment", data: "nwui:prerender" },
                  { type: "element", tag: "a b", children: [] },
                  { type: "element", tag: "style", children: [{ type: "text", data: "a{} </style><b>" }] },
                  { type: "element", tag: "style", children: [{ type: "text", data: "a { color: red }" }] },
                  { type: "element", tag: "p", attrs: [["on click", "x"], ["title", "a\" b=\"c"]], children: [{ type: "text", data: "<&>" }] },
                  { type: "comment", data: "nw" },
                  { type: "comment", data: "/nwui:hydrate" },
                  { type: "element", tag: "span", attrs: [["id", "nwui-state"], ["data-nwui-hydrate", ""], ["class", "k"]], children: [] },
                ]),
              };
            },
          };
        }
        """;

    [Fact]
    public void A_package_puts_content_into_the_nodes_the_app_created_and_the_page_stays_well_formed()
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-prerender-hook-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "app.mjs"),
                "globalThis.__html = " + JsonSerializer.Serialize("<h1 id=\"t\" class=\"a\">Title &amp; more</h1><script>alert(1)</script><ul><li>one</li><li>two</li></ul>")
                + ";\n" + App);
            File.WriteAllText(Path.Combine(dir, "run.mjs"), """
                import { spawnSync } from "node:child_process";
                import { readFileSync } from "node:fs";
                const [script, dir] = process.argv.slice(2);
                const result = dir + "/result.json";
                const r = spawnSync(process.execPath, [script, "--render", "--dir", dir, "--module", "app.mjs", "--export", "start",
                  "--path", "/", "--base", "", "--result", result, "--option", "a.b=1", "--option", "flag=x=y"], { encoding: "utf8" });
                if (r.status !== 0) { console.error(r.stderr, readFileSync(result, "utf8")); process.exit(1); }
                console.log(readFileSync(result, "utf8"));
                """);

            var script = Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "prerender.mjs");
            var output = Run("node", [Path.Combine(dir, "run.mjs"), script, dir]);
            var page = JsonDocument.Parse(output).RootElement.GetProperty("html").GetString()!;

            // The app's own nodes are there, and the contributions went where the package asked.
            Assert.Contains("<div><h1 id=\"t\" class=\"a\">Title &amp; more</h1><ul><li>one</li><li>two</li></ul></div>", page);
            // The script was dropped; nothing was pasted as a string.
            Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<section><i>a</i><!-- c -->b<!----><p>x", page);
            // Raw text is kept whole or not at all; comments that could end early are gone; bad names are gone.
            Assert.DoesNotContain("</textarea><b>", page);
            Assert.Contains("<textarea>&lt;/textarea&gt;&lt;b&gt;</textarea>", page);
            Assert.DoesNotContain("--><script", page);
            Assert.DoesNotContain("nwui:prerender", page);
            Assert.Contains("<style>a { color: red }</style>", page);
            Assert.DoesNotContain("a{} </style>", page);
            Assert.DoesNotContain("on click", page);
            Assert.Contains("<p title=\"a&quot; b=&quot;c\">&lt;&amp;&gt;</p>", page);
            // Hydration's own markers stay the app's: its text boundary, the hydrate block and the transfer state.
            Assert.DoesNotContain("<!--nw-->", page);
            Assert.DoesNotContain("nwui:hydrate", page);
            Assert.DoesNotContain("data-nwui-", page);
            Assert.DoesNotContain("nwui-state", page);
            Assert.Contains("<span class=\"k\"></span>", page);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static string Run(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + file);
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), "node did not finish");
        Assert.True(p.ExitCode == 0, error.Result + output);
        return output;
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

        throw new InvalidOperationException("repo root not found");
    }
}
