using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;

namespace NetWasm.UI.ServerFunctions.Tests;

internal sealed record Price(int Id, long Cents);

/// <summary>Queries with HTTP caching, and the defaults they are compared with.</summary>
internal interface ICatalogApi : IServerContract
{
    [Query(HttpCache = HttpCacheMode.Public, MaxAge = 60)]
    Task<Price> PriceAsync(int id, CancellationToken cancellationToken);

    [Query(HttpCache = HttpCacheMode.Private, StaleTime = 10, CacheTime = 60)]
    Task<Price> MineAsync(int id, CancellationToken cancellationToken);

    [Query]
    Task<Price> PlainAsync(CancellationToken cancellationToken);

    [Command]
    Task<Price> BuyAsync(int id, CancellationToken cancellationToken);
}

internal sealed class CatalogApi : ICatalogApi
{
    public static long Cents { get; set; } = 100;

    public Task<Price> PriceAsync(int id, CancellationToken cancellationToken) =>
        id < 0 ? throw new ServerFunctionException(ServerFunctionError.NotFound, "No such item.") : Task.FromResult(new Price(id, Cents));

    public Task<Price> MineAsync(int id, CancellationToken cancellationToken) => Task.FromResult(new Price(id, Cents));

    public Task<Price> PlainAsync(CancellationToken cancellationToken) => Task.FromResult(new Price(0, Cents));

    public Task<Price> BuyAsync(int id, CancellationToken cancellationToken) => Task.FromResult(new Price(id, Cents));
}

/// <summary>HTTP caching: Cache-Control, strong ETags, 304 for If-None-Match and Vary, on both hosts.</summary>
public sealed class ServerCacheTests
{
    private static async Task<(Func<HttpRequestMessage, Task<HttpResponseMessage>> Send, IAsyncDisposable? Server)> Start(bool wasi)
    {
        CatalogApi.Cents = 100;
        if (wasi)
        {
            var host = new ServerFunctionHost();
            host.Add<ICatalogApi, CatalogApi>(static () => new CatalogApi(), static o => o.AllowAnonymous());
            return (async request => (await host.TryHandleAsync(request))!, null);
        }

        var server = await TestApp.StartAsync(configure: static s => s.AddServerService<ICatalogApi, CatalogApi>(static o => o.AllowAnonymous()));
        var http = server.Http();
        return (request => http.SendAsync(request), server);
    }

    private static HttpRequestMessage Get(string path, string? ifNoneMatch = null, bool messagePack = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri("http://localhost/"), path));
        if (ifNoneMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        }

        if (messagePack)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.msgpack"));
        }

        return request;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? string.Join(", ", values) : null;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cached_query_sends_Cache_Control_an_ETag_and_Vary_and_answers_a_matching_If_None_Match_with_304(bool wasi)
    {
        var (send, server) = await Start(wasi);
        await using var _ = server;

        using var first = await send(Get("/api/fn/catalog-api.price?id=7"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("public, max-age=60", Header(first, "Cache-Control"));
        Assert.Equal("Accept", Header(first, "Vary"));
        var tag = Header(first, "ETag");
        Assert.NotNull(tag);
        Assert.Matches("^\"[0-9a-f]{32}\"$", tag);
        Assert.Contains("\"cents\":100", await first.Content.ReadAsStringAsync());

        // The same body has the same tag; another body another.
        using (var again = await send(Get("/api/fn/catalog-api.price?id=7")))
        {
            Assert.Equal(tag, Header(again, "ETag"));
        }

        using (var other = await send(Get("/api/fn/catalog-api.price?id=8")))
        {
            Assert.NotEqual(tag, Header(other, "ETag"));
        }

        foreach (var match in new[] { tag, "W/" + tag, "\"nope\", " + tag, "*" })
        {
            using var notModified = await send(Get("/api/fn/catalog-api.price?id=7", match));
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
            Assert.Equal(tag, Header(notModified, "ETag"));
            Assert.Equal("public, max-age=60", Header(notModified, "Cache-Control"));
            Assert.Empty(await notModified.Content.ReadAsByteArrayAsync());
        }

        using (var stale = await send(Get("/api/fn/catalog-api.price?id=7", "\"0123\"")))
        {
            Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        }

        // A changed result gets a new tag, so the old one no longer matches.
        CatalogApi.Cents = 120;
        using (var changed = await send(Get("/api/fn/catalog-api.price?id=7", tag)))
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            Assert.NotEqual(tag, Header(changed, "ETag"));
            Assert.Contains("\"cents\":120", await changed.Content.ReadAsStringAsync());
        }

        // MessagePack is another body with its own tag.
        using (var packed = await send(Get("/api/fn/catalog-api.price?id=7", tag, messagePack: true)))
        {
            Assert.Equal(HttpStatusCode.OK, packed.StatusCode);
            Assert.Equal("application/vnd.msgpack", packed.Content.Headers.ContentType!.MediaType);
            Assert.NotEqual(tag, Header(packed, "ETag"));
        }

        using var mine = await send(Get("/api/fn/catalog-api.mine?id=1"));
        Assert.Equal("private, max-age=0", Header(mine, "Cache-Control"));
        Assert.NotNull(Header(mine, "ETag"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plain_queries_commands_and_errors_are_not_stored(bool wasi)
    {
        var (send, server) = await Start(wasi);
        await using var _ = server;

        using var plain = await send(Get("/api/fn/catalog-api.plain"));
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal("no-store", Header(plain, "Cache-Control"));
        Assert.Equal("Accept", Header(plain, "Vary"));
        Assert.Null(Header(plain, "ETag"));

        using var failed = await send(Get("/api/fn/catalog-api.price?id=-1"));
        Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);
        Assert.Equal("no-store", Header(failed, "Cache-Control"));
        Assert.Null(Header(failed, "ETag"));

        using var buy = new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/fn/catalog-api.buy")
        {
            Content = new StringContent("{\"id\":1}", System.Text.Encoding.UTF8, "application/json"),
        };
        buy.Headers.Add(ServerOperation.SignatureHeader, CatalogApiOperations.BuyAsync.Signature);
        using var bought = await send(buy);
        Assert.Equal(HttpStatusCode.OK, bought.StatusCode);
        Assert.Equal("no-store", Header(bought, "Cache-Control"));
        Assert.Null(Header(bought, "ETag"));
    }

    [Fact]
    public void Public_caching_needs_a_contract_that_allows_anonymous_callers()
    {
        // A method group hides the options from the build-time check (NWUI212), so the registration check runs.
        Action<ServerServiceOptions> signedIn = Authenticated;
        var host = new ServerFunctionHost();
        var error = Assert.Throws<InvalidOperationException>(() => host.Add<ICatalogApi, CatalogApi>(static () => new CatalogApi(), signedIn));
        Assert.Contains("NWUI212", error.Message);
        Assert.Contains("catalog-api.price", error.Message);

        static void Authenticated(ServerServiceOptions options) => options.RequireAuthorization();
    }
}
