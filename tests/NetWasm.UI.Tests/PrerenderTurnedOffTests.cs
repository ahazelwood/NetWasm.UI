using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace NetWasm.UI.Tests;

/// <summary>
/// Prerendering and the preload links, turned off after a publish that had them, for the next publish to the same folder.
/// The targets and scripts are the real ones; the project copies its files by the SDK's rule (only when newer), and its app
/// is a small module, so nothing is compiled. A publish to an empty folder shows how the pages must be.
/// </summary>
public sealed class PrerenderTurnedOffTests : IDisposable
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>Shop</title></head><body><div id="app"></div>
        <script type="module" src="app.mjs"></script></body></html>
        """;

    // The app's own page, which explains the markup. No line of it is ours.
    private const string Help = "<html><head></head><body><pre>&lt;div data-nwui-prerender></pre></body></html>";

    private const string On = "-p:NetWasmUIPrerender=true;NetWasmUIHydrate=true;NetWasmUIPrerenderShell=404.html";

    private readonly string root = Directory.CreateTempSubdirectory("nwui off-").FullName;

    public PrerenderTurnedOffTests()
    {
        var build = Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build");
        Write("client/Shop.csproj", $"""
            <Project DefaultTargets="Publish">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetName>Shop</TargetName>
              </PropertyGroup>
              <ItemGroup>
                <NetWasmUIPrerenderRoute Include="/about;/docs/it's" />
                <Site Include="site/**" />
              </ItemGroup>
              <Target Name="CopySite" Inputs="@(Site)" Outputs="@(Site->'$(PublishDir)%(RecursiveDir)%(Filename)%(Extension)')">
                <Copy SourceFiles="@(Site)" DestinationFiles="@(Site->'$(PublishDir)%(RecursiveDir)%(Filename)%(Extension)')" />
              </Target>
              <Target Name="Publish" DependsOnTargets="CopySite" />
              <Import Project="{Path.Combine(build, "NetWasm.UI.Preload.targets")}" />
              <Import Project="{Path.Combine(build, "NetWasm.UI.Prerender.targets")}" />
            </Project>
            """);
        Write("client/site/index.html", Page);
        Write("client/site/help's 100%25.html", Help);
        Write("client/site/app.mjs", "import { open } from \"/browser/Shop.mjs\";\n(await open()).start();\n");
        Write("client/site/browser/deployment.json", "{}");
        Write("client/site/browser/Shop.wasm", "wasm");
        WriteApp("Old content");
        foreach (var file in Directory.GetFiles(Full("client/site"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        }
    }

    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_pages_are_as_in_an_empty_folder(bool versioned)
    {
        var versions = "-p:NetWasmUIVersionedFiles=" + (versioned ? "true" : "false");
        Publish("on", versions, On);
        Assert.Contains("Old content", Read("on/index.html"));
        Assert.Contains("Old content", Read("on/about.html"));
        Assert.Contains("nwui:preload", Read("on/404.html"));
        foreach (var page in new[] { "index.html", "about.html", "404.html" })
        {
            Compress("on/" + page, Read("on/" + page));
        }

        (string Name, string[] Options)[] cases =
        [
            ("no-prerender", []),
            ("no-preload", [On, "-p:NetWasmUIPreload=false"]),
            ("neither", ["-p:NetWasmUIPreload=false"]),
        ];
        foreach (var (name, options) in cases)
        {
            Copy("on", name);
            Publish(name, [versions, .. options]);
            Publish(name + "-new", [versions, .. options]);

            Assert.Equal(Read(name + "-new/index.html").TrimEnd(), Read(name + "/index.html").TrimEnd());
            Assert.Equal(Help, Read(name + "/help's 100%25.html"));
            foreach (var page in new[] { "index.html", "about.html", "404.html", "docs/it's.html" })
            {
                var html = Read(name + "/" + page);
                Assert.Equal(name == "no-preload" && page != "404.html", html.Contains("Old content", StringComparison.Ordinal));
                Assert.Equal(name == "no-prerender" && page == "index.html", html.Contains("nwui:preload", StringComparison.Ordinal));
                Assert.Equal(html.Contains("Old content", StringComparison.Ordinal), !html.Contains("<title>Shop</title>", StringComparison.Ordinal));
                // A host would send it in place of the page.
                Assert.False(File.Exists(Full(name + "/" + page + ".br")), name + " " + page);
                Assert.False(File.Exists(Full(name + "/" + page + ".gz")), name + " " + page);
            }

            Assert.Equal(name == "no-preload" && !versioned, File.Exists(Full(name + "/nwui.hydrate.js")));
        }

        // On again.
        Publish("neither", versions, On);
        Assert.Equal(Read("on/index.html"), Read("neither/index.html"));
        Assert.Equal(Read("on/about.html"), Read("neither/about.html"));
    }

    [Fact]
    public void A_page_the_author_changed_is_the_new_one_and_the_other_pages_lose_the_old_content()
    {
        Publish("site", On);
        var changed = Page.Replace("Shop", "Store", StringComparison.Ordinal);
        Write("client/site/index.html", changed);
        File.SetLastWriteTimeUtc(Full("client/site/index.html"), DateTime.UtcNow.AddMinutes(1));
        Publish("site", "-p:NetWasmUIPreload=false");

        Assert.Equal(changed, Read("site/index.html"));
        Assert.DoesNotContain("Old content", Read("site/about.html"));
        Assert.DoesNotContain("nwui:preload", Read("site/404.html"));
    }

    [Fact]
    public void Node_runs_only_when_there_is_something_to_remove()
    {
        // No such program, so running it fails the publish.
        const string NoNode = "-p:NetWasmUIPrerenderNode=no-such-node";
        Publish("site", NoNode);
        Publish("site", NoNode);
        Publish("plain", NoNode, "-p:NetWasmUIPreload=false");
        Publish("plain", NoNode, "-p:NetWasmUIPreload=false");
        Assert.Equal(Page, Read("plain/index.html"));
        Assert.NotEqual(0, Run("site", [NoNode, "-p:NetWasmUIPreload=false"]).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_page_the_app_names_for_the_preload_links_is_the_one_that_has_them(bool fullPath)
    {
        var start = Page.Replace("Shop", "Start", StringComparison.Ordinal);
        Write("client/site/start.html", start);
        File.SetLastWriteTimeUtc(Full("client/site/start.html"), DateTime.UtcNow.AddHours(-1));
        Publish("site", On);
        Assert.Contains("nwui:preload", Read("site/index.html"));
        Assert.Equal(start, Read("site/start.html"));

        var named = "-p:NetWasmUIPreloadHtml=" + (fullPath ? Full("site/start.html") : "../site/start.html");
        Publish("site", named);
        var html = Read("site/start.html");
        Assert.Equal(2, html.Split("<!-- nwui:preload -->").Length);
        Assert.Contains("href=\"/browser/Shop.mjs\"", html);
        Assert.Equal(Page, Read("site/index.html").TrimEnd());
        Assert.DoesNotContain("nwui:", Read("site/about.html"));
        Assert.DoesNotContain("nwui:", Read("site/404.html"));

        // Nothing to remove, so no Node: no such program.
        Publish("site", named, "-p:NetWasmUIPrerenderNode=no-such-node");
        Assert.Equal(html, Read("site/start.html"));

        Publish("site", named, "-p:NetWasmUIPreload=false");
        Assert.Equal(start, Read("site/start.html").TrimEnd());
        Assert.Equal(Page, Read("site/index.html").TrimEnd());
    }

    [Fact]
    public void A_folder_that_was_rolled_back_is_left_as_it_is()
    {
        Publish("one", On, "-p:NetWasmUIVersionedFiles=true");
        WriteApp("New content");
        Publish("two", On, "-p:NetWasmUIVersionedFiles=true", "-p:NetWasmUIPreviousPublish=../one");
        var one = Read("one/nwui.version.txt")[..16];
        Publish("two", "-t:NetWasmUIRollback", "-p:NetWasmUIRollbackTo=" + one);
        var page = Read("two/index.html");
        Assert.Contains("Old content", page);

        var (code, output) = Run("two", ["-p:NetWasmUIVersionedFiles=true"]);
        Assert.NotEqual(0, code);
        Assert.Contains("was rolled back", output);
        Assert.Equal(page, Read("two/index.html"));
    }

    private void WriteApp(string text)
    {
        // As the renderer sends it (see Op.cs): create <p> as node 1, set its text, mount it in #app.
        using var batch = new MemoryStream();
        using var ops = new BinaryWriter(batch);
        void String(string value)
        {
            ops.Write(value.Length);
            ops.Write(Encoding.ASCII.GetBytes(value));
        }

        ops.Write((byte)1); ops.Write(1); String("p");
        ops.Write((byte)7); ops.Write(1); String("textContent"); String(text);
        ops.Write((byte)15); ops.Write(1); String("#app");
        Write("client/site/browser/Shop.mjs", $$"""
            export async function open() {
              return { start() { globalThis.__nwuiPrerenderHost.applyBatch(new Uint8Array(Buffer.from("{{Convert.ToBase64String(batch.ToArray())}}", "base64")));
                globalThis.document.title = "Route"; } };
            }
            """);
    }

    private void Publish(string folder, params string[] options)
    {
        var (code, output) = Run(folder, options);
        Assert.True(code == 0, output);
        Assert.DoesNotContain("warning", output);
    }

    private (int Code, string Output) Run(string folder, string[] options)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var a in new[] { "msbuild", Full("client/Shop.csproj"), "-nologo", $"-p:PublishDir=../{folder}/" }.Concat(options))
        {
            psi.ArgumentList.Add(a);
        }

        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }

    private string Full(string path) => Path.GetFullPath(Path.Combine(root, path));

    private string Read(string path) => File.ReadAllText(Full(path));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), text);
    }

    private void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(Full(from), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(Full(to), Path.GetRelativePath(Full(from), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private void Compress(string path, string text)
    {
        using (var brotli = new BrotliStream(File.Create(Full(path + ".br")), CompressionLevel.Fastest))
        {
            brotli.Write(Encoding.UTF8.GetBytes(text));
        }

        using var gzip = new GZipStream(File.Create(Full(path + ".gz")), CompressionLevel.Fastest);
        gzip.Write(Encoding.UTF8.GetBytes(text));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
        {
            dir = dir.Parent!;
        }

        return dir.FullName;
    }
}
