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
        var (app, v) = (Read("site/app.mjs"), Publish("site", "--hydrate", "--name", "2.4.1", "--include", "private"));
        Assert.NotEqual(app, Read("site/app.mjs"));
        Assert.Contains("nwui.recover.js", Read("site/index.html"));
        Assert.Contains("nwui-files", Read("site/index.html"));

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
        Write("again/my icons/a.svg", "<svg/>");
        var v = Publish("again", "--include", "lang", "--include", "my icons/a.svg", "--name", "1.0");
        Assert.Contains($"<meta name=\"nwui-files\" content=\"v/{v}/ lang my%20icons/a.svg\"><meta name=\"nwui-version\" content=\"1.0\"></head>", Read("again/index.html"));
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

    [Fact]
    public void Changed_files_make_a_version_with_the_app_and_pages_of_the_last_publish()
    {
        App("one");
        Write("one/app.css", "a {}");
        var one = Publish("one", "--name", "2.4.0", "--hydrate");
        Compress($"one/v/{one}/browser/Shop.wasm.br", "one");
        var page = Read("one/index.html");
        App("src");
        Write("src/app.css", "a { color: red }");
        Write("src/new/photo.png", "new");
        Write("src/v/404.html", "not found");
        Write("src/index.html", "<p>needs a normal publish</p>");
        Write("src/files.txt", string.Join('\n', new[] { "app.css", "app.mjs", "part.js", @"new\photo.png", "index.html", "browser/Shop.wasm", "v/404.html" }
            .Select(f => Full("src/" + f.Replace('\\', '/')) + "|" + f)));
        string[] files = ["--files", Full("src/files.txt"), "--previous", Full("one")];
        var (code, output) = Versions(["--dir", Full("two"), "--name", "2.4.1", .. files]);
        Assert.True(code == 0, output);
        Assert.Contains("changed app.css, new/photo.png, v/404.html.", output);
        Assert.Equal("not found", Read("two/v/404.html"));

        var two = Lines("two")[0].Split(' ')[0];
        Assert.NotEqual(one, two);
        Assert.StartsWith(one, Lines("two")[1]);
        Assert.Equal("a { color: red }", Read($"two/v/{two}/app.css"));
        Assert.Equal("a { color: red }", Read("two/app.css"));
        Assert.False(File.Exists(Full("two/app.css.br")));      // compressed from the old one
        Assert.True(File.Exists(Full($"two/v/{two}/browser/Shop.wasm.br")));
        Assert.Equal("new", Read("two/new/photo.png"));
        Assert.Equal(Read($"one/v/{one}/nwui.hydrate.js"), Read($"two/v/{two}/nwui.hydrate.js"));
        Assert.Equal(page.Replace(one, two).Replace("2.4.0", "2.4.1"), Read("two/index.html"));
        Assert.Equal(page, Read("one/index.html"));
        Assert.Contains($"/v/{two}/browser/Shop.mjs", Read("two/app.mjs"));

        // A page for missing files comes along, listed or not, and is no change by itself.
        (code, output) = Versions(["--dir", Full("same"), "--files", Full("src/files.txt"), "--previous", Full("two")]);
        Assert.True(code == 0, output);
        Assert.Contains("no file changed", output);
        Write("src/none.txt", "");
        (code, output) = Versions(["--dir", Full("none"), "--files", Full("src/none.txt"), "--previous", Full("two")]);
        Assert.True(code == 0, output);
        Assert.Equal("not found", Read("none/v/404.html"));

        // The same as publishing all of it again, and a version to go back from.
        App("whole");
        Write("whole/app.css", "a { color: red }");
        Assert.Equal(two, Publish("whole", "--hydrate"));
        (code, output) = Versions(["--dir", Full("two"), "--rollback", "2.4.0"]);
        Assert.True(code == 0, output);
        Assert.Equal(page, Read("two/index.html"));

        // Only a file that keeps its URL: no new version.
        Write("src/photo.txt", Full("src/new/photo.png") + "|photo.png");
        (code, output) = Versions(["--dir", Full("three"), "--files", Full("src/photo.txt"), "--previous", Full("one")]);
        Assert.True(code == 0, output);
        Assert.Equal([one], Lines("three"));
        Assert.True(File.Exists(Full("three/photo.png")));
    }

    // As on a server whose "current" points at the last release.
    [Fact]
    public void A_last_publish_behind_a_link_is_only_read()
    {
        App("releases/5");
        Write("shared/photo.png", "old");
        var one = Publish("releases/5");
        try
        {
            Directory.CreateSymbolicLink(Full("current"), Full("releases/5"));
            Directory.CreateSymbolicLink(Full("releases/5/photos"), Full("shared"));
        }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is IOException or UnauthorizedAccessException)
        {
            // Windows needs a permission to make links; a junction needs none.
            if (!Directory.Exists(Full("current")))
            {
                Assert.Equal(0, Run("cmd", ["/c", "mklink", "/J", Full("current"), Full("releases/5")]).Code);
            }

            Assert.Equal(0, Run("cmd", ["/c", "mklink", "/J", Full("releases/5/photos"), Full("shared")]).Code);
        }

        var before = Files("releases/5");
        Write("new.css", "a { color: red }");
        Write("list.txt", Full("new.css") + "|app.css\n" + Full("new.css") + "|photos/photo.png");
        var two = Publish("releases/6", "--files", Full("list.txt"), "--previous", Full("current"));
        Assert.NotEqual(one, two);
        Assert.Equal(before, Files("releases/5"));
        Assert.Equal("old", Read("shared/photo.png"));
        Assert.Equal("a { color: red }", Read("releases/6/photos/photo.png"));
        Assert.Equal("one", Read($"releases/6/v/{one}/browser/Shop.wasm"));

        Fails("two separate folders", "--dir", Full("releases/5/x"), "--files", Full("list.txt"), "--previous", Full("current"));
        // The links first: deleting the test's folder must not follow them.
        Directory.Delete(Full("current"));
        Directory.Delete(Full("releases/5/photos"));
    }

    [Fact]
    public void A_tag_the_app_prerendered_makes_no_new_version()
    {
        App("one");
        Write("one/extra.js", "1");
        var one = Publish("one");
        var page = Read("one/index.html").Replace("<div id=\"app\">", "<div id=\"app\"><!--nwui:prerender--><script src=\"/extra.js\"></script><!--/nwui:prerender-->");
        Write("one/index.html", page);
        Write("list.txt", Full("one/extra.js") + "|extra.js");
        Assert.Equal(one, Publish("two", "--files", Full("list.txt"), "--previous", Full("one")));
        Assert.Equal(page, Read("two/index.html"));
    }

    [Fact]
    public void Prerendered_addresses_of_listed_files_follow_to_the_new_version()
    {
        App("one");
        Write("one/img/a(1),b.png", "odd name");
        var one = Publish("one", "--include", "img");
        var page = Read("one/index.html").Replace("<div id=\"app\">", $"<div id=\"app\"><!--nwui:prerender--><img src=\"/v/{one}/img/back.png\"><img src=\"/v/{one}/img/gone.png\"><i style=\"background:url(/v/{one}/img/a(1),b.png),url('/v/{one}/img/back.png')\"></i><!--/nwui:prerender-->");
        Write("one/index.html", page);
        Write("back.png", "new");
        Write("list.txt", Full("back.png") + "|img/back.png");
        var two = Publish("two", "--files", Full("list.txt"), "--previous", Full("one"), "--include", "img");
        Assert.NotEqual(one, two);
        Assert.Contains($"<img src=\"/v/{two}/img/back.png\"><img src=\"/img/gone.png\"><i style=\"background:url(/v/{two}/img/a(1),b.png),url('/v/{two}/img/back.png')\"></i>", Read("two/index.html"));
        Assert.Contains($"content=\"v/{two}/ img\"", Read("two/index.html"));
        Assert.DoesNotContain(one, Read("two/index.html"));
    }

    [Fact]
    public void Changed_files_that_cannot_be_published_leave_nothing_behind()
    {
        App("plain");
        App("one");
        Publish("one");
        Write("full/mine.txt", "x");
        Write("list.txt", Full("plain/app.css") + "|app.css");
        Fails("has no nwui.version.txt", "--dir", Full("two"), "--files", Full("list.txt"), "--previous", Full("plain"));
        Fails("is not empty", "--dir", Full("full"), "--files", Full("list.txt"), "--previous", Full("one"));
        Fails("two separate folders", "--dir", Full("one/two"), "--files", Full("list.txt"), "--previous", Full("one"));
        Write("list.txt", Full("plain/app.css") + "|../app.css");
        Fails("is outside the publish folder", "--dir", Full("two"), "--files", Full("list.txt"), "--previous", Full("one"));
        Write("list.txt", Full("plain/app.css") + "|v/app.css");
        Fails("a folder 'v' of its own", "--dir", Full("two"), "--files", Full("list.txt"), "--previous", Full("one"));
        // Found after the copy: it is removed again.
        Write("list.txt", Full("plain/app.css") + "|app.css");
        Fails("names no file or folder", "--dir", Full("two"), "--files", Full("list.txt"), "--previous", Full("one"), "--include", "missing");
        Assert.False(Directory.Exists(Full("two")));
        Assert.Equal("x", Read("full/mine.txt"));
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

    [Fact]
    public void The_target_for_changed_files_takes_the_ones_the_project_publishes()
    {
        var targets = Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build", "NetWasm.UI.Versions.targets");
        Write("client/Shop.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <Content Include="styles/app.css" Link="app.css" CopyToPublishDirectory="PreserveNewest" />
                <None Update="notes.txt" CopyToPublishDirectory="Always" />
                <None Update="data.json" CopyToOutputDirectory="PreserveNewest" />
                <None Update="own.txt" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="Never" />
                <Content Include="secret.txt" />
              </ItemGroup>
              <Import Project="{targets}" />
            </Project>
            """);
        Write("client/styles/app.css", "a { color: red }");
        Write("client/notes.txt", "notes");
        Write("client/data.json", "{}");
        Write("client/own.txt", "not published");
        Write("client/secret.txt", "not published");
        Write("client/Broken.cs", "this does not compile");
        App("last");
        var one = Publish("last");
        string[] msbuild = ["msbuild", Full("client/Shop.csproj"), "-nologo", "-t:NetWasmUIPublishFiles", "-p:PublishDir=../new/"];
        var (code, output) = Run("dotnet", msbuild);
        Assert.NotEqual(0, code);
        Assert.Contains("Set the folder of the last publish", output);

        (code, output) = Run("dotnet", [.. msbuild, "-p:NetWasmUIPreviousPublish=../last"]);
        Assert.True(code == 0, output);
        Assert.StartsWith(one, Lines("new")[1]);
        Assert.Equal("a { color: red }", Read($"new/v/{Lines("new")[0]}/app.css"));
        Assert.Equal("notes", Read("new/notes.txt"));
        Assert.Equal("{}", Read("new/data.json"));
        Assert.False(File.Exists(Full("new/own.txt")));
        Assert.False(File.Exists(Full("new/secret.txt")));
    }

    [Fact]
    public void The_target_for_changed_files_runs_the_build_steps_that_make_files()
    {
        var build = Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "build", "NetWasm.UI.Versions.targets");
        var assets = Path.Combine(RepoRoot(), "src", "NetWasm.UI", "build", "NetWasm.UI.targets");
        Write("client/Shop.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <NetWasmUIPublishFilesDependsOn>$(NetWasmUIPublishFilesDependsOn);MakeStyles</NetWasmUIPublishFilesDependsOn>
                <NwUiPrepareAssetsDependsOn>$(NwUiPrepareAssetsDependsOn);MakeAsset</NwUiPrepareAssetsDependsOn>
              </PropertyGroup>
              <ItemGroup>
                <Content Include="twice.css" CopyToPublishDirectory="PreserveNewest" />
                <Content Include="real.css" CopyToPublishDirectory="PreserveNewest" />
                <NwUiAsset Include="own.css" />
                <NwUiAsset Include="part.mjs" Module="part" />
                <NetWasmJavaScriptModule Include="clock.mjs" Module="clock" />
                <NetWasmJavaScriptModule Include="host.mjs" Module="host" HostSupplied="true" />
                <NetWasmJavaScriptModule Include="old.mjs" Module="old" />
              </ItemGroup>
              <Target Name="MakeStyles">
                <Error Condition="'$(Broken)' == 'true'" Text="the stylesheet does not compile" />
                <Copy SourceFiles="styles/app.scss" DestinationFiles="obj/made/app.css" SkipUnchangedFiles="false" />
                <ItemGroup>
                  <NetWasmSiteFile Include="obj/made/app.css" SitePath="app.css" />
                  <NetWasmSiteFile Include="twice.css" SitePath="twice.css" />
                  <NetWasmSiteFile Include="fallback.css" SitePath="real.css" Fallback="true" />
                </ItemGroup>
              </Target>
              <Target Name="MakeAsset">
                <Copy SourceFiles="styles/app.scss" DestinationFiles="obj/made/scoped.css" />
                <ItemGroup><NwUiAsset Include="obj/made/scoped.css" AssetPath="Shop.styles.css" /></ItemGroup>
              </Target>
              <Import Project="{assets}" />
              <Import Project="{build}" />
            </Project>
            """);
        foreach (var file in new[] { "twice.css", "real.css", "own.css", "fallback.css", "part.mjs", "clock.mjs", "host.mjs", "old.mjs" })
        {
            Write("client/" + file, file);
        }

        Write("client/styles/app.scss", "a { color: red }");
        Write("client/Broken.cs", "this does not compile");
        App("last");
        Write("last/app.css", "a {}");
        var one = Publish("last");
        Compress("last/app.css.br", "a {}");
        File.SetLastWriteTimeUtc(Full("client/old.mjs"), DateTime.UtcNow.AddDays(-1));
        foreach (var file in new[] { "part.mjs", "clock.mjs", "host.mjs" })
        {
            File.SetLastWriteTimeUtc(Full("client/" + file), DateTime.UtcNow.AddMinutes(1));
        }

        string[] msbuild = ["msbuild", Full("client/Shop.csproj"), "-nologo", "-t:NetWasmUIPublishFiles"];

        // A step that fails leaves no half of a publish.
        var (code, output) = Run("dotnet", [.. msbuild, "-p:PublishDir=../new/", "-p:NetWasmUIPreviousPublish=../last", "-p:Broken=true"]);
        Assert.NotEqual(0, code);
        Assert.Contains("the stylesheet does not compile", output);
        Assert.False(Directory.Exists(Full("new")));

        (code, output) = Run("dotnet", [.. msbuild, "-p:PublishDir=../new/", "-p:NetWasmUIPreviousPublish=../last"]);
        Assert.True(code == 0, output);
        var two = Lines("new")[0];
        Assert.StartsWith(one, Lines("new")[1]);
        Assert.Equal("a { color: red }", Read($"new/v/{two}/app.css"));
        Assert.False(File.Exists(Full("new/app.css.br")));
        Assert.Equal("own.css", Read("new/_content/Shop/own.css"));
        Assert.Equal("a { color: red }", Read("new/_content/Shop/Shop.styles.css"));
        Assert.Equal("twice.css", Read("new/twice.css"));
        Assert.Equal("real.css", Read("new/real.css"));
        Assert.Contains("warning", output);
        Assert.Contains("clock.mjs, part.mjs changed after the last publish", output);
        Assert.False(File.Exists(Full("new/clock.mjs")));

        // Made again with the same contents: nothing to publish.
        (code, output) = Run("dotnet", [.. msbuild, "-p:PublishDir=../same/", "-p:NetWasmUIPreviousPublish=../new"]);
        Assert.True(code == 0, output);
        Assert.Contains("no file changed", output);
        Assert.Equal(two, Lines("same")[0]);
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
