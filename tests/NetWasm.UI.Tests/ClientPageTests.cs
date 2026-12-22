using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetWasm.UI.AspNetCore;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>MapNetWasmUI</c> reads a client page once (issue #214): <see cref="ClientPage"/> writes the bytes the per-request
/// string composition wrote (path base, render, scripts, reload tag) with their exact length, and the endpoint reads
/// the page again only after the dev server republished the client.
/// </summary>
public class ClientPageTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    public static TheoryData<string> Pages =>
    [
        "<!doctype html><html><head><base href=\"/\" /></head><body><div id=\"app\"><p>loading</p></div></body></html>",
        "<!doctype html><html><body><div id=\"app\"></div></body></html>",
        "<html><body><div id=\"app\"><base href=\"/\"></div></body></html>",
        "<html><head><base href=\"/\"></head><body><div id=\"app\" /><p>after</p></body></html>",
        "<html><head><base href=\"/\"></head><div id=\"app\"></div>",
        "<HTML><BODY><div id=\"app\"></div></BODY></HTML>",
        "<html><body><div id=\"app\"></div></body><!-- </body > --></body></html>",
        "<html><head><base href=\"/\"><title>Väder ☀</title></head><body><div class=\"x\" id=\"app\" data-x=\"å\">ö</div><footer>©</footer></body></html>",
        "<html><body><main id=\"app\"></main></body><script>x</script></html>",
        "<html><body><p>no mount</p></body></html>",
        "<html><body><div id=\"app\"></div></body></html><!-- </body> -->",
        "<html><head><title>Shop</title><base href=\"/\"></head><body><div id=\"app\"></div></body></html>",
        "<html><head><TITLE>Say \"hi\" &amp; wave</TITLE></head><body><div id=\"app\"></div></body></html>",
        "<html><body><div id=\"app\"><title>inside</title></div></body></html>",
        "<html><head><title><base href=\"/\"></title></head><body><div id=\"app\"></div></body></html>",
        "<html><head><title>unclosed</head><body><div id=\"app\"></div></body></html>",
        "",
    ];

    public static IEnumerable<object?[]> Results()
    {
        yield return [null];
        yield return [new ServerRenderResult("", null, timedOut: false, rendered: false)];
        yield return [new ServerRenderResult("<p class=\"user\">ada</p>", null, timedOut: false)];
        yield return [new ServerRenderResult("<p>u</p>", null, timedOut: false, title: "User <42> & \"co\" ✓")];
        yield return [new ServerRenderResult("<p>u</p>", "{}", timedOut: false, title: "")];
        yield return [new ServerRenderResult("<p>Åsa ✓</p></body>", "{\"user\":\"\\u003C/body\\u003E å\"}", timedOut: true)];
        // Larger than a block of the response, with pairs and lone surrogates across the block edges.
        yield return [new ServerRenderResult(string.Concat(Enumerable.Repeat("<p>a😀ö</p>", 2000)) + "\ud800x", "{\"rows\":\"" + new string('å', 5000) + "\"}", timedOut: false)];
    }

    public static IEnumerable<object?[]> Matrix()
    {
        foreach (var page in Pages)
        {
            foreach (var result in Results())
            {
                foreach (var pathBase in new[] { "", "/app", "/weather app" })
                {
                    foreach (var reload in new[] { false, true })
                    {
                        yield return [page, result[0], pathBase, reload];
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task A_page_writes_what_the_string_composition_wrote(string html, ServerRenderResult? result, string pathBase, bool reload)
    {
        string expected;
        try
        {
            expected = NetWasmUIWebApplicationExtensions.WithPathBase(html, new PathString(pathBase));
            if (result is not null)
            {
                expected = ServerRenderer.InjectIntoPage(expected, result);
            }

            if (reload)
            {
                expected = ClientDevServer.InjectReloadClient(expected);
            }
        }
        catch (ArgumentException e)
        {
            // A page without its mount element fails the render the same way.
            var page = new ClientPage(html, reload, version: 0);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => page.WriteAsync(Context(pathBase).Context, result));
            Assert.Equal(e.Message, error.Message);
            return;
        }

        var (context, body) = Context(pathBase);
        await new ClientPage(html, reload, version: 0).WriteAsync(context, result);

        // Lone surrogates go out as U+FFFD, as Response.WriteAsync(string) wrote them.
        Assert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(expected)), Encoding.UTF8.GetString(body.ToArray()));
        Assert.True(context.Response.ContentLength is null || context.Response.ContentLength == body.Length);
        Assert.Equal("text/html; charset=utf-8", context.Response.ContentType);
        Assert.Equal("private, no-cache", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task The_shell_sends_its_length_and_a_render_is_chunked()
    {
        const string Html = "<html><head><base href=\"/\"></head><body><div id=\"app\"></div></body></html>";
        var page = new ClientPage(Html, reload: false, version: 0);
        var result = new ServerRenderResult("<p>å</p>", "{}", timedOut: false);

        var (rendered, _) = Context("/app");
        await page.WriteAsync(rendered, result);
        Assert.Null(rendered.Response.ContentLength);

        var (shell, shellBody) = Context("");
        await page.WriteAsync(shell, null);
        Assert.Equal(Html.Length, shell.Response.ContentLength);
        Assert.Equal(Html, Encoding.UTF8.GetString(shellBody.ToArray()));

        var (based, basedBody) = Context("/å");
        await page.WriteAsync(based, null);
        Assert.Equal(basedBody.Length, based.Response.ContentLength);
    }

    [Fact]
    public async Task The_endpoint_reads_the_page_once_and_again_after_the_dev_server_republished_the_client()
    {
        var folder = Directory.CreateTempSubdirectory("nwui-client-page-").FullName;
        try
        {
            var shell = Path.Combine(folder, "shell.html");
            File.WriteAllText(shell, "<html><body><div id=\"app\"></div><p>v1</p></body></html>");
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddNetWasmUI();
            await using var app = builder.Build();
            using var dev = new ClientDevServer(new ClientDevSettings("server.csproj", "client.csproj", folder, "Debug"), NullLogger.Instance);
            ((IApplicationBuilder)app).Properties[ClientDevServer.PropertyKey] = dev;
            app.MapNetWasmUI(() => new Lambda(() => P("hi")), folder);
            await app.StartAsync();
            using var client = app.GetTestClient();

            var first = await client.GetStringAsync("/").WaitAsync(Guard);
            Assert.Contains("<p>v1</p>", first);
            Assert.Contains("<div id=\"app\" data-nwui-hydrate><p>hi</p></div>", first);
            Assert.Contains(ClientDevServer.ReloadTag + "</body>", first);

            // Not read per request: an edit shows once the client was published again.
            File.WriteAllText(shell, "<html><body><div id=\"app\"></div><p>v2</p></body></html>");
            Assert.Contains("<p>v1</p>", await client.GetStringAsync("/").WaitAsync(Guard));

            dev.Republished();
            var second = await client.GetStringAsync("/").WaitAsync(Guard);
            Assert.Contains("<p>v2</p>", second);
            Assert.Contains(ClientDevServer.ReloadTag + "</body>", second);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Static_pages_are_cached_per_file_and_still_fall_back_per_route()
    {
        var folder = Directory.CreateTempSubdirectory("nwui-client-pages-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "index.html"), "<html><body>home</body></html>");
            File.WriteAllText(Path.Combine(folder, "about.html"), "<html><body>about</body></html>");
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            await using var app = builder.Build();
            app.MapNetWasmUI(folder);
            await app.StartAsync();
            using var client = app.GetTestClient();

            Assert.Equal("<html><body>home</body></html>", await client.GetStringAsync("/").WaitAsync(Guard));
            Assert.Equal("<html><body>about</body></html>", await client.GetStringAsync("/about").WaitAsync(Guard));
            Assert.Equal("<html><body>home</body></html>", await client.GetStringAsync("/missing").WaitAsync(Guard));

            // A page added later is found (the file lookup stays per request); a cached one is not read again.
            File.WriteAllText(Path.Combine(folder, "404.html"), "<html><body>not found</body></html>");
            File.WriteAllText(Path.Combine(folder, "about.html"), "<html><body>changed</body></html>");
            Assert.Equal("<html><body>not found</body></html>", await client.GetStringAsync("/missing").WaitAsync(Guard));
            Assert.Equal("<html><body>about</body></html>", await client.GetStringAsync("/about").WaitAsync(Guard));

            File.Delete(Path.Combine(folder, "404.html"));
            File.Delete(Path.Combine(folder, "index.html"));
            using var missing = await client.GetAsync("/missing").WaitAsync(Guard);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static (HttpContext Context, MemoryStream Body) Context(string pathBase)
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext();
        context.Request.PathBase = new PathString(pathBase);
        context.Response.Body = body;
        return (context, body);
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }
}
