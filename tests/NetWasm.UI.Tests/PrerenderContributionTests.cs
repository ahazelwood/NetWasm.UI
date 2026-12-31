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
                  { type: "element", tag: "xmp", children: [{ type: "text", data: "<!--nwui:hydrate-->" }] },
                  null, "<b>pasted</b>",
                  { type: "element", tag: "img", attrs: [["alt", "i"]], children: [{ type: "text", data: "lost" }] },
                  { type: "element", tag: "plaintext", children: [{ type: "element", tag: "em", children: [{ type: "text", data: "kept" }] }] },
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
            Assert.DoesNotContain("<textarea", page);
            Assert.DoesNotContain("--><script", page);
            Assert.DoesNotContain("nwui:prerender", page);
            Assert.Contains("<style>a { color: red }</style>", page);
            // Marker text in raw text drops the element; entries that aren't plain nodes are skipped, a void element's
            // children are ignored, and <plaintext> leaves its content in its place.
            Assert.Contains("<style>a { color: red }</style><img alt=\"i\"><em>kept</em><p ", page);
            Assert.DoesNotContain("<xmp", page);
            Assert.DoesNotContain("pasted", page);
            Assert.DoesNotContain("lost", page);
            Assert.DoesNotContain("plaintext", page);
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

    // A stand-in app whose start() runs `body` with these helpers: el/txt/anchor create nodes, add appends (before the
    // anchor when the parent is one), mount puts a node in #app, flush sends the batch, and done(results) reports to
    // the test through document.title, which the render result carries.
    private const string Helpers = """
        const w = [];
        const u8 = n => w.push(n);
        const i32 = n => { for (let i = 0; i < 4; i++) w.push((n >> (8 * i)) & 255); };
        const str = s => { const b = new TextEncoder().encode(s); i32(b.length); w.push(...b); };
        const el = (id, tag) => { u8(1); i32(id); str(tag); };
        const txt = (id, s) => { u8(2); i32(id); str(s); };
        const anchor = id => { u8(3); i32(id); };
        const add = (parent, child) => { u8(9); i32(parent); i32(child); };
        const mount = id => { u8(15); i32(id); str("#app"); };
        const flush = () => globalThis.__nwuiPrerenderHost.applyBatch(new Uint8Array(w.splice(0)));
        const done = results => { globalThis.document.title = JSON.stringify(results); };
        const comment = data => ({ type: "comment", data });
        const text = data => ({ type: "text", data });
        const tag = (name, ...children) => ({ type: "element", tag: name, attrs: [], children });
        """;

    private static (string Page, JsonElement Results) Render(string body, bool hydrate = false, string? assets = null)
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-prerender-hook-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "app.mjs"), Helpers
                + "\nexport async function open() { return { async start() { const hook = globalThis.nwuiPrerender;\n"
                + body + "\n} }; }\n");
            File.WriteAllText(Path.Combine(dir, "run.mjs"), """
                import { spawnSync } from "node:child_process";
                import { readFileSync } from "node:fs";
                const [script, dir, ...extra] = process.argv.slice(2);
                const result = dir + "/result.json";
                const r = spawnSync(process.execPath, [script, "--render", "--dir", dir, "--module", "app.mjs", "--export", "start",
                  "--path", "/", "--base", "", "--result", result, ...extra], { encoding: "utf8" });
                if (r.status !== 0) { console.error(r.stderr, readFileSync(result, "utf8")); process.exit(1); }
                console.log(readFileSync(result, "utf8"));
                """);
            var script = Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "prerender.mjs");
            string[] args = hydrate ? [Path.Combine(dir, "run.mjs"), script, dir, "--hydrate"] : [Path.Combine(dir, "run.mjs"), script, dir];
            args = assets is null ? args : [.. args, "--assets", assets];
            var result = JsonDocument.Parse(Run("node", args)).RootElement;
            var title = result.GetProperty("title").GetString()!;
            return (result.GetProperty("html").GetString()!, JsonDocument.Parse(title.Length == 0 ? "{}" : title).RootElement.Clone());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>What the browser's assets.mjs makes of these paths and srcsets, in Node as while prerendering.</summary>
    internal static string[] BrowserAssets(IEnumerable<string> paths, IEnumerable<string> sets, string? assets)
    {
        var module = new Uri(Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "assets.mjs")).AbsoluteUri;
        var (_, results) = Render(
            $"const own = await import(\"{module}\"); el(1, \"p\"); mount(1); flush(); "
            + $"done([...{JsonSerializer.Serialize(paths)}.map(p => own.asset(p)), ...{JsonSerializer.Serialize(sets)}.map(s => own.assetSet(s))]);",
            assets: assets);
        return [.. results.EnumerateArray().Select(r => r.GetString()!)];
    }

    /// <summary>What assets.mjs makes of a path in a page with a <c>base</c>, whose <c>baseURI</c> this is.</summary>
    internal static string BrowserAsset(string path, string baseUri)
    {
        var module = new Uri(Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "assets.mjs")).AbsoluteUri;
        return Run("node", ["--input-type=module", "-e",
            $"globalThis.document = {{ baseURI: '{baseUri}', querySelector: s => s === 'base[href]' ? {{}} : null }}; "
            + $"console.log((await import('{module}')).asset('{path}'));"]).Trim();
    }

    // The app's own raw text and escapable raw text elements, as insert targets: no node but text goes in, or the
    // first </style> or </textarea> the browser reads would end them and turn the rest of the page into markup or text.
    [Theory]
    [InlineData("style", "</style><plaintext>")]
    [InlineData("textarea", "</textarea><img src=x onerror=1>")]
    [InlineData("title", "</title><img src=x onerror=1>")]
    [InlineData("xmp", "</xmp><img src=x onerror=1>")]
    [InlineData("noscript", "</noscript><img src=x onerror=1>")]
    public void An_app_created_raw_text_target_takes_text_only(string target, string payload)
    {
        var (page, results) = Render($$"""
            el(1, "{{target}}"); el(2, "p"); txt(3, "end"); add(2, 3); mount(1); mount(2); flush();
            done({ inserted: hook.insert(1, [tag("b"), comment({{JsonSerializer.Serialize(payload)}})]) });
            """);

        Assert.True(results.GetProperty("inserted").GetBoolean());
        Assert.Equal($"<{target}></{target}><p>end</p>", page);
    }

    [Theory]
    [InlineData("textarea", "</textarea><img src=x onerror=1>")]
    [InlineData("title", "</TITLE ><img src=x onerror=1>")]
    [InlineData("style", "a{} </Style><plaintext>")]
    public void Text_holding_the_end_tag_of_an_app_created_target_is_refused(string target, string payload)
    {
        var (page, results) = Render($$"""
            el(1, "{{target}}"); mount(1); flush();
            done({ inserted: hook.insert(1, [text({{JsonSerializer.Serialize(payload)}})]) });
            """);

        Assert.False(results.GetProperty("inserted").GetBoolean());
        Assert.Equal($"<{target}></{target}>", page);
    }

    [Fact]
    public void Text_pieces_that_add_up_to_an_end_tag_are_refused()
    {
        var (page, results) = Render("""
            el(1, "div"); el(2, "style"); mount(1); mount(2); flush();
            done({
              created: hook.insert(1, [tag("style", text("a{}<"), text("/style><img src=x onerror=1>"))]),
              target: hook.insert(2, [text("<"), text("/STYLE><img src=x onerror=1>")]),
            });
            """);

        Assert.True(results.GetProperty("created").GetBoolean());
        Assert.False(results.GetProperty("target").GetBoolean());
        Assert.Equal("<div></div><style></style>", page);
    }

    [Fact]
    public void Text_that_cannot_end_its_element_still_goes_in()
    {
        var (page, _) = Render("""
            el(1, "textarea"); el(2, "style"); el(3, "title"); mount(1); mount(2); mount(3); flush();
            hook.insert(1, [text("a < b </p>")]);
            hook.insert(2, [text("a > b { color: red }")]);
            hook.insert(3, [text("x"), text("y")]);
            done({});
            """);

        Assert.Equal("<textarea>a &lt; b &lt;/p&gt;</textarea><style>a > b { color: red }</style><title>xy</title>", page);
    }

    // HTML parsing resumes inside svg and math at the integration points and after a tag that breaks out of foreign
    // content, where <style> is raw text again: the text-only rule holds in every context.
    [Theory]
    [InlineData("svg", "foreignobject")]
    [InlineData("svg", "desc")]
    [InlineData("svg", "title")]
    [InlineData("math", "annotation-xml")]
    [InlineData("svg", "b")]
    [InlineData("math", "p")]
    public void Raw_text_inside_svg_and_math_takes_text_only(string foreign, string inner)
    {
        var (page, _) = Render($$"""
            el(1, "div"); el(2, "p"); txt(3, "end"); add(2, 3); mount(1); mount(2); flush();
            hook.insert(1, [tag("{{foreign}}", tag("{{inner}}", tag("style", comment("</style><plaintext>"), text("a{}")),
              tag("textarea", tag("b"), comment("</textarea><img src=x onerror=1>"))))]);
            done({});
            """);

        Assert.DoesNotContain("<plaintext", page);
        Assert.DoesNotContain("<img", page);
        Assert.DoesNotContain("<!--", page);
        // An svg title, like an html one, takes text only, so its <style> and <textarea> go.
        var content = inner == "title" ? "" : "<style>a{}</style><textarea></textarea>";
        Assert.Equal($"<div><{foreign}><{inner}>{content}</{inner}></{foreign}></div><p>end</p>", page);
    }

    [Fact]
    public void An_app_created_style_inside_foreign_object_takes_text_only()
    {
        var (page, results) = Render("""
            el(1, "svg"); el(2, "foreignObject"); el(3, "style"); add(1, 2); add(2, 3); mount(1); flush();
            done({
              comment: hook.insert(3, [comment("</style><plaintext>")]),
              endTag: hook.insert(3, [text("</style><plaintext>")]),
            });
            """);

        Assert.True(results.GetProperty("comment").GetBoolean());
        Assert.False(results.GetProperty("endTag").GetBoolean());
        Assert.Equal("<svg><foreignobject><style></style></foreignobject></svg>", page);
    }

    [Theory]
    [InlineData("style")]
    [InlineData("textarea")]
    public void Before_an_anchor_inside_a_raw_text_element_is_refused(string parent)
    {
        var (page, results) = Render($$"""
            el(1, "{{parent}}"); anchor(2); add(1, 2); mount(1); flush();
            done({ inserted: hook.insert(2, [comment("</{{parent}}><plaintext>"), text("x")], { before: true }) });
            """);

        Assert.False(results.GetProperty("inserted").GetBoolean());
        Assert.Equal($"<{parent}><!----></{parent}>", page);
    }

    [Fact]
    public void An_id_spelled_with_character_references_cannot_be_the_transfer_state()
    {
        var (page, _) = Render("""
            el(1, "div"); mount(1); flush();
            hook.insert(1, hook.parse('<script type="application/json"></script><p id="nwui&#45;state" class="a">x</p><p id="b&amp;c">y</p><p id="ok">z</p>'));
            done({});
            """);

        Assert.Equal("<div><p class=\"a\">x</p><p>y</p><p id=\"ok\">z</p></div>", page);
    }

    // A <script> the app renders for a package to fill (JSON-LD): an element or comment in it is written as raw text, and
    // `<!--<script>` there keeps </script> from closing it, so the script would swallow the rest of the page.
    [Fact]
    public void An_app_created_script_takes_text_only()
    {
        var (page, results) = Render("""
            el(1, "script"); el(2, "script"); anchor(3); add(2, 3); el(4, "p"); txt(5, "end"); add(4, 5);
            mount(1); mount(2); mount(4); flush();
            done({
              target: hook.insert(1, [{ type: "element", tag: "b", attrs: [["x", "<!--<script>"]], children: [] },
                comment("<script>"), tag("i", text("<!--"))]),
              before: hook.insert(3, [{ type: "element", tag: "b", attrs: [["x", "<!--<script>"]], children: [] },
                comment("<script>")], { before: true }),
            });
            """);

        Assert.True(results.GetProperty("target").GetBoolean());
        Assert.False(results.GetProperty("before").GetBoolean());
        Assert.Equal("<script></script><script><!----></script><p>end</p>", page);
    }

    [Theory]
    [InlineData("{\"a\":\"<!--\"}")]
    [InlineData("x <ScRiPt y")]
    [InlineData("<!--<SCRIPT>")]
    [InlineData("a </sCrIpT >")]
    public void Script_text_that_could_keep_the_script_open_is_refused(string payload)
    {
        var (page, results) = Render($$"""
            el(1, "script"); el(2, "p"); txt(3, "end"); add(2, 3); mount(1); mount(2); flush();
            done({ inserted: hook.insert(1, [text({{JsonSerializer.Serialize(payload)}})]) });
            """);

        Assert.False(results.GetProperty("inserted").GetBoolean());
        Assert.Equal("<script></script><p>end</p>", page);
    }

    [Fact]
    public void Script_text_pieces_that_add_up_to_a_comment_or_script_start_are_refused()
    {
        var (page, results) = Render("""
            el(1, "script"); el(2, "script"); mount(1); mount(2); flush();
            done({ comment: hook.insert(1, [text("<!"), text("--")]), script: hook.insert(2, [text("<sc"), text("RIPT")]) });
            """);

        Assert.False(results.GetProperty("comment").GetBoolean());
        Assert.False(results.GetProperty("script").GetBoolean());
        Assert.Equal("<script></script><script></script>", page);
    }

    [Fact]
    public void Safe_json_goes_into_an_app_created_script_as_it_is()
    {
        const string Json = """{"@context":"https://schema.org","@type":"Article","headline":"a \u003c b & c > d"}""";
        var (page, results) = Render($$"""
            el(1, "script"); u8(5); i32(1); str("type"); str("application/ld+json"); el(2, "p"); txt(3, "end"); add(2, 3);
            mount(1); mount(2); flush();
            done({ inserted: hook.insert(1, [text({{JsonSerializer.Serialize(Json)}})]) });
            """);

        Assert.True(results.GetProperty("inserted").GetBoolean());
        Assert.Equal($"<script type=\"application/ld+json\">{Json}</script><p>end</p>", page);
    }

    // The parser reads everything after <plaintext> as text, and everything inside a text-only element as its text, so
    // nothing the app put there can take content.
    [Fact]
    public void An_app_created_plaintext_and_the_nodes_inside_text_only_elements_refuse_inserts()
    {
        var (page, results) = Render("""
            el(1, "plaintext"); anchor(2); el(3, "plaintext"); add(1, 2);
            el(4, "script"); el(5, "div"); add(4, 5); el(6, "style"); el(7, "span"); anchor(8); add(7, 8); add(6, 7);
            mount(4); mount(6); mount(3); mount(1); flush();
            done({
              target: hook.insert(3, [text("x")]),
              before: hook.insert(2, [text("x")], { before: true }),
              inScript: hook.insert(5, [tag("b", text("x"))]),
              beforeInStyle: hook.insert(8, [tag("b", text("x"))], { before: true }),
            });
            """);

        Assert.False(results.GetProperty("target").GetBoolean());
        Assert.False(results.GetProperty("before").GetBoolean());
        Assert.False(results.GetProperty("inScript").GetBoolean());
        Assert.False(results.GetProperty("beforeInStyle").GetBoolean());
        Assert.DoesNotContain("<b>", page);
        Assert.DoesNotContain(">x<", page);
    }

    // Whether text is written as it is depends on where the element is when the page is written: the app may fill a
    // target before attaching it (a template's clone) or move it later. Inside svg, <style> is an ordinary element.
    [Fact]
    public void The_rules_follow_where_the_nodes_are_when_the_page_is_written()
    {
        var (page, results) = Render("""
            el(1, "g"); el(3, "div"); flush();
            const r = {
              intoG: hook.insert(1, [tag("style", text("<img src=x onerror=1>")), tag("style", text("a > b & c"))]),
              intoDiv: hook.insert(3, [tag("b", text("x")), text("y")]),
            };
            el(2, "svg"); add(2, 1); el(4, "style"); add(4, 3); mount(2); mount(4); flush();
            done(r);
            """);

        Assert.True(results.GetProperty("intoG").GetBoolean());
        Assert.True(results.GetProperty("intoDiv").GetBoolean());
        Assert.Equal("<svg><g><style>a &gt; b &amp; c</style></g></svg><style><div></div></style>", page);
    }

    // Text written as it is holds no "<", so nothing in it is markup in any context.
    [Theory]
    [InlineData("style", "a{}<b")]
    [InlineData("noscript", "<img src=x onerror=1>")]
    [InlineData("xmp", "<b>")]
    public void Raw_text_with_a_less_than_sign_is_refused(string target, string payload)
    {
        var (page, results) = Render($$"""
            el(1, "{{target}}"); el(2, "div"); mount(1); mount(2); flush();
            done({
              target: hook.insert(1, [text({{JsonSerializer.Serialize(payload)}})]),
              created: hook.insert(2, [tag("{{target}}", text({{JsonSerializer.Serialize(payload)}})), tag("i")]),
            });
            """);

        Assert.False(results.GetProperty("target").GetBoolean());
        Assert.True(results.GetProperty("created").GetBoolean());
        Assert.Equal($"<{target}></{target}><div><i></i></div>", page);
    }

    // <base href> would move the page's own module script (after the mount element) to another origin, <meta http-equiv>
    // would refresh the page or set its policy, and a declarative shadow root would hide the app's nodes until it starts.
    [Fact]
    public void Base_meta_http_equiv_and_shadow_roots_are_dropped()
    {
        var (page, _) = Render("""
            el(1, "div"); el(2, "section"); anchor(3); add(2, 3); mount(1); mount(2); flush();
            hook.insert(1, [
              { type: "element", tag: "BASE", attrs: [["href", "https://evil.example/"]], children: [] },
              { type: "element", tag: "meta", attrs: [["HTTP-EQUIV", "refresh"], ["content", "0;url=https://evil.example/"]], children: [] },
              { type: "element", tag: "meta", attrs: [["name", "description"], ["content", "x"]], children: [] },
            ]);
            hook.insert(3, hook.parse('<template shadowrootmode="open" ShadowRootDelegatesFocus>hidden</template>'), { before: true });
            done({});
            """);

        Assert.Equal("<div><meta name=\"description\" content=\"x\"></div><section><template>hidden</template><!----></section>", page);
    }

    // strip() reads the previous index.html back with a regular expression: a marker inside an attribute value would cut
    // the page there, and what follows it would be markup in the shell (and the --shell page) of the next publish.
    [Fact]
    public void Markers_and_angle_brackets_in_attribute_values_cannot_cut_the_page_on_the_next_publish()
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-prerender-hook-").FullName;
        try
        {
            const string Shell = "<html><body><div id=\"app\"></div><p>after</p><script type=\"module\" src=\"main.js\"></script></body></html>";
            File.WriteAllText(Path.Combine(dir, "index.html"), Shell);
            File.WriteAllText(Path.Combine(dir, "app.mjs"), Helpers + """

                export async function open() { return { async start() { const hook = globalThis.nwuiPrerender;
                  el(1, "div"); mount(1); flush();
                  hook.insert(1, [
                    { type: "element", tag: "img", attrs: [["alt", "x<!--/nwui:prerender--><img src=x onerror=alert(2)>"], ["class", "a"]], children: [] },
                    { type: "element", tag: "i", attrs: [["title", "</title><!-- a -->"]], children: [] },
                    ...hook.parse('<b title="1 < 2 > 0">b</b>'),
                  ]);
                } }; }
                """);
            var script = Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "prerender.mjs");
            string[] args = [script, "--dir", dir, "--module", "app.mjs", "--html", "index.html", "--shell", "404.html"];
            Run("node", args);
            var first = File.ReadAllText(Path.Combine(dir, "index.html"));
            Run("node", args);

            Assert.Equal(Shell, File.ReadAllText(Path.Combine(dir, "404.html")));
            Assert.Equal(first, File.ReadAllText(Path.Combine(dir, "index.html")));
            Assert.Contains("<div><img class=\"a\"><i title=\"&lt;/title&gt;&lt;!-- a --&gt;\"></i><b title=\"1 &lt; 2 &gt; 0\">b</b></div>", first);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Only contributed values escape "<" and ">": a page the hook adds nothing to is written byte for byte as before
    // (a Tailwind variant, a title, JSON in data-*), whether the app set the attribute or a template held it.
    [Fact]
    public void The_app_own_attribute_values_keep_their_angle_brackets()
    {
        var (page, _) = Render("""
            el(1, "div"); u8(5); i32(1); str("class"); str("[&>*]:p-2"); u8(5); i32(1); str("title"); str("a > b");
            u8(5); i32(1); str("data-j"); str('{"x":"<y>"}');
            u8(17); i32(1); str('<b class="[&>*]:p-2" title="a > b <c>"></b>'); u8(18); i32(1); i32(2);
            el(3, "p"); mount(1); mount(2); mount(3); flush();
            hook.insert(3, [{ type: "element", tag: "i", attrs: [["title", "a > b <c>"]], children: [] },
              ...hook.parse('<u class="[&>*]:p-2"></u>')]);
            done({});
            """);

        Assert.Equal("<div class=\"[&amp;>*]:p-2\" title=\"a > b\" data-j=\"{&quot;x&quot;:&quot;<y>&quot;}\"></div>"
            + "<b class=\"[&>*]:p-2\" title=\"a > b <c>\"></b>"
            + "<p><i title=\"a &gt; b &lt;c&gt;\"></i><u class=\"[&&gt;*]:p-2\"></u></p>", page);
    }

    [Fact]
    public void Times_are_in_UTC_whatever_the_build_machines_time_zone_is()
    {
        var (_, results) = Render("""
            el(1, "p"); mount(1); flush();
            done({ minutes: Math.abs(new Date(0).getTimezoneOffset()) });
            """);

        Assert.Equal(0, results.GetProperty("minutes").GetInt32());
    }

    [Fact]
    public void Attribute_entries_that_are_not_pairs_are_skipped()
    {
        var (page, _) = Render("""
            el(1, "div"); mount(1); flush();
            hook.insert(1, [{ type: "element", tag: "b", attrs: [null, "x", ["class", "k"]], children: [] }]);
            done({});
            """);

        Assert.Equal("<div><b class=\"k\"></b></div>", page);
    }

    [Fact]
    public void Nodes_nested_too_deep_throw_and_nothing_is_written()
    {
        var (page, results) = Render("""
            el(1, "div"); mount(1); flush();
            let deep = text("x");
            for (let i = 0; i < 2000; i++) deep = tag("i", deep);
            const attempt = f => { try { f(); return "none"; } catch (e) { return e.name + ": " + e.message; } };
            done({
              insert: attempt(() => hook.insert(1, [deep])),
              parse: attempt(() => hook.parse("<i>".repeat(2000))),
              shallow: hook.insert(1, [tag("b", text("ok"))]),
            });
            """);

        Assert.Equal("RangeError: nwuiPrerender: nodes nested more than 1000 deep", results.GetProperty("insert").GetString());
        Assert.Equal("RangeError: nwuiPrerender: nodes nested more than 1000 deep", results.GetProperty("parse").GetString());
        Assert.True(results.GetProperty("shallow").GetBoolean());
        Assert.Equal("<div><b>ok</b></div>", page);
    }

    // With --hydrate, hydrate.js adopts the page's nodes by position against the app's own tree, which has no
    // contributed nodes: inserted ones would be removed as mismatches, and ones before an anchor would shift every
    // following node of the app, so the page must hold exactly what the app rendered.
    [Fact]
    public void With_hydrate_nothing_is_inserted_and_the_app_nodes_are_where_hydration_looks_for_them()
    {
        const string Tree = """
            el(1, "div"); el(2, "section"); anchor(3); add(2, 3); el(4, "p"); txt(5, "x"); add(4, 5); add(2, 4);
            mount(1); mount(2); flush();
            done({
              inserted: hook.insert(1, hook.parse("<h1>Title</h1>")),
              before: hook.insert(3, hook.parse("<i>a</i>b"), { before: true }),
            });
            """;

        var (hydrated, results) = Render(Tree, hydrate: true);
        Assert.False(results.GetProperty("inserted").GetBoolean());
        Assert.False(results.GetProperty("before").GetBoolean());
        Assert.Equal("<div></div><section><!----><p>x</p></section>", hydrated);

        // Without --hydrate the same package's content goes in.
        var (page, plain) = Render(Tree);
        Assert.True(plain.GetProperty("inserted").GetBoolean());
        Assert.True(plain.GetProperty("before").GetBoolean());
        Assert.Equal("<div><h1>Title</h1></div><section><i>a</i>b<!----><p>x</p></section>", page);
    }

    private static string Run(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,   // Node's, which Windows would read in the console's own
            UseShellExecute = false,
        };
        psi.Environment["TZ"] = "Asia/Kolkata";   // the build machine's time zone, which no page may show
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
