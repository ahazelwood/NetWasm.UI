using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.Realtime;
using NetWasm.UI.Realtime.Tests;
using StackExchange.Redis;

namespace NetWasm.UI.Redis.Tests;

[Collection("redis")]
public sealed class RedisRealtimeBusTests(TestRedis redis)
{
    private readonly string prefix = TestRedis.NewPrefix();

    [RedisFact]
    public async Task An_event_reaches_the_audience_on_every_node_in_order()
    {
        await using var a = await StartAsync();
        await using var b = await StartAsync();
        using var ada = await a.ConnectAsync("ada", "t1");
        using var bob = await b.ConnectAsync("bob", "t1");
        using var eve = await b.ConnectAsync("eve", "t2", "?f=m");

        await a.Publisher.InPartition("t1").PublishAsync(new ChatMessage("r", "å"), Audience.User("bob"));
        for (var i = 0; i < 100; i++)
        {
            await a.Publisher.InPartition("t1").PublishAsync(new Marker(i));
        }

        await b.Publisher.InPartition("t2").PublishAsync(new Marker(-1));

        Assert.StartsWith("chat.message|", await bob.NextEventAsync(b.Hub));
        for (var i = 0; i < 100; i++)
        {
            Assert.EndsWith($$"""|{"n":{{i}}}""", await ada.NextEventAsync(a.Hub));
            Assert.EndsWith($$"""|{"n":{{i}}}""", await bob.NextEventAsync(b.Hub));
        }

        // The other tenant got only its own event.
        Assert.StartsWith(b.Hub.Find(typeof(Marker))!.Id + "|", await eve.NextEventAsync(b.Hub));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => eve.NextAsync(200));
    }

    [RedisFact]
    public async Task A_lost_connection_closes_the_streams_once_events_flow_again()
    {
        await using var a = await StartAsync();
        await using var b = await StartAsync();
        using var before = await b.ConnectAsync("ada", "t1");

        // Closes the subscribers of both nodes, as a Redis restart or a network failure would.
        await redis.Connection.GetDatabase().ExecuteAsync("CLIENT", "KILL", "TYPE", "pubsub");
        await Assert.ThrowsAsync<EndOfStreamException>(() => before.NextAsync(15000));

        // The app reconnects: from here on nothing is lost.
        using var after = await b.ConnectAsync("ada", "t1");
        await a.Publisher.InPartition("t1").PublishAsync(new Marker(1));
        Assert.EndsWith("""|{"n":1}""", await after.NextEventAsync(b.Hub));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => after.NextAsync(500));
    }

    [RedisFact]
    public async Task Apps_with_different_prefixes_and_foreign_messages_do_not_disturb_each_other()
    {
        await using var app = await StartAsync();
        await using var other = await TestApp.StartAsync(o => o.AllowAnonymous().UseRedis(TestRedis.Required, r => r.ChannelPrefix = prefix + "other:"));
        using var stream = await app.ConnectAsync("ada", "t1");

        await other.Publisher.PublishAsync(new Marker(1));
        await redis.Connection.GetSubscriber().PublishAsync(RedisChannel.Literal(prefix + "realtime"), "not an event");
        await app.Publisher.InPartition("t1").PublishAsync(new Marker(2));
        Assert.EndsWith("""|{"n":2}""", await stream.NextEventAsync(app.Hub));
    }

    [RedisFact]
    public async Task A_stopped_node_unsubscribes_and_leaves_the_apps_connection_open()
    {
        var channel = RedisChannel.Literal(prefix + "realtime");
        var server = redis.Connection.GetServers()[0];
        await using (var bus = new RedisRealtimeBus(redis.Connection, new RedisRealtimeOptions { ChannelPrefix = prefix }))
        {
            await using (await bus.SubscribeAsync(static _ => { }, static () => { }, CancellationToken.None))
            {
                Assert.Equal(1, await server.SubscriptionSubscriberCountAsync(channel));
            }
        }

        for (var i = 0; i < 50 && await server.SubscriptionSubscriberCountAsync(channel) > 0; i++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(0, await server.SubscriptionSubscriberCountAsync(channel));
        Assert.True(redis.Connection.IsConnected);
    }

    [Fact]
    public async Task While_Redis_is_down_the_app_starts_and_refuses_streams_at_once()
    {
        await using var app = await TestApp.StartAsync(static o => o.AllowAnonymous().UseRedis("127.0.0.1:1,connectTimeout=200"));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(() => app.ConnectAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => app.ConnectAsync());
        Assert.InRange(clock.ElapsedMilliseconds, 0, 2000);
        Assert.Equal(0, app.Hub.ConnectionCount);
        await Assert.ThrowsAnyAsync<RedisException>(() => app.Publisher.PublishAsync(new Marker(1)).AsTask());
    }

    [Fact]
    public async Task Without_a_connection_the_error_names_the_fix()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestApp.StartAsync(static o => o.AllowAnonymous().UseRedis()));
        Assert.Contains("UseRedis(\"localhost:6379\")", error.Message);
    }

    private Task<TestApp> StartAsync() => TestApp.StartAsync(o => o
        .RequireAuthorization()
        .PartitionBy(static c => c.User.FindFirst("tenant")?.Value)
        .UseRedis(TestRedis.Required, r => r.ChannelPrefix = prefix));
}
