using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetWasm.UI.AspNetCore;

namespace NetWasm.UI.Tests;

/// <summary><c>MapNetWasmUI</c> sends the client files a publish compressed to the browsers that accept them.</summary>
public sealed class PrecompressedFilesTests : IAsyncLifetime
{
    private static readonly string Script = string.Concat(Enumerable.Repeat("export const value = 'text';\n", 200));
    private const string Versioned = "/v/0123456789abcdef/";
    private readonly string folder = Directory.CreateTempSubdirectory("nwui-precompressed-").FullName;
    private WebApplication app = null!;
    private HttpClient client = null!;
    private FileStream locked = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(folder, "browser"));
        File.WriteAllText(Path.Combine(folder, "index.html"), "<html><body>home</body></html>");
        File.WriteAllText(Path.Combine(folder, "plain.mjs"), Script);
        File.WriteAllText(Path.Combine(folder, "browser", "app.mjs"), Script);
        Compress("browser/app.mjs.br", Script);
        Directory.CreateDirectory(Path.Combine(folder, Versioned[1..], "nwui.pages"));
        File.WriteAllText(Path.Combine(folder, Versioned[1..], "app.mjs"), Script);
        Compress(Versioned[1..] + "app.mjs.br", Script);
        File.WriteAllText(Path.Combine(folder, Versioned[1..], "nwui.pages", "index.html.nwuipage"), "a page");
        File.WriteAllText(Path.Combine(folder, "nwui.recover.js"), Script);
        Compress("nwui.recover.js.br", Script);
        File.WriteAllText(Path.Combine(folder, "browser", "nwui.recover.js"), Script);
        File.WriteAllText(Path.Combine(folder, "nwui.version.txt"), "0123456789abcdef");
        Compress("stray.txt.br", "no file of this name without .br");
        File.WriteAllText(Path.Combine(folder, "changed.mjs"), Script);
        Compress("changed.mjs.br", Script.Replace("text", "old!", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(folder, "longer.mjs"), Script);
        Compress("longer.mjs.br", Script + "more");
        File.WriteAllText(Path.Combine(folder, "shorter.mjs"), Script);
        Compress("shorter.mjs.br", Script[..100]);
        File.WriteAllText(Path.Combine(folder, "broken.mjs"), Script);
        File.WriteAllText(Path.Combine(folder, "broken.mjs.br"), "not Brotli at all, just text");
        File.WriteAllText(Path.Combine(folder, "locked.mjs"), Script);
        Compress("locked.mjs.br", Script);
        locked = new FileStream(Path.Combine(folder, "locked.mjs.br"), FileMode.Open, FileAccess.Read, FileShare.None);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddResponseCompression(o => o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Append("text/javascript"));
        app = builder.Build();
        app.UseResponseCompression();
        app.MapNetWasmUI(folder);
        await app.StartAsync();
        client = app.GetTestClient();
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip, deflate, br, zstd")]
    [InlineData("gzip;q=1.0, BR;q=0.5")]
    public async Task A_browser_that_accepts_Brotli_gets_the_compressed_file_as_it_is(string accept)
    {
        using var response = await Get("/browser/app.mjs", accept);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["br"], response.Content.Headers.ContentEncoding);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.True(response.Headers.CacheControl!.NoCache);
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "browser", "app.mjs.br")), body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("br;q=0")]
    [InlineData("identity")]
    public async Task Any_other_client_gets_the_file_itself(string? accept)
    {
        using var response = await Get("/browser/app.mjs", accept);

        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Equal(Script, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_file_without_a_compressed_one_and_a_range_work_as_before()
    {
        using var plain = await Get("/plain.mjs", "gzip");
        Assert.Equal(["gzip"], plain.Content.Headers.ContentEncoding);

        using var range = await Get("/browser/app.mjs", "br", r => r.Headers.TryAddWithoutValidation("Range", "bytes=0-5"));
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal(Script[..6], await range.Content.ReadAsStringAsync());

        using var stray = await Get("/stray.txt", "br");
        Assert.Equal(HttpStatusCode.NotFound, stray.StatusCode);
    }

    [Theory]
    [InlineData("/changed.mjs")]
    [InlineData("/longer.mjs")]
    [InlineData("/shorter.mjs")]
    [InlineData("/broken.mjs")]
    [InlineData("/locked.mjs")]
    public async Task A_compressed_file_that_is_not_its_file_compressed_or_cannot_be_read_is_never_sent(string path)
    {
        // The identity form, so the response compression middleware doesn't hide which file was read.
        using var plain = await Get(path, null);
        Assert.Equal(Script, await plain.Content.ReadAsStringAsync());

        using var compressed = await Get(path, "br");
        using var body = new BrotliStream(await compressed.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        Assert.Equal(Script, await new StreamReader(body).ReadToEndAsync());
    }

    [Fact]
    public async Task The_two_forms_have_their_own_ETag_and_the_compressed_one_revalidates()
    {
        using var compressed = await Get("/browser/app.mjs", "br");
        using var plain = await Get("/browser/app.mjs", null);
        Assert.NotEqual(plain.Headers.ETag, compressed.Headers.ETag);

        using var again = await Get("/browser/app.mjs", "br", r => r.Headers.IfNoneMatch.Add(compressed.Headers.ETag!));
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
    }

    [Theory]
    [InlineData("br")]
    [InlineData(null)]
    public async Task A_versioned_file_is_kept_by_the_browser_and_a_missing_one_is_not(string? accept)
    {
        using var file = await Get(Versioned + "app.mjs", accept);
        Assert.True(file.Headers.CacheControl!.Public);
        Assert.Equal(TimeSpan.FromDays(365), file.Headers.CacheControl.MaxAge);
        Assert.Contains(file.Headers.CacheControl.Extensions, e => e.Name == "immutable");

        using var missing = await Get("/v/fedcba9876543210/app.mjs", accept);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.False(missing.Headers.Contains("Cache-Control"));

        using var page = await Get("/", accept);
        Assert.True(page.Headers.CacheControl!.NoCache);
    }

    [Theory]
    [InlineData("br")]
    [InlineData(null)]
    public async Task The_script_that_recovers_an_old_page_is_kept_for_a_day_and_no_other_file_beside_it(string? accept)
    {
        using var script = await Get("/nwui.recover.js", accept);
        Assert.Equal("public, max-age=86400", script.Headers.CacheControl!.ToString());

        foreach (var path in new[] { "/", "/index.html", "/plain.mjs", "/nwui.version.txt", "/browser/nwui.recover.js" })
        {
            using var other = await Get(path, accept);
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
            Assert.True(other.Headers.CacheControl is { NoCache: true, Public: false, MaxAge: null }, path);
        }
    }

    [Theory]
    [InlineData(Versioned + "app.mjs", "Range", "bytes=999999999-", HttpStatusCode.RequestedRangeNotSatisfiable)]
    [InlineData(Versioned + "app.mjs", "If-Match", "\"other\"", HttpStatusCode.PreconditionFailed)]
    [InlineData("/nwui.recover.js", "Range", "bytes=999999999-", HttpStatusCode.RequestedRangeNotSatisfiable)]
    public async Task An_error_about_a_file_browsers_keep_is_not_kept(string path, string header, string value, HttpStatusCode status)
    {
        using var response = await Get(path, null, r => r.Headers.TryAddWithoutValidation(header, value));
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { NoCache: true, Public: false, MaxAge: null });
    }

    [Fact]
    public async Task The_pages_kept_for_a_rollback_have_no_address()
    {
        using var response = await Get(Versioned + "nwui.pages/index.html.nwuipage", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private void Compress(string path, string text)
    {
        using var file = File.Create(Path.Combine(folder, path));
        using var brotli = new BrotliStream(file, CompressionLevel.SmallestSize);
        brotli.Write(Encoding.UTF8.GetBytes(text));
    }

    private Task<HttpResponseMessage> Get(string path, string? accept, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", accept);
        }

        configure?.Invoke(request);
        return client.SendAsync(request);
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
        await locked.DisposeAsync();
        Directory.Delete(folder, recursive: true);
    }
}
