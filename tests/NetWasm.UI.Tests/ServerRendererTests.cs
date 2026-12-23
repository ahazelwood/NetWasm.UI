using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class ServerRendererTests : IDisposable
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private enum Size
    {
        Small,
        Large,
    }

    public void Dispose()
    {
        SsrPage.Loader = _ => Task.FromResult("ada");
        TransferState.Reset();
    }

    [Fact]
    public async Task Renders_html_with_markers_for_text_the_parser_would_merge_or_drop()
    {
        var result = await ServerRenderer.RenderAsync(() => new SsrPage(), new ServerRenderOptions { Path = "/users/1?tab=a" });

        Assert.False(result.TimedOut);
        Assert.Equal(
            "<main class=\"page\">" +
            "<h1 title=\"Tom &amp; &quot;Jerry&quot; <3\">Tom &amp; \"Jerry\" &lt;3</h1>" +
            "<p class=\"pair\">a<!--nw-->b</p>" +
            "<p class=\"empty\"><!--nw--></p>" +
            "<ul><li>one</li><li>two</li><!----></ul>" +
            "<input value=\"Tom &amp; &quot;Jerry&quot; <3\">" +
            "<p class=\"path\">/users/1</p>" +
            "<p class=\"user\">ada</p>" +
            "</main>",
            result.Html);
    }

    [Fact]
    public async Task A_literal_on_a_component_prop_renders_as_its_type()
    {
        // The server and the browser run the same generated class, so hydration finds what the server wrote.
        var result = await ServerRenderer.RenderAsync(() => new LiteralMeter());

        Assert.Equal(
            "<section><div class=\"meter high\" data-level=\"5\"><b>hot</b>: <!--nw-->5<em>hot</em><!----><!----><i class=\"snap\">5</i></div></section>",
            result.Html);
    }

    [Fact]
    public async Task Waits_for_resources_and_writes_keyed_data_as_transfer_state()
    {
        SsrPage.Loader = async ct =>
        {
            await Task.Delay(20, ct);
            return "grace </script>";
        };

        var result = await ServerRenderer.RenderAsync(() => new SsrPage());

        Assert.Contains("<p class=\"user\">grace &lt;/script&gt;</p>", result.Html);
        Assert.Equal("{\"user\":\"grace \\u003c/script\\u003e\"}", result.State);
    }

    [Fact]
    public async Task Writes_the_loading_state_when_the_timeout_passes()
    {
        var never = new TaskCompletionSource<string>();
        SsrPage.Loader = _ => never.Task;

        var result = await ServerRenderer.RenderAsync(() => new SsrPage(), new ServerRenderOptions { Timeout = TimeSpan.FromMilliseconds(30) });

        Assert.True(result.TimedOut);
        Assert.Contains("<p class=\"user\">loading</p>", result.Html);
        Assert.Null(result.State);
    }

    [Fact]
    public async Task The_browser_app_starts_keyed_resources_from_the_transfer_state()
    {
        SsrPage.Loader = _ => Task.FromResult("from server");
        var result = await ServerRenderer.RenderAsync(() => new SsrPage());

        var calls = 0;
        SsrPage.Loader = _ =>
        {
            calls++;
            return new TaskCompletionSource<string>().Task;
        };
        TransferState.Load(result.State);
        using var r = TestRenderer.Render(new SsrPage());

        Assert.Equal("from server", r.Find("p.user").Text);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Generic_tags_without_type_arguments_render_on_the_server()
    {
        // An inferred tag is built by a generated generic method instead of `new`. The server must render it as the
        // client builds it, so a hydrating client adopts these nodes.
        var result = await ServerRenderer.RenderAsync(() => new InferHost());

        // The same text as the client's tests for InferHost show, so the inferred type arguments are the same.
        Assert.Equal(
            "<div><ul role=\"listbox\" aria-busy=\"false\">" +
            "<li aria-selected=\"false\"><b>Ada</b></li><li aria-selected=\"true\"><b>Bo</b></li><!----></ul>" +
            "<span class=\"pills\">1+2</span><span class=\"pills\">1,2</span><span class=\"pills\">1-2</span>" +
            "<span class=\"chosen\">c:Int32=5</span><span class=\"chosen\">Int32=5</span></div>",
            result.Html);
    }

    [Fact]
    public async Task OnMount_callbacks_and_timers_do_not_run_on_the_server()
    {
        var mounted = false;
        var fired = false;
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() =>
        {
            OnMount(() => mounted = true);
            After(0, () => fired = true);
            return P("static");
        }));

        await Task.Delay(20);
        Assert.Equal("<p>static</p>", result.Html);
        Assert.False(mounted);
        Assert.False(fired);
    }

    [Fact]
    public async Task Properties_become_attributes()
    {
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            Input(Attr("type", "checkbox"), Checked(() => true)),
            Textarea(Value("\nhi <b>")),
            Select(Value("b"), Option(Attr("value", "a"), "A"), Option(Attr("value", "b"), "B")))));

        Assert.Equal(
            "<div><input type=\"checkbox\" checked><textarea>\n\nhi &lt;b&gt;</textarea>" +
            "<select><option value=\"a\">A</option><option value=\"b\" selected>B</option></select></div>",
            result.Html);
    }

    [Fact]
    public async Task Bound_selects_write_their_selected_options_and_contenteditable_its_lines()
    {
        var one = new Signal<Size>(Size.Large);
        var many = new Signal<IReadOnlyList<string>>(new[] { "a", "c" });
        var text = new Signal<string>("one <b>\ntwo");
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            Select(Spread(Binding.BindSelect<Size>(one)), Option(Attr("value", "Small"), Attr("selected", "")), Option(Attr("value", "Large"))),
            Select(Attr("multiple", ""), Spread(Binding.BindMultiple(many)),
                El("optgroup", Option(Attr("value", "a"), "A"), Option(Attr("value", "b"), Attr("selected", ""), "B")),
                Option("c")),
            Div(Attr("contenteditable", ""), Spread(Binding.BindText(text))))));

        Assert.Equal(
            "<div><select><option value=\"Small\"></option><option value=\"Large\" selected></option></select>" +
            "<select multiple><optgroup><option value=\"a\" selected>A</option><option value=\"b\">B</option></optgroup>" +
            "<option selected>c</option></select>" +
            "<div contenteditable>one &lt;b&gt;<br>two</div></div>",
            result.Html);
    }

    [Fact]
    public async Task Bound_file_inputs_and_a_DropZone_render_as_markup()
    {
        var one = new Signal<BrowserFile?>(null);
        var many = new Signal<IReadOnlyList<BrowserFile>>(Array.Empty<BrowserFile>());
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            Input(Attr("type", "file"), Spread(Binding.BindFile(one))),
            Input(Attr("type", "file"), Attr("multiple", ""), Spread(Binding.BindFile(many))),
            new NetWasm.UI.Primitives.DropZone { Accept = "image/*", MaxFiles = 2 })));

        Assert.False(result.TimedOut);
        Assert.StartsWith("<div><input type=\"file\"><input type=\"file\" multiple>", result.Html);
        Assert.Contains("accept=\"image/*\"", result.Html);
    }

    [Fact]
    public async Task Renders_run_one_at_a_time()
    {
        var renders = Enumerable.Range(0, 4).Select(i => ServerRenderer.RenderAsync(() => new SsrPage { Title = "t" + i }));

        var results = await Task.WhenAll(renders);

        for (var i = 0; i < results.Length; i++)
        {
            Assert.Contains($"<h1 title=\"t{i}\">t{i}</h1>", results[i].Html);
        }
    }

    [Fact]
    public void InjectIntoPage_marks_the_mount_element_and_adds_the_state_before_the_body_end()
    {
        const string page = "<!DOCTYPE html><html><body><div id=\"app\"><div>Loading</div></div><script src=\"main.js\"></script></BODY></html>";

        var html = ServerRenderer.InjectIntoPage(page, new ServerRenderResultBuilder("<p>hi</p>", "{\"a\":\"1\"}").Build());

        var hydrate = html.IndexOf("<script>(function () {\n", StringComparison.Ordinal);
        Assert.True(hydrate > 0);
        Assert.Contains("globalThis.__nwuiHydrate = hydrate;", html);
        Assert.DoesNotContain("\n//", html);
        var scriptEnd = html.IndexOf("</script>", hydrate, StringComparison.Ordinal) + "</script>".Length;
        Assert.Equal(
            "<!DOCTYPE html><html><body><div id=\"app\" data-nwui-hydrate><p>hi</p></div><script src=\"main.js\"></script>" +
            "<script type=\"application/json\" id=\"nwui-state\">{\"a\":\"1\"}</script></BODY></html>",
            html.Remove(hydrate, scriptEnd - hydrate));
        Assert.Throws<ArgumentException>(() => ServerRenderer.InjectIntoPage(page, new ServerRenderResultBuilder("", null).Build(), "#missing"));
    }

    [Fact]
    public async Task Text_in_script_and_style_cannot_end_the_element()
    {
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            El("style", Text(() => "a{}</STYLE><script>x()</script>")),
            El("script", Text(() => "s = '<!--'; </Script >")))));

        Assert.Equal(
            "<div><style>a{}<\\/STYLE><script>x()</script></style><script>s = '<\\!--'; <\\/Script ></script></div>",
            result.Html);
    }

    [Fact]
    public async Task An_end_tag_split_across_text_nodes_cannot_end_the_element()
    {
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            El("style", Text(() => "a{}<"), Text(() => "/style><img src=x onerror=alert(1)>")),
            El("script", Text(() => "s = '<!-"), Text(() => "-'")))));

        Assert.Equal(
            "<div><style>a{}<\\/style><img src=x onerror=alert(1)></style><script>s = '<\\!--'</script></div>",
            result.Html);
    }

    [Fact]
    public async Task A_load_that_outlives_its_render_does_not_count_down_the_next()
    {
        var late = new TaskCompletionSource<string>();
        SsrPage.Loader = _ => late.Task;
        var first = await ServerRenderer.RenderAsync(() => new SsrPage(), new ServerRenderOptions { Timeout = TimeSpan.FromMilliseconds(30) });
        Assert.True(first.TimedOut);

        var slow = new TaskCompletionSource<string>();
        SsrPage.Loader = _ => slow.Task;
        var second = ServerRenderer.RenderAsync(() => new SsrPage());
        await Task.Delay(30);
        late.SetResult("late");
        await Task.Delay(30);
        Assert.False(second.IsCompleted);

        slow.SetResult("bob");
        var result = await second;
        Assert.False(result.TimedOut);
        Assert.Contains("<p class=\"user\">bob</p>", result.Html);
    }

    [Fact]
    public async Task A_render_that_does_not_get_its_turn_leaves_the_page_to_the_browser()
    {
        var never = new TaskCompletionSource<string>();
        SsrPage.Loader = _ => never.Task;
        var busy = ServerRenderer.RenderAsync(() => new SsrPage(), new ServerRenderOptions { Timeout = TimeSpan.FromMilliseconds(500) });

        var skipped = await ServerRenderer.RenderAsync(() => new SsrPage(), new ServerRenderOptions { QueueTimeout = TimeSpan.FromMilliseconds(20) });

        Assert.False(skipped.Rendered);
        const string page = "<body><div id=\"app\"></div></body>";
        Assert.Equal(page, ServerRenderer.InjectIntoPage(page, skipped));
        Assert.True((await busy).TimedOut);
    }

    [Fact]
    public async Task Hydration_data_is_kept_apart_from_keyed_resources_and_taken_only_while_the_first_root_mounts()
    {
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() =>
        {
            HydrationData.Record("k", "first");
            HydrationData.Record("k", "second");
            HydrationData.Record("unused", "x");
            HydrationData.Record("unused", "x");
            var manual = Resource.Create("$:k", _ => Task.FromResult("manual"), s => s, s => s);
            var plain = Resource.Create("k", _ => Task.FromResult("plain"), s => s, s => s);
            return P(Text(() => manual.Value + plain.Value + HydrationData.IsServerRendering));
        }));

        Assert.Equal("<p>manualplainTrue</p>", result.Html);
        Assert.Equal("{\"$:k\":\"first\",\"$:unused\":\"x\",\"$$:k\":\"manual\",\"k\":\"plain\"}", result.State);
        Assert.False(HydrationData.IsServerRendering);

        string? taken = null;
        var calls = 0;
        Resource<string>? late = null;
        using var r = TestRenderer.Hydrate(new Lambda(() =>
        {
            HydrationData.TryTake("k", out taken);
            Assert.False(HydrationData.TryTake("k", out _));
            var manual = Resource.Create("$:k", _ => { calls++; return Task.FromResult("loaded"); }, s => s, s => s);
            return P(Text(() => manual.Value!));
        }), result.State);

        Assert.Equal("first", taken);
        Assert.Equal("manual", r.Find("p").Text);
        Assert.Equal(0, calls);

        // After the first mount: query values are gone, values of keyed resources are still there.
        Assert.False(HydrationData.TryTake("unused", out _));
        using var scope = new Scope();
        scope.Run(() => late = Resource.Create("k", _ => { calls++; return Task.FromResult("loaded"); }, s => s, s => s));
        Assert.Equal("plain", late!.Value);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_load_tracker_holds_the_server_render_and_the_nearest_suspense()
    {
        var done = new TaskCompletionSource<string>();
        LoadTracker? tracker = null;
        var value = new Signal<string>("loading");
        var render = ServerRenderer.RenderAsync(() => new Lambda(() => Div(Suspense(
            () =>
            {
                tracker = LoadTracker.ForComponent();
                tracker.Begin();
                tracker.Begin();
                _ = done.Task.ContinueWith(t => Scheduler.Batch(() =>
                {
                    value.Value = t.Result;
                    tracker.End();
                    tracker.End();
                }), TaskScheduler.FromCurrentSynchronizationContext());
                return P(Text(() => value.Value));
            },
            () => Span("wait")))));

        await Task.Delay(30);
        Assert.False(render.IsCompleted);
        Assert.True(tracker!.IsLoading);
        done.SetResult("ready");

        var result = await render;
        Assert.False(result.TimedOut);
        Assert.Contains("<div><p>ready</p>", result.Html);
        Assert.False(tracker.IsLoading);
    }

    private sealed class ServerRenderResultBuilder(string html, string? state)
    {
        public ServerRenderResult Build() => new(html, state, timedOut: false);
    }
}
