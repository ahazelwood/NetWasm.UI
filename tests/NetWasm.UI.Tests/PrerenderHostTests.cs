using System.Diagnostics;
using System.Text.Json;
using NetWasm.UI.Dom;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Publish-time prerendering applies the app's batches to the in-memory host of build/prerender.mjs. It does nothing
/// with listeners but must skip their ops whole, or the rest of the batch is read from the wrong place. The batches here
/// come from the real renderer, so they carry what an app sends: the primitives always send a key list
/// (ListenerFlags.PreventDefaultKeys).
/// </summary>
public sealed class PrerenderHostTests : IDisposable
{
    private readonly FakeDomHost dom = new();
    private readonly RecordingHost host;

    public PrerenderHostTests()
    {
        Scheduler.Reset();
        Renderer.Reset();
        host = new RecordingHost(dom);
        Renderer.Initialize(host);
    }

    public void Dispose()
    {
        Renderer.Reset();
        Scheduler.Reset();
    }

    [Fact]
    public void A_page_with_key_lists_prerenders_whole()
    {
        // Element listeners (13: the tabs and the grid), template row listeners (26: KeyNav's rows) and a document
        // listener (22) with key lists, each followed by more content.
        App.Mount(new Lambda(() =>
        {
            var box = Div(Attr("id", "box"));
            OnDocument("keydown", _ => { }, ListenerFlags.PreventDefaultKeys, box, "Ctrl+K Meta+K");
            return Div(
                new Tabs
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        new TabList { ChildContent = new Slot(() => new Content[]
                        {
                            new Tab { Value = "a", ChildContent = new Slot(() => Text("A")) },
                            new Tab { Value = "b", ChildContent = new Slot(() => Text("B")) },
                        }) },
                        new TabPanel { Value = "a", ChildContent = new Slot(() => Text("Panel A")) },
                        new TabPanel { Value = "b", ChildContent = new Slot(() => Text("Panel B")) },
                    }),
                },
                new KeyNav(),
                box,
                Span(Attr("id", "after"), Text("end")));
        }), "#app");

        Assert.NotEmpty(dom.ListenerKeys);
        Assert.NotEmpty(dom.TemplateListenerKeys);

        var html = Prerender(host.Batches);

        Assert.Equal(2, Count(html, "role=\"tab\""));
        Assert.Equal(2, Count(html, "role=\"tabpanel\""));
        Assert.Contains("Panel A", html);
        Assert.Contains("<li tabindex=\"-1\">a</li><li tabindex=\"-1\">b</li>", html);
        Assert.Contains("<div id=\"box\"></div><span id=\"after\">end</span>", html);
    }

    private static int Count(string s, string part)
    {
        var count = 0;
        for (var at = s.IndexOf(part, StringComparison.Ordinal); at >= 0; at = s.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // Applies the batches to prerender.mjs's host under node and returns the mounted markup as the page would get it.
    private static string Prerender(IReadOnlyList<byte[]> batches)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build", "prerender.mjs"));
        // The script renders a route when imported; keep its functions only and export the host and serializer.
        var entry = source.IndexOf("const args = parseArgs(process.argv", StringComparison.Ordinal);
        Assert.True(entry > 0, "prerender.mjs entry point not found");

        var dir = Directory.CreateTempSubdirectory("nwui-prerender-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "host.mjs"), source[..entry] + "\nexport { createPrerenderHost, serialize };\n");
            File.Copy(Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build", "pages.mjs"), Path.Combine(dir, "pages.mjs"));
            File.WriteAllText(Path.Combine(dir, "batches.json"), JsonSerializer.Serialize(batches.Select(Convert.ToBase64String)));
            File.WriteAllText(Path.Combine(dir, "run.mjs"), """
                import { readFileSync } from "node:fs";
                import { createPrerenderHost, serialize } from "./host.mjs";
                const batches = JSON.parse(readFileSync(new URL("./batches.json", import.meta.url), "utf8"));
                const dom = createPrerenderHost({ path: "/", base: "" });
                try {
                  for (const b of batches) dom.host.applyBatch(new Uint8Array(Buffer.from(b, "base64")));
                  console.log(JSON.stringify({ html: dom.mount.nodes.map(n => serialize(n)).join("") }));
                } catch (e) {
                  console.log(JSON.stringify({ error: String(e?.stack ?? e) }));
                }
                """);

            var psi = new ProcessStartInfo("node", "run.mjs")
            {
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var node = Process.Start(psi)!;
            var stdout = node.StandardOutput.ReadToEndAsync();
            var stderr = node.StandardError.ReadToEndAsync();
            // Bounded: a hung node fails this test instead of the run.
            if (!node.WaitForExit(TimeSpan.FromMinutes(1)))
            {
                node.Kill(entireProcessTree: true);
                Assert.Fail("node did not finish within a minute");
            }

            Assert.True(node.ExitCode == 0, stderr.Result);
            var result = JsonSerializer.Deserialize<Result>(stdout.Result, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            Assert.True(result.Error is null, result.Error);
            return result.Html!;
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed record Result(string? Html, string? Error);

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

    // Keeps a copy of every batch, and lets FakeDomHost apply and answer as usual.
    private sealed class RecordingHost(FakeDomHost inner) : IDomHost, IDomQueries, IDomContentQueries
    {
        public List<byte[]> Batches { get; } = new();

        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
            Batches.Add(ops.ToArray());
            inner.ApplyBatch(ops);
        }

        public Rect GetRect(int id) => inner.GetRect(id);

        public int ActiveElementId() => inner.ActiveElementId();

        public bool Contains(int parentId, int childId) => inner.Contains(parentId, childId);

        public Rect Viewport() => inner.Viewport();

        public void HasContent(ReadOnlySpan<int> anchors, Span<bool> results) => inner.HasContent(anchors, results);
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }
}
