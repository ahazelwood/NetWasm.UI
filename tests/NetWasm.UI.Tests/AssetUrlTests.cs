using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><see cref="Html.Asset"/> and <c>~/</c> in templates: the addresses of the app's own files.</summary>
public class AssetUrlTests
{
    private const string Listed = "/shop/ v/0123456789abcdef/ images icons/logo.svg";

    private sealed class Logo : Component
    {
        protected override Node Build() => Img(Src(Asset("images/logo.svg")), Alt("Shop"));
    }

    // The path the app is served under and what publishing listed, a path, and its address.
    public static readonly TheoryData<string, string, string> Addresses = new()
    {
        { "/", "~/images/logo.svg", "/images/logo.svg" },
        { "/", "/images/logo.svg", "/images/logo.svg" },
        { "/shop/", "images/logo.svg", "/shop/images/logo.svg" },
        { Listed, "~/images/logo.svg?x=1", "/shop/v/0123456789abcdef/images/logo.svg?x=1" },
        { Listed, "icons/logo.svg", "/shop/v/0123456789abcdef/icons/logo.svg" },
        { Listed, "icons/logo.svg#a", "/shop/v/0123456789abcdef/icons/logo.svg#a" },
        { Listed, "icons/other.svg", "/shop/icons/other.svg" },
        { Listed, "images2/logo.svg", "/shop/images2/logo.svg" },
        { Listed, "image", "/shop/image" },
        { Listed, "", "/shop/" },
        { "/shop/ v/0123456789abcdef/", "images/logo.svg", "/shop/images/logo.svg" },
        { "/shop/ ", "images/logo.svg", "/shop/images/logo.svg" },
        // A page has no version.
        { Listed, "images/about.html", "/shop/images/about.html" },
        { Listed, "images/about.HTM?x=1#y", "/shop/images/about.HTM?x=1#y" },
        { Listed, "images/html", "/shop/v/0123456789abcdef/images/html" },
        { Listed, "images/x?file=a.html", "/shop/v/0123456789abcdef/images/x?file=a.html" },
        // A browser takes "//host", "/\\host" and "/<tab>/host" for another site.
        { "/", "//evil.example/x", "/evil.example/x" },
        { "/", "~///evil.example/x", "/evil.example/x" },
        { "/", "~/\\\\evil.example/x", "/evil.example/x" },
        { "/", "~/\t/evil.example/x", "/evil.example/x" },
        { "/", " /evil.example/x", "/evil.example/x" },
        { "/", "~/~/x", "/~/x" },
    };

    public static readonly TheoryData<string, string> Sets = new()
    {
        { "~/images/a.png 1x, ~/images/b.png 2x", "/shop/v/0123456789abcdef/images/a.png 1x, /shop/v/0123456789abcdef/images/b.png 2x" },
        { "~/a.png", "/shop/a.png" },
        { "https://example.com/~/a.png 1x,\n  ~/a.png 2x", "https://example.com/~/a.png 1x,\n  /shop/a.png 2x" },
        { "a.png 1x, ", "a.png 1x, " },
        { "~/icons/logo.svg 1x,~/icons/logo.svg 2x", "/shop/v/0123456789abcdef/icons/logo.svg 1x,/shop/v/0123456789abcdef/icons/logo.svg 2x" },
        { "~/icons/logo.svg, ~/images/a,b.png 2x", "/shop/v/0123456789abcdef/icons/logo.svg, /shop/v/0123456789abcdef/images/a,b.png 2x" },
        { "~/a.png,, ~/b.png", "/shop/a.png,, /shop/b.png" },
        { " , ,", " , ," },
        { "", "" },
    };

    [Theory]
    [MemberData(nameof(Addresses))]
    public void An_address_starts_at_the_app_and_a_listed_file_is_in_the_version(string assets, string path, string expected) =>
        Assert.Equal(expected, new AssetUrls(assets).Asset(path));

    [Theory]
    [MemberData(nameof(Sets))]
    public void A_srcset_has_several(string set, string expected) =>
        Assert.Equal(expected, new AssetUrls(Listed).AssetSet(set));

    [Fact]
    public void The_browser_gives_the_same_addresses()
    {
        foreach (var site in Addresses.GroupBy(c => (string)c[0]!))
        {
            var sets = site.Key == Listed ? Sets.ToArray() : [];
            Assert.Equal(
                site.Select(c => (string)c[2]!).Concat(sets.Select(c => (string)c[1]!)),
                PrerenderContributionTests.BrowserAssets(site.Select(c => (string)c[1]!), sets.Select(c => (string)c[0]!), site.Key));
        }

        // Anything else too, and the same again on each run. No browser strips the non-breaking space.
        var random = new Random(1);
        string[] pieces = ["~/", "~", "/", "\\", " ", "\t", "\n", "\0", "\u001f", "\u00a0", ",", ",,", "images", "icons/logo.svg", ".html", ".HTM", "?", "#", "%2F", "..", "a", " 2x", "v/", "\u00e9"];
        string Any() => string.Concat(Enumerable.Range(0, random.Next(9)).Select(_ => pieces[random.Next(pieces.Length)]));
        var any = Enumerable.Range(0, 3000).Select(_ => Any()).ToArray();
        var urls = new AssetUrls(Listed);
        Assert.Equal(any.Select(urls.Asset).Concat(any.Select(urls.AssetSet)), PrerenderContributionTests.BrowserAssets(any, any, Listed));

        // Many commas take no longer than as many other characters.
        var commas = new string(',', 100_000);
        Assert.Equal(["/a" + commas + "b"], PrerenderContributionTests.BrowserAssets([], ["~/a" + commas + "b"], "/"));

        // An app that prerenders without listed files.
        Assert.Equal(["/a.png"], PrerenderContributionTests.BrowserAssets(["~/a.png"], [], null));
    }

    // The path comes from the page's <base>, which may name a file or, with two slashes, look like another host.
    [Theory]
    [InlineData("https://example.com/shop/", "/shop/images/a.png")]
    [InlineData("https://example.com/shop/index.html?x=1", "/shop/images/a.png")]
    [InlineData("https://example.com//evil.example/", "/evil.example/images/a.png")]
    [InlineData("https://example.com/", "/images/a.png")]
    public void The_browser_starts_at_the_pages_base(string baseUri, string expected) =>
        Assert.Equal(expected, PrerenderContributionTests.BrowserAsset("~/images/a.png", baseUri));

    // An answer from before the app starts would be wrong, and would stay.
    [Fact]
    public void Before_the_app_starts_there_is_no_address() =>
        Assert.Contains("Build", Assert.Throws<InvalidOperationException>(() => Renderer.AsAssetHost(null)).Message);

    [Fact]
    public async Task A_compiled_template_resolves_every_form()
    {
        const string page = "<meta name=\"nwui-files\" content=\"v/0123456789abcdef/ images flags\">";
        const string v = "/v/0123456789abcdef/";
        var html = (await ServerRenderer.RenderAsync(() => new AssetTemplates.Gallery(), new ServerRenderOptions { Page = page })).Html;
        Assert.Contains($"src=\"{v}flags/da.svg\"", html);
        Assert.Contains($"srcset=\"{v}images/a.png 1x, {v}images/b.png 2x\"", html);
        Assert.Contains($"src=\"{v}images/c.png\"", html);
        Assert.Contains($"href=\"{v}images/icons.svg#x\"", html);
        Assert.Contains($"src=\"{v}flags/sv.svg\"", html);
        Assert.Contains("title=\"~/images\"", html);

        var gallery = new AssetTemplates.Gallery();
        using var r = TestRenderer.Render(gallery);
        Assert.Contains("src=\"/flags/da.svg\"", r.Html);
        gallery.Code.Value = "fi";
        Assert.Contains("src=\"/flags/fi.svg\"", r.Html);
        gallery.Codes.Value = ["no"];
        Assert.Contains("src=\"/flags/no.svg\"", r.Html);
        Assert.DoesNotContain("sv.svg", r.Html);
    }

    [Fact]
    public void An_app_without_versioned_files_gets_the_plain_address()
    {
        using var r = TestRenderer.Render(new Logo());
        Assert.Contains("src=\"/images/logo.svg\"", r.Html);
        Assert.Throws<ArgumentNullException>(() => Asset(null!));
        Assert.Equal("/a.png 1x", TemplateRuntime.AssetSet("~/a.png 1x"));
    }

    [Theory]
    [InlineData(null, null, "/images/logo.svg")]
    [InlineData("/shop", null, "/shop/images/logo.svg")]
    [InlineData("/shop/", "<head></head>", "/shop/images/logo.svg")]
    [InlineData(null, "<head><meta name=\"nwui-files\" content=\"v/0123456789abcdef/ images\"></head>", "/v/0123456789abcdef/images/logo.svg")]
    [InlineData("/shop", "<head><meta name=\"nwui-files\" content=\"v/0123456789abcdef/ images\"></head>", "/shop/v/0123456789abcdef/images/logo.svg")]
    [InlineData(null, "<meta name=\"nwui-files\" content=\"cut", "/images/logo.svg")]
    [InlineData("/my shop/caf\u00e9", "<head><meta name=\"nwui-files\" content=\"v/0123456789abcdef/ images\"></head>", "/my%20shop/caf%C3%A9/v/0123456789abcdef/images/logo.svg")]
    [InlineData("/a%20b/100%", null, "/a%20b/100%25/images/logo.svg")]
    public async Task A_server_render_gives_the_address_the_browser_gives(string? basePath, string? page, string expected)
    {
        var result = await ServerRenderer.RenderAsync(() => new Logo(), new ServerRenderOptions { BasePath = basePath, Page = page });
        Assert.Contains($"src=\"{expected}\"", result.Html);
    }

    [Theory]
    [InlineData("<img src=\"~/a.svg\" alt=\"\">", "Attr(\"src\", global::NetWasm.UI.Html.Asset(\"~/a.svg\"))")]
    [InlineData("<img src=\"~/flags/@(code).svg\">", "Attr(\"src\", () => global::NetWasm.UI.Html.Asset(string.Concat(")]
    [InlineData("<img srcset=\"~/a.png 1x, ~/b.png 2x\">", "Attr(\"srcset\", global::NetWasm.UI.TemplateRuntime.AssetSet(\"~/a.png 1x, ~/b.png 2x\"))")]
    [InlineData("<video poster=\"~/a.png\"></video>", "Attr(\"poster\", global::NetWasm.UI.Html.Asset(")]
    [InlineData("<object data=\"~/a.svg\"></object>", "Attr(\"data\", global::NetWasm.UI.Html.Asset(")]
    [InlineData("<svg><use href=\"~/icons.svg#x\"></use></svg>", "Attr(\"href\", global::NetWasm.UI.Html.Asset(")]
    [InlineData("<ul>@foreach (var c in codes) { <li><img src=\"~/flags/@(c).svg\"></li> }</ul>", "\"src\", global::NetWasm.UI.Html.Asset(string.Concat(")]
    [InlineData("<img @attributes=\"more\" src=\"~/a.svg\">", "Attr(\"src\", global::NetWasm.UI.Html.Asset(\"~/a.svg\"))")]
    public void A_template_resolves_it_as_the_app_runs(string template, string expected) =>
        Assert.Contains(expected, Compile(template));

    [Theory]
    [InlineData("<img src=\"/a.svg\">")]
    [InlineData("<img src=\"a/~/b.svg\">")]
    [InlineData("<img alt=\"~/a.svg\">")]
    [InlineData("<a href=\"~/a.pdf\">x</a>")]
    [InlineData("<div data=\"~/a\"></div>")]
    public void Any_other_attribute_stays_as_it_is_written(string template)
    {
        var source = Compile(template);
        Assert.DoesNotContain("Asset", source);
    }

    private static string Compile(string template)
    {
        var compiled = TemplateCompiler.Compile("C:\\p\\Card.nwui", template + "\n@code { string code = \"da\"; string[] codes = []; Content more = null!; }", "App", "C:\\p\\");
        Assert.Null(compiled.Diagnostic);
        return compiled.Source!;
    }
}
