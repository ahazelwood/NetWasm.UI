using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetWasm.UI.ServerFunctions;
using StackExchange.Redis;

namespace NetWasm.UI.Redis.Tests;

public interface IPaymentsApi : IServerContract
{
    [Command(Idempotent = true)]
    Task<int> PayAsync(int amount, CancellationToken ct);
}

public sealed class Payments
{
    public int Runs;

    public TaskCompletionSource Entered { get; } = new();

    public TaskCompletionSource Release { get; } = new();
}

public sealed class PaymentsApi(Payments payments) : IPaymentsApi
{
    public async Task<int> PayAsync(int amount, CancellationToken ct)
    {
        payments.Entered.TrySetResult();
        await payments.Release.Task.WaitAsync(ct);
        return (Interlocked.Increment(ref payments.Runs) * 1000) + amount;
    }
}

[Collection("redis")]
public sealed class RedisServerIdempotencyStoreTests(TestRedis redis)
{
    private static readonly CancellationToken None = CancellationToken.None;
    private readonly string prefix = TestRedis.NewPrefix();

    [RedisFact]
    public async Task One_of_many_concurrent_requests_claims_a_key_and_the_others_see_it_running()
    {
        RedisServerIdempotencyStore[] stores = [Store(), Store()];
        var key = Key();
        var claims = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => stores[i % 2].TryBeginAsync(key, -42, None).AsTask()));

        Assert.Single(claims, static c => c.Token is not null);
        foreach (var claim in claims.Where(static c => c.Token is null))
        {
            Assert.Equal(-42, claim.Entry!.Fingerprint);
            Assert.Null(claim.Entry.Response);
        }
    }

    [RedisFact]
    public async Task A_response_is_replayed_unchanged_and_a_released_key_can_be_claimed_again()
    {
        var store = Store();
        var key = Key();
        byte[] body = [0, 1, 255, 13, 10, 0];
        await store.CompleteAsync(key, await ClaimAsync(store, key, long.MinValue), new ServerStoredResponse(201, "application/vnd.msgpack", body), None);

        var entry = (await Store().TryBeginAsync(key, 1, None)).Entry!;
        Assert.Equal(long.MinValue, entry.Fingerprint);
        Assert.Equal(201, entry.Response!.StatusCode);
        Assert.Equal("application/vnd.msgpack", entry.Response.ContentType);
        Assert.Equal(body, entry.Response.Body.ToArray());

        var empty = Key();
        await store.CompleteAsync(empty, await ClaimAsync(store, empty), new ServerStoredResponse(204, null, default), None);
        var response = (await store.TryBeginAsync(empty, 1, None)).Entry!.Response!;
        Assert.Equal(204, response.StatusCode);
        Assert.Null(response.ContentType);
        Assert.Equal(0, response.Body.Length);

        var failed = Key();
        await store.ReleaseAsync(failed, await ClaimAsync(store, failed), None);
        await ClaimAsync(store, failed);
    }

    [RedisFact]
    public async Task A_command_that_outlived_its_claim_does_not_touch_the_claim_of_its_retry()
    {
        var brief = Store(TimeSpan.FromMilliseconds(100));
        var store = Store();
        var key = Key();
        var first = await ClaimAsync(brief, key);
        await Task.Delay(300);

        // Nobody has claimed it again: a late response must not come back without an expiry either.
        await brief.CompleteAsync(key, first, new ServerStoredResponse(200, null, default), None);
        var second = await ClaimAsync(store, key);

        await store.ReleaseAsync(key, first, None);
        await store.CompleteAsync(key, first, new ServerStoredResponse(200, null, "old"u8.ToArray()), None);
        Assert.Null((await store.TryBeginAsync(key, 1, None)).Entry!.Response);

        await store.CompleteAsync(key, second, new ServerStoredResponse(200, null, "new"u8.ToArray()), None);
        Assert.Equal("new"u8.ToArray(), (await store.TryBeginAsync(key, 1, None)).Entry!.Response!.Body.ToArray());
    }

    [RedisFact]
    public async Task Keys_do_not_collide_expire_and_do_not_name_the_user()
    {
        var store = Store();
        await ClaimAsync(store, new("a", "op", "b|c"));
        await ClaimAsync(store, new("a|op", "op", "c"));
        await ClaimAsync(store, new("secret-user", "op", "secret-key"));

        var keys = new List<RedisKey>();
        await foreach (var key in redis.Connection.GetServers()[0].KeysAsync(pattern: prefix + "idempotency:op:*"))
        {
            keys.Add(key);
            Assert.DoesNotContain("secret", key.ToString());
            var left = await redis.Connection.GetDatabase().KeyTimeToLiveAsync(key);
            Assert.InRange(left!.Value, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));
        }

        Assert.Equal(3, keys.Count);
    }

    [RedisFact]
    public async Task A_retry_that_reaches_another_server_gets_the_first_response()
    {
        var payments = new Payments();

        // Registered before AddServerService with its own connection, and after it with the app's.
        await using var a = await StartAsync(payments, before: s => s.AddRedisIdempotencyStore(TestRedis.Required, o => o.KeyPrefix = prefix));
        await using var b = await StartAsync(payments, after: s => s.AddSingleton<IConnectionMultiplexer>(redis.Connection).AddRedisIdempotencyStore(o => o.KeyPrefix = prefix));

        var first = PayAsync(a, 7);
        await payments.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using (var running = await PayAsync(b, 7))
        {
            Assert.Equal(HttpStatusCode.Conflict, running.StatusCode);
            Assert.Contains("InProgress", await running.Content.ReadAsStringAsync());
        }

        payments.Release.SetResult();
        Assert.Equal("1007", await (await first).Content.ReadAsStringAsync());

        using var retry = await PayAsync(b, 7);
        Assert.Equal("1007", await retry.Content.ReadAsStringAsync());
        Assert.Equal("true", retry.Headers.GetValues("NwUi-Idempotent-Replay").Single());
        using var other = await PayAsync(b, 8);
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal(1, payments.Runs);
    }

    [Fact]
    public async Task While_Redis_is_down_the_command_fails_and_does_not_run()
    {
        var payments = new Payments();
        payments.Release.SetResult();
        await using var app = await StartAsync(payments, after: static s => s.AddRedisIdempotencyStore("127.0.0.1:1,connectTimeout=200,asyncTimeout=200"));

        using var response = await PayAsync(app, 1);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, payments.Runs);
    }

    [Fact]
    public void Without_a_connection_the_error_names_the_fix_and_a_bad_string_fails_at_registration()
    {
        using var services = new ServiceCollection().AddRedisIdempotencyStore().BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(services.GetRequiredService<IServerIdempotencyStore>);
        Assert.Contains("AddRedisIdempotencyStore(\"localhost:6379\")", error.Message);

        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection().AddRedisIdempotencyStore("localhost,connectTimeout=soon"));
    }

    private static ServerIdempotencyKey Key() => new("ada", "payments.pay", Guid.NewGuid().ToString("N"));

    private static async Task<string> ClaimAsync(RedisServerIdempotencyStore store, ServerIdempotencyKey key, long fingerprint = 1)
    {
        var claim = await store.TryBeginAsync(key, fingerprint, None);
        Assert.NotNull(claim.Token);
        return claim.Token;
    }

    private RedisServerIdempotencyStore Store(TimeSpan? timeToLive = null) =>
        new(redis.Connection, new RedisServerIdempotencyOptions { KeyPrefix = prefix, TimeToLive = timeToLive ?? TimeSpan.FromMinutes(10) });

    private static async Task<WebApplication> StartAsync(Payments payments, Action<IServiceCollection>? before = null, Action<IServiceCollection>? after = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(payments);
        before?.Invoke(builder.Services);
        builder.Services.AddServerService<IPaymentsApi, PaymentsApi>(static o => o.AllowAnonymous());
        after?.Invoke(builder.Services);

        var app = builder.Build();
        app.MapServerFunctions();
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpResponseMessage> PayAsync(WebApplication app, int amount)
    {
        var operation = PaymentsApiOperations.PayAsync;
        using var request = new HttpRequestMessage(HttpMethod.Post, operation.Route)
        {
            Content = new StringContent("{\"amount\":" + amount + "}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(ServerOperation.SignatureHeader, operation.Signature);
        request.Headers.Add(ServerOperation.IdempotencyKeyHeader, "k1");
        return await app.GetTestClient().SendAsync(request);
    }
}
