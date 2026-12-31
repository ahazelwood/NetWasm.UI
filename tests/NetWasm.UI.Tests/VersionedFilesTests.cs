using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Builder;

namespace NetWasm.UI.Tests;

/// <summary>
/// Versioned files (NetWasmUIVersionedFiles): build/versions.mjs and its targets on the files a small published app has.
/// </summary>
public sealed class VersionedFilesTests : IDisposable
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>Shop</title>
        <!-- <link rel="stylesheet" href="old.css"> -->
        <link rel="stylesheet" href="app.css?x=1">
        <link rel="canonical" href="/about">
        <link rel="icon" href="/icon.svg">
        <script src="https://example.com/lib.js"></script>
        </head><body><div id="app"></div>
        <a href="/private/plan.pdf">Plan</a>
        <script type="module" src="app.mjs"></script></body></html>
        """;

    private readonly string root = Directory.CreateTempSubdirectory("nwui versions-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    private void App(string dir, string wasm = "one", string page = Page)
    {
        Write(dir + "/index.html", page);
        Write(dir + "/app.mjs", "import { open } from \"/browser/Shop.mjs\";\nimport './part.js';\nawait open();\n");
        Write(dir + "/part.js", "export const u = new URL('./shape.svg', import.meta.url);\n");
        Write(dir + "/shape.svg", "<svg/>");
        Write(dir + "/icon.svg", "<svg id='i'/>");
        Write(dir + "/app.css", "@import \"/base.css\"; a { background: url(img/back.png) } b { background: url(data:x) }");
        Write(dir + "/app.css.br", "compressed");
        Write(dir + "/base.css", "p {}");
        Write(dir + "/img/back.png", "png");
        Write(dir + "/private/plan.pdf", "secret");
        Write(dir + "/browser/Shop.mjs", "import './netwasm.page.mjs';");
        Write(dir + "/browser/Shop.wasm", wasm);
        Write(dir + "/browser/deployment.json", "{}");
    }

    private string Publish(string dir, params string[] more)
    {
        var (code, output) = Versions(["--dir", Full(dir), .. more]);
        Assert.True(code == 0, output);
        return Lines(dir)[0].Split(' ')[0];
    }

    private void Off(string dir)
    {
        var (code, output) = Versions(["--dir", Full(dir), "--off"]);
        Assert.True(code == 0, output);
    }

    private void Fails(string message, params string[] args)
    {
        var (code, output) = Versions(args);
        Assert.NotEqual(0, code);
        Assert.Contains("NetWasm.UI versions error: ", output);
        Assert.Contains(message, output);
    }

    [Fact]
    public void Files_the_page_loads_move_to_the_version_and_the_rest_stays()
    {
        App("site");
        var v = Publish("site");

        Assert.Matches("^[0-9a-f]{16}$", v);
        Assert.False(Directory.Exists(Full("site/browser")));
        foreach (var file in new[] { "browser/Shop.wasm", "app.mjs", "part.js", "shape.svg", "icon.svg", "app.css", "base.css", "img/back.png" })
        {
            Assert.True(File.Exists(Full($"site/v/{v}/{file}")), file);
        }

        // Its path protects this one: it has no second address. The page's own files keep theirs.
        Assert.False(Directory.Exists(Full($"site/v/{v}/private")));
        Assert.False(File.Exists(Full($"site/v/{v}/index.html")));
        Assert.True(File.Exists(Full("site/icon.svg")));

        var page = Read("site/index.html");
        Assert.Contains($"<link rel=\"stylesheet\" href=\"v/{v}/app.css?x=1\">", page);
        Assert.Contains($"<link rel=\"icon\" href=\"/v/{v}/icon.svg\">", page);
        Assert.Contains($"<script type=\"module\" src=\"v/{v}/app.mjs\"></script>", page);
        Assert.Contains("<!-- <link rel=\"stylesheet\" href=\"old.css\"> -->", page);
        Assert.Contains("<link rel=\"canonical\" href=\"/about\">", page);
        Assert.Contains("<script src=\"https://example.com/lib.js\"></script>", page);
        Assert.Contains($"<!--nwui:recover--><script src=\"nwui.recover.js\" data-version=\"{v}\"></script><!--/nwui:recover--><script type=\"module\"", page);
        Assert.True(File.Exists(Full("site/nwui.recover.js")));

        Assert.Contains("from \"./browser/Shop.mjs\"", Read($"site/v/{v}/app.mjs"));
        Assert.Contains($"from \"/v/{v}/browser/Shop.mjs\"", Read("site/app.mjs"));
        Assert.Contains("import './part.js'", Read("site/app.mjs"));
        Assert.Contains("@import \"./base.css\"; a { background: url(img/back.png) } b { background: url(data:x) }", Read($"site/v/{v}/app.css"));
        // Compressed from the file as it was, and the version's copy differs from it.
        Assert.False(File.Exists(Full($"site/v/{v}/app.css.br")));
        Assert.True(File.Exists(Full("site/app.css.br")));
    }

    [Fact]
    public void The_same_app_gives_the_same_version_also_when_published_again_over_the_last_one()
    {
        App("a");
        App("b");
        var v = Publish("a");
        Assert.Equal(v, Publish("b"));
        var page = Read("a/index.html");

        // What an incremental publish does: browser/ is written again, and the rewritten files are newer, so they stay.
        Directory.CreateDirectory(Full("a/browser"));
        foreach (var file in Directory.GetFiles(Full($"a/v/{v}/browser")))
        {
            File.Copy(file, Path.Combine(Full("a/browser"), Path.GetFileName(file)));
        }

        Assert.Equal(v, Publish("a"));
        Assert.Equal(page, Read("a/index.html"));

        App("c", wasm: "two");
        App("d", page: Page.Replace("Shop", "Store"));
        Assert.Equal(3, new[] { v, Publish("c"), Publish("d") }.Distinct().Count());
    }

    [Fact]
    public void Turned_off_again_the_same_folder_has_the_app_as_without_versions()
    {
        const string Help = "<html><head><link rel=\"stylesheet\" href=\"../app.css\"></head><body><script type=\"module\">import { open } from \"../browser/Shop.mjs\"; open();</script></body></html>";
        App("site");
        Write("site/help/index.html", Help);
        var (app, v) = (Read("site/app.mjs"), Publish("site", "--hydrate", "--name", "2.4.1"));
        Assert.NotEqual(app, Read("site/app.mjs"));
        Assert.Contains("nwui.recover.js", Read("site/index.html"));

        // What the publish does before this: the app is written again, and so are files that aren't there. The page has what the
        // last publish put in it.
        Write("site/browser/Shop.mjs", "import './netwasm.page.mjs';");
        Write("site/browser/deployment.json", "{}");
        Compress("site/app.mjs.br", app);
        Compress("site/part.js.br", "compressed from the last version's");
        Write("site/index.html", Read("site/index.html").Replace("<div id=\"app\">", "<div id=\"app\" data-nwui-prerender><!--nwui:prerender--><p>Hi</p><!--/nwui:prerender-->")
            .Replace("</head>", $"  <!-- nwui:preload -->\n<link rel=\"modulepreload\" href=\"/v/{v}/browser/old.mjs\" />\n<!-- /nwui:preload -->\n</head>")
            .Replace("</body>", $"<!--nwui:hydrate--><script src=\"v/{v}/nwui.hydrate.js\"></script><!--/nwui:hydrate--></body>"));
        Off("site");

        Assert.Equal(Page, Read("site/index.html"));
        Assert.Equal(Help, Read("site/help/index.html"));
        Assert.Equal(app, Read("site/app.mjs"));
        Assert.True(File.Exists(Full("site/app.mjs.br")));
        Assert.False(Directory.Exists(Full("site/v")));
        Assert.False(File.Exists(Full("site/nwui.version.txt")));
        Assert.False(File.Exists(Full("site/nwui.recover.js")));

        // And on again: the version is that of a new folder with the same files.
        App("new");
        Write("new/help/index.html", Help);
        App("site");
        Assert.Equal(Publish("new"), Publish("site"));
        Assert.Equal(Read("new/app.mjs"), Read("site/app.mjs"));
    }

    [Fact]
    public void Turning_it_off_also_removes_the_kept_versions_but_not_the_page_for_missing_files()
    {
        App("one");
        var v1 = Publish("one");
        App("two", wasm: "two");
        Write("two/v/404.html", "missing");
        var v2 = Publish("two", "--previous", Full("one"), "--name", "2.0");
        Assert.True(Directory.Exists(Full($"two/v/{v1}")));

        App("two", wasm: "three");
        Off("two");
        Assert.False(Directory.Exists(Full($"two/v/{v1}")));
        Assert.False(Directory.Exists(Full($"two/v/{v2}")));
        Assert.Equal("missing", Read("two/v/404.html"));
    }

    [Fact]
    public void Turning_it_off_removes_only_what_the_last_publish_made()
    {
        App("site");
        var v = Publish("site");
        Fails("no app in", "--dir", Full("site"), "--off");
        Assert.True(Directory.Exists(Full($"site/v/{v}")));

        App("site");
        Write("site/v/mine.txt", "x");
        Write("site/v/0123456789abcdef/mine.txt", "x");
        Off("site");
        Assert.False(Directory.Exists(Full($"site/v/{v}")));
        Assert.True(File.Exists(Full("site/v/mine.txt")));
        Assert.True(File.Exists(Full("site/v/0123456789abcdef/mine.txt")));
    }

    [Fact]
    public void A_compressed_copy_of_an_earlier_publish_is_not_used()
    {
        App("site");
        Compress("site/browser/Shop.wasm.br", "an earlier one");
        Compress("site/icon.svg.br", Read("site/icon.svg"));
        Write("site/shape.svg.br", "not compressed");
        var v = Publish("site");
        Assert.False(File.Exists(Full($"site/v/{v}/browser/Shop.wasm.br")));
        Assert.True(File.Exists(Full($"site/v/{v}/icon.svg.br")));
        Assert.False(File.Exists(Full($"site/v/{v}/shape.svg.br")));

        // Compressed after publishing, so of the script that names the version.
        Compress("site/app.mjs.br", Read("site/app.mjs"));
        Directory.Move(Full($"site/v/{v}/browser"), Full("site/browser"));
        Off("site");
        Assert.False(File.Exists(Full("site/app.mjs.br")));
    }

    [Fact]
    public void A_compressed_copy_of_the_source_does_not_stay_beside_a_script_that_names_the_version()
    {
        App("site");
        Write("site/app.mjs.br", "compressed source");
        var v = Publish("site");
        Assert.False(File.Exists(Full("site/app.mjs.br")));

        // The next publish of the same app: the copy was missing, so it is there again.
        Directory.Move(Full($"site/v/{v}/browser"), Full("site/browser"));
        Write("site/app.mjs.br", "compressed source");
        Assert.Equal(v, Publish("site"));
        Assert.False(File.Exists(Full("site/app.mjs.br")));
    }

    [Theory]
    [InlineData("/shop/", "/browser/Shop.mjs", false)]
    [InlineData("/shop/", "/shop/browser/Shop.mjs", true)]
    [InlineData("/shop/", "./browser/Shop.mjs", true)]
    public void A_site_below_the_root_is_followed_from_its_base(string basePath, string import, bool found)
    {
        App("site", page: Page.Replace("<title>", $"<base href=\"{basePath}\"><title>").Replace("\"/icon.svg\"", "\"/shop/icon.svg\""));
        Write("site/app.mjs", $"import \"{import}\";");
        var v = Publish("site");

        Assert.Contains($"href=\"/shop/v/{v}/icon.svg\"", Read("site/index.html"));
        Assert.Contains($"src=\"v/{v}/app.mjs\"", Read("site/index.html"));
        Assert.Equal(found, Read("site/app.mjs").Contains($"v/{v}/browser/Shop.mjs", StringComparison.Ordinal));
    }

    [Fact]
    public void A_page_in_a_folder_and_an_inline_module_get_the_right_URLs()
    {
        App("site");
        Write("site/help/index.html", "<html><head><link rel=stylesheet href=../app.css></head><body><script type=\"module\">import { open } from \"../browser/Shop.mjs\"; open();</script></body></html>");
        var v = Publish("site");

        var page = Read("site/help/index.html");
        Assert.Contains($"href=\"../v/{v}/app.css\"", page);
        Assert.Contains($"from \"../v/{v}/browser/Shop.mjs\"", page);
        Assert.Contains("<script src=\"../nwui.recover.js\"", page);
    }

    [Fact]
    public void What_a_script_finds_as_it_runs_needs_an_item_and_a_warning_says_so()
    {
        App("site");
        Write("site/part.js", "export const load = name => import(`./lang/${name}.js`);\nexport const wasm = \"/browser/Shop.wasm\";\n");
        Write("site/lang/da.js", "export default 1;");
        var (code, output) = Versions(["--dir", Full("site")]);
        Assert.True(code == 0, output);
        Assert.Contains("NetWasm.UI versions warning: part.js loads a file whose name is only known when it runs", output);
        Assert.Contains("NetWasm.UI versions warning: part.js has a URL below browser/", output);

        App("again");
        Write("again/lang/da.js", "export default 1;");
        var v = Publish("again", "--include", "lang");
        Assert.True(File.Exists(Full($"again/v/{v}/lang/da.js")));
        App("wrong");
        Fails("names no file or folder", "--dir", Full("wrong"), "--include", "../wrong");
    }

    [Fact]
    public void The_recovery_script_can_be_left_out()
    {
        App("site");
        Publish("site", "--no-recover");
        Assert.DoesNotContain("recover", Read("site/index.html"));
        Assert.False(File.Exists(Full("site/nwui.recover.js")));
    }

    [Theory]
    [InlineData("2.4.1", "2.4.1")]
    [InlineData("2026-03-01_ab12cd3+main", "2026-03-01_ab12cd3+main")]
    [InlineData("1.4.*", "1.4.9556.21600")]      // days since 2000-01-01, and 12:00:00 in steps of two seconds
    [InlineData("1.4.7.*", "1.4.7.21600")]
    public void A_name_is_in_the_page_and_does_not_change_the_version(string name, string shown)
    {
        App("plain");
        App("named");
        Write("named/about.html", Page);
        var v = Publish("plain");
        Assert.Equal(v, Publish("named", "--name", name, "--today", "2026-03-01T12:00:00Z"));
        Assert.Contains($"<meta name=\"nwui-version\" content=\"{shown}\"></head>", Read("named/index.html"));
        Assert.Contains($"content=\"{shown}\"", Read("named/about.html"));
        Assert.DoesNotContain("nwui-version", Read("plain/index.html"));
    }

    [Theory]
    [InlineData("1.*")]
    [InlineData("1.*.3")]
    [InlineData("1.2.3.4.*")]
    [InlineData("2 \"><script>")]
    public void Any_other_name_is_an_error(string name)
    {
        App("site");
        Fails("NetWasmUIVersionName is '", "--dir", Full("site"), "--name", name);
        Assert.Equal(Page, Read("site/index.html"));
    }

    [Fact]
    public void A_page_without_a_head_works_without_the_name_and_a_warning_says_so()
    {
        App("site", page: "<div id=app></div><script type=module src=app.mjs></script>");
        var (code, output) = Versions(["--dir", Full("site"), "--name", "2.4.1"]);
        Assert.True(code == 0, output);
        Assert.Contains("NetWasm.UI versions warning: a page has no </head>", output);
        Assert.DoesNotContain("nwui-version", Read("site/index.html"));
        Assert.Contains($"src=\"v/{Lines("site")[0].Split(' ')[0]}/app.mjs\"", Read("site/index.html"));
    }

    [Fact]
    public void A_page_for_missing_files_may_be_in_v()
    {
        const string Missing = "<script src=\"/app.mjs\"></script>";
        App("plain");
        App("one");
        Write("one/v/404.html", Missing);
        var one = Publish("one");
        Assert.Equal(Publish("plain"), one);        // no part of the version
        foreach (var file in Directory.GetFiles(Full("plain"), "*", SearchOption.AllDirectories))
        {
            Assert.Equal(File.ReadAllText(file), Read("one/" + Path.GetRelativePath(Full("plain"), file)));
        }

        Assert.Equal(Files("plain").Length + 1, Files("one").Length);

        App("two", wasm: "two");
        Write("two/v/404.html", Missing);
        var two = Publish("two", "--previous", Full("one"));
        Assert.StartsWith(one, Assert.Single(Lines("two")[1..]));
        Assert.Equal(Missing, Read("two/v/404.html"));

        var (code, output) = Versions(["--dir", Full("two"), "--rollback", one]);
        Assert.True(code == 0, output);
        Assert.Equal(Missing, Read("two/v/404.html"));
        Assert.False(Directory.Exists(Full("two/v/" + two)));

        // Again to the same place.
        App("one", wasm: "three");
        Assert.NotEqual(one, Publish("one"));
        Assert.Equal(Missing, Read("one/v/404.html"));
        Assert.False(Directory.Exists(Full("one/v/" + one)));
    }

    [Fact]
    public void A_folder_v_of_the_app_or_no_app_is_an_error_that_changes_nothing()
    {
        App("site");
        Write("site/v/mine.txt", "x");
        Fails("a folder 'v' of its own", "--dir", Full("site"));
        Assert.Equal(Page, Read("site/index.html"));
        Assert.True(Directory.Exists(Full("site/browser")));

        App("sealed", page: Page.Replace("src=\"app.mjs\"", "src=\"app.mjs\" integrity=\"sha256-x\""));
        Fails("has an integrity attribute", "--dir", Full("sealed"));
        Assert.True(Directory.Exists(Full("sealed/browser")));

        Write("folder/browser/deployment.json", "{}");
        Write("folder/v/404.html/x.txt", "x");
        Fails("a folder 'v' of its own", "--dir", Full("folder"));

        Write("empty/index.html", Page);
        Fails("no app in", "--dir", Full("empty"));
    }

    [Fact]
    public void Older_versions_stay_until_their_time_or_the_most_is_reached()
    {
        var versions = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            App("p" + i, wasm: "wasm " + i);
            string[] previous = i == 0 ? [] : ["--previous", Full("p" + (i - 1)), "--today", $"2026-03-0{i}", "--keep-days", "14", "--keep-max", "3"];
            versions.Add(Publish("p" + i, previous));
        }

        // The time counts from when a version was replaced, not from the last publish.
        Assert.Equal([versions[4], versions[3] + " 2026-03-18", versions[2] + " 2026-03-17", versions[1] + " 2026-03-16"], Lines("p4"));
        Assert.Equal("wasm 1", Read($"p4/v/{versions[1]}/browser/Shop.wasm"));
        Assert.False(Directory.Exists(Full("p4/v/" + versions[0])));

        App("later", wasm: "later");
        Publish("later", "--previous", Full("p4"), "--today", "2026-03-17");
        Assert.Equal([versions[4] + " 2026-03-31", versions[3] + " 2026-03-18"], Lines("later")[1..]);

        App("none", wasm: "none");
        Publish("none", "--previous", Full("p4"), "--keep-days", "0", "--today", "2026-03-06");
        Assert.Single(Lines("none"));

        // Nothing changed: the current version isn't also an older one.
        App("same", wasm: "wasm 4");
        Assert.Equal(versions[4], Publish("same", "--previous", Full("p4"), "--today", "2026-03-06"));
        Assert.DoesNotContain(Lines("same")[1..], l => l.StartsWith(versions[4], StringComparison.Ordinal));
    }

    [Fact]
    public void The_previous_publish_is_another_folder_and_may_have_no_version()
    {
        App("site");
        Fails("two separate folders", "--dir", Full("site"), "--previous", Full("site"));
        Fails("two separate folders", "--dir", Full("site"), "--previous", root);
        Fails("not a whole number", "--dir", Full("site"), "--previous", Full("missing"), "--keep-days", "soon");
        Assert.Equal(Page, Read("site/index.html"));

        // Only a folder that isn't there is worth a warning: its path may be wrong.
        Directory.CreateDirectory(Full("empty"));
        var (code, output) = Versions(["--dir", Full("site"), "--previous", Full("empty")]);
        Assert.True(code == 0, output);
        Assert.DoesNotContain("warning", output);
        Assert.Single(Lines("site"));

        App("first");
        (code, output) = Versions(["--dir", Full("first"), "--previous", Full("missing")]);
        Assert.True(code == 0, output);
        Assert.Contains($"NetWasm.UI versions warning: the folder of the last publish, '{Full("missing")}', doesn't exist", output);
        Assert.Single(Lines("first"));
    }

    [Fact]
    public void Ten_older_versions_stay_by_default()
    {
        var versions = new List<string>();
        for (var i = 0; i < 12; i++)
        {
            App("d" + i, wasm: "wasm " + i);
            string[] previous = i == 0 ? [] : ["--previous", Full("d" + (i - 1)), "--today", "2026-03-01"];
            versions.Add(Publish("d" + i, previous));
        }

        Assert.Equal(versions[1..11].AsEnumerable().Reverse().Select(v => v + " 2026-03-15"), Lines("d11")[1..]);
    }

    [Fact]
    public void A_rollback_puts_the_kept_version_online_and_withdraws_the_other()
    {
        App("one", page: Page.Replace("Shop", "First"));
        Write("one/about.html", "<p>one</p>");
        var one = Publish("one");
        App("two", wasm: "two");
        Write("two/only-two.html", "<p>two</p>");
        var two = Publish("two", "--previous", Full("one"));

        var (code, output) = Versions(["--dir", Full("two"), "--rollback", one]);
        Assert.True(code == 0, output);
        Assert.Equal([one], Lines("two"));
        Assert.Equal(Read("one/index.html"), Read("two/index.html"));
        Assert.True(File.Exists(Full("two/about.html")));
        Assert.False(File.Exists(Full("two/only-two.html")));
        Assert.False(Directory.Exists(Full("two/v/" + two)));
        Assert.Contains($"/v/{one}/browser/Shop.mjs", Read("two/app.mjs"));

        // A publish to the same folder doesn't bring the page back, which is older than the one the rollback put there.
        Write("two/browser/deployment.json", "{}");
        Fails("was rolled back", "--dir", Full("two"));
        Fails("was rolled back", "--dir", Full("two"), "--off");
        Assert.Equal([one], Lines("two"));
        Assert.Equal(Read("one/index.html"), Read("two/index.html"));

        // It can be the last publish of the next one.
        App("three", wasm: "three");
        Publish("three", "--previous", Full("two"));
        Assert.StartsWith(one, Lines("three")[1]);
    }

    [Fact]
    public void A_rollback_takes_a_name_that_only_one_version_has()
    {
        App("one");
        var one = Publish("one", "--name", "2.4.0");
        App("two", wasm: "two");
        var two = Publish("two", "--name", "2.4.0", "--previous", Full("one"));
        App("three", wasm: "three");
        Publish("three", "--name", "2.4.1", "--previous", Full("two"));
        Fails($"'2.4.0' is the name of {two} and {one}", "--dir", Full("three"), "--rollback", "2.4.0");

        App("four", wasm: "four");
        Publish("four", "--name", "2.4.2", "--previous", Full("three"), "--keep-max", "1");
        var (code, output) = Versions(["--dir", Full("four"), "--rollback", "2.4.1"]);
        Assert.True(code == 0, output);
        Assert.EndsWith(" 2.4.1", Assert.Single(Lines("four")));
        Assert.Contains("content=\"2.4.1\"", Read("four/index.html"));
    }

    [Theory]
    [InlineData("../../outside", "has no version '../../outside'")]
    [InlineData("0123456789abcdef", "has no version '0123456789abcdef'")]
    [InlineData("current", "is the current version already")]
    public void A_rollback_to_anything_else_changes_nothing(string to, string message)
    {
        App("site");
        var v = Publish("site");
        var before = Read("site/index.html");
        Fails(message, "--dir", Full("site"), "--rollback", to == "current" ? v : to);
        Assert.Equal(before, Read("site/index.html"));
        Assert.Equal([v], Lines("site"));

        App("plain");
        Fails("has no nwui.version.txt", "--dir", Full("plain"), "--rollback", "2.4.1");
    }

    [Fact]
    public void The_targets_publish_keep_and_roll_back()
    {
        var build = Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build");
        Write("client/Shop.csproj", $"""
            <Project DefaultTargets="Publish">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <NetWasmUIVersionedFiles Condition="'$(NetWasmUIVersionedFiles)' == ''">true</NetWasmUIVersionedFiles>
              </PropertyGroup>
              <ItemGroup><NetWasmUIVersionedFile Include="private" /></ItemGroup>
              <Target Name="NetWasmUIInjectPreloads" AfterTargets="Publish" Condition="'$(NetWasmUIPreload)' != 'false'">
                <Message Importance="high" Text="preloads, list there: $([System.IO.File]::Exists('$(MSBuildProjectDirectory)/$(PublishDir)nwui.version.txt'))" />
              </Target>
              <Target Name="Publish" />
              <Target Name="Show" AfterTargets="NetWasmUIVersionFiles">
                <Message Importance="high" Text="published [$(NetWasmUIVersion)]" />
              </Target>
              <Import Project="{Path.Combine(build, "NetWasm.UI.Versions.targets")}" />
            </Project>
            """);
        App("client/out 1");
        var (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-p:PublishDir=out 1/"]);
        Assert.True(code == 0, output);
        var one = Lines("client/out 1")[0].Split(' ')[0];
        Assert.Contains($"published [{one}]", output);
        Assert.True(File.Exists(Full($"client/out 1/v/{one}/private/plan.pdf")));
        Assert.DoesNotContain("nwui-version", Read("client/out 1/index.html"));

        App("client/out 3");
        (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-p:PublishDir=out 3/", "-p:NetWasmUIVersionName=2.4.*"]);
        Assert.True(code == 0, output);
        Assert.Matches("content=\"2\\.4\\.[0-9]{4,5}\\.[0-9]{1,5}\"></head>", Read("client/out 3/index.html"));

        // Refused before a shell sees it.
        App("client/out 4");
        (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-p:PublishDir=out 4/", "-p:NetWasmUIVersionName=v1`id`"]);
        Assert.NotEqual(0, code);
        Assert.Contains("NetWasmUIVersionName is 'v1`id`'", output);
        Assert.True(Directory.Exists(Full("client/out 4/browser")));

        App("client/out 2", wasm: "two");
        (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-p:PublishDir=out 2/", "-p:NetWasmUIPreviousPublish=out 1/"]);
        Assert.True(code == 0, output);
        Assert.Contains($"published [{Lines("client/out 2")[0].Split(' ')[0]}]", output);
        Assert.StartsWith(one, Lines("client/out 2")[1]);

        (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-t:NetWasmUIRollback", "-p:PublishDir=out 2/", "-p:NetWasmUIRollbackTo=" + one]);
        Assert.True(code == 0, output);
        Assert.StartsWith(one, Assert.Single(Lines("client/out 2")));

        (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-t:NetWasmUIRollback", "-p:PublishDir=out 2/", "-p:NetWasmUIRollbackTo=x"]);
        Assert.NotEqual(0, code);
        Assert.Contains("has no version 'x'", output);

        (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-t:NetWasmUIRollback", "-p:PublishDir=out 2/", "-p:NetWasmUIRollbackTo=x`id`"]);
        Assert.NotEqual(0, code);
        Assert.Contains("NetWasmUIRollbackTo is 'x`id`'", output);

        // Off again, to the same folder: before the preload links, and also without them.
        foreach (var preload in new[] { "true", "false" })
        {
            Directory.Move(Full($"client/out 1/v/{one}/browser"), Full("client/out 1/browser"));
            (code, output) = Run("dotnet", ["msbuild", Full("client/Shop.csproj"), "-nologo", "-p:PublishDir=out 1/", "-p:NetWasmUIVersionedFiles=false", $"-p:NetWasmUIPreload={preload}"]);
            Assert.True(code == 0, output);
            Assert.Equal(preload == "true", output.Contains("preloads, list there: False", StringComparison.Ordinal));
            Assert.False(File.Exists(Full("client/out 1/nwui.version.txt")));
            Assert.DoesNotContain(one, Read("client/out 1/app.mjs"));
            Assert.Equal(one, Publish("client/out 1", "--include", "private"));
        }
    }

    [Theory]
    [InlineData("/v/0123456789abcdef/app.mjs", true)]
    [InlineData("/v/0123456789abcdef/", false)]
    [InlineData("/v/0123456789abcdef", false)]
    [InlineData("/v/404.html", false)]
    [InlineData("/v/0123456789ABCDEF/app.mjs", false)]
    [InlineData("/v/0123456789abcde/app.mjs", false)]
    [InlineData("/v/0123456789abcdef0/app.mjs", false)]
    [InlineData("/x/v/0123456789abcdef/app.mjs", false)]
    [InlineData("/nwui.version.txt", false)]
    public void Only_a_version_folder_is_kept_by_browsers(string path, bool versioned) =>
        Assert.Equal(versioned, NetWasmUIWebApplicationExtensions.IsVersioned(path));

    private string Full(string path) => Path.GetFullPath(Path.Combine(root, path));

    private string[] Files(string dir) =>
        [.. Directory.GetFiles(Full(dir), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => f + ": " + File.ReadAllText(f))];

    private string Read(string path) => File.ReadAllText(Full(path));

    private void Compress(string path, string text)
    {
        using var brotli = new BrotliStream(File.Create(Full(path)), CompressionLevel.Fastest);
        brotli.Write(Encoding.UTF8.GetBytes(text));
    }

    private string[] Lines(string dir) => File.ReadAllLines(Full(dir + "/nwui.version.txt"));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), text);
    }

    private static (int Code, string Output) Versions(string[] args) =>
        Run("node", [Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build", "versions.mjs"), .. args]);

    private static (int Code, string Output) Run(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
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
