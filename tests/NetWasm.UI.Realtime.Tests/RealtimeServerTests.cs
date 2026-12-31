using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime.Tests;

public sealed class RealtimeServerTests
{
    private const string Order = "NetWasm.UI.Realtime.Tests.OrderUpdated";
    private const string Mark = "NetWasm.UI.Realtime.Tests.Marker";

    [Fact]
    public async Task Subscribing_requires_the_authorization_policy()
    {
        await using var app = await TestApp.StartAsync(static o => o.RequireAuthorization("staff"));

        Assert.Equal(401, (int)(await app.Http().GetAsync("/_nwui/live")).StatusCode);
        Assert.Equal(403, (int)(await app.Http("alice").GetAsync("/_nwui/live")).StatusCode);
        using var stream = await app.ConnectAsync("alice", role: "staff");
        Assert.Equal(32, stream.Id.Length);
        Assert.Equal(1, app.Hub.ConnectionCount);
    }

    [Fact]
    public async Task Mapping_without_RequireAuthorization_or_AllowAnonymous_throws()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRealtime(static o => o.Path = "/live");
        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.MapRealtime());
        Assert.Contains("AllowAnonymous", error.Message);
    }

    [Fact]
    public async Task Server_publishes_reach_everyone_a_user_or_a_group_and_groups_are_joined_by_server_code()
    {
        await using var app = await TestApp.StartAsync(static o => o.RequireAuthorization().OnConnected(static (context, connection) =>
        {
            if (context.Request.Query["room"].ToString() is { Length: > 0 } room)
            {
                context.RequestServices.GetRequiredService<IRealtimeGroups>().Add(connection.Id, room);
            }

            return Task.CompletedTask;
        }));
        using var alice = await app.ConnectAsync("alice", query: "?room=r1");
        using var alice2 = await app.ConnectAsync("alice");
        using var bob = await app.ConnectAsync("bob");

        await app.Publisher.PublishAsync(new OrderUpdated(1, "paid"));
        foreach (var s in new[] { alice, alice2, bob })
        {
            Assert.Equal(Order + """|{"id":1,"status":"paid"}""", await s.NextEventAsync(app.Hub));
        }

        await app.Publisher.PublishAsync(new OrderUpdated(2, "shipped"), Audience.User("alice"));
        await app.Publisher.PublishAsync(new OrderUpdated(3, "lost"), Audience.Group("r1"));
        await app.Publisher.PublishAsync(new Marker(1));

        Assert.StartsWith(Order + """|{"id":2""", await alice.NextEventAsync(app.Hub));
        Assert.StartsWith(Order + """|{"id":3""", await alice.NextEventAsync(app.Hub));
        Assert.StartsWith(Mark, await alice.NextEventAsync(app.Hub));
        Assert.StartsWith(Order + """|{"id":2""", await alice2.NextEventAsync(app.Hub));
        Assert.StartsWith(Mark, await alice2.NextEventAsync(app.Hub));
        Assert.StartsWith(Mark, await bob.NextEventAsync(app.Hub));

        // A client cannot join: the group API is server-side, and a user's groups follow their new connections.
        var groups = app.Services<IRealtimeGroups>();
        Assert.True(groups.Contains(alice.Id, "r1"));
        Assert.False(groups.Contains(bob.Id, "r1"));
        groups.AddUser("bob", "r2");
        using var bob2 = await app.ConnectAsync("bob");
        Assert.True(groups.Contains(bob.Id, "r2"));
        Assert.True(groups.Contains(bob2.Id, "r2"));
        Assert.True(groups.Remove(alice.Id, "r1"));
        await app.Publisher.PublishAsync(new OrderUpdated(4, "x"), Audience.Group("r1"));
        await app.Publisher.PublishAsync(new OrderUpdated(5, "x"), Audience.Group("r2"));
        await app.Publisher.PublishAsync(new Marker(2));
        Assert.StartsWith(Mark, await alice.NextEventAsync(app.Hub));
        Assert.StartsWith(Order + """|{"id":5""", await bob2.NextEventAsync(app.Hub));
    }

    [Fact]
    public async Task Partitions_keep_every_audience_inside_the_tenant_and_only_Audience_Partition_crosses()
    {
        await using var app = await TestApp.StartAsync(static o => o.RequireAuthorization()
            .PartitionBy(static c => c.User.FindFirst("tenant")?.Value)
            .AllowClientPublish<ChatMessage>(AudienceKinds.All | AudienceKinds.User, static (_, _) => true));

        // No partition, no subscription.
        Assert.Equal(403, (int)(await app.Http("eve").GetAsync("/_nwui/live")).StatusCode);

        using var a = await app.ConnectAsync("alice", "a");
        using var b = await app.ConnectAsync("bob", "b");
        using var b2 = await app.ConnectAsync("alice", "b");

        // Outside a request the publisher needs a partition.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await app.Publisher.PublishAsync(new OrderUpdated(0, "x")));

        await app.Publisher.InPartition("a").PublishAsync(new OrderUpdated(1, "a-all"));
        await app.Publisher.InPartition("a").PublishAsync(new OrderUpdated(2, "a-alice"), Audience.User("alice"));
        await app.Publisher.InPartition("a").PublishAsync(new OrderUpdated(3, "a-bob"), Audience.User("bob"));
        await app.Publisher.InPartition("a").PublishAsync(new OrderUpdated(4, "to-b"), Audience.Partition("b"));
        Assert.Equal(403, await app.PublishAsync(app.Http("alice", "a"), new ChatMessage("x", "y"), Audience.Partition("b")));
        Assert.Equal(204, await app.PublishAsync(app.Http("alice", "a"), new ChatMessage("x", "from-a")));
        await app.Publisher.InPartition("b").PublishAsync(new Marker(1));
        await app.Publisher.InPartition("a").PublishAsync(new Marker(1));

        Assert.StartsWith(Order + """|{"id":1""", await a.NextEventAsync(app.Hub));
        Assert.StartsWith(Order + """|{"id":2""", await a.NextEventAsync(app.Hub));
        Assert.Contains("from-a", await a.NextEventAsync(app.Hub));
        Assert.StartsWith(Mark, await a.NextEventAsync(app.Hub));
        foreach (var s in new[] { b, b2 })
        {
            Assert.StartsWith(Order + """|{"id":4""", await s.NextEventAsync(app.Hub));
            Assert.StartsWith(Mark, await s.NextEventAsync(app.Hub));
        }
    }

    [Fact]
    public async Task Client_publishes_need_a_rule_and_its_policy_and_skip_the_sender()
    {
        await using var app = await TestApp.StartAsync(static o => o.RequireAuthorization()
            .AllowClientPublish<ChatMessage>(AudienceKinds.All | AudienceKinds.Group, static (c, m) => m.Text != "spam" && (c.Audience.Kind == AudienceKinds.All || c.IsInGroup(m.Room))));
        using var alice = await app.ConnectAsync("alice");
        using var bob = await app.ConnectAsync("bob");
        var http = app.Http("alice");

        Assert.Equal(204, await app.PublishAsync(http, new ChatMessage("r", "hi"), connection: alice.Id));
        Assert.Equal(403, await app.PublishAsync(http, new ChatMessage("r", "spam"), connection: alice.Id));
        Assert.Equal(403, await app.PublishAsync(http, new ChatMessage("r", "hi"), Audience.Group("r"), alice.Id));
        app.Services<IRealtimeGroups>().Add(alice.Id, "r");
        Assert.Equal(204, await app.PublishAsync(http, new ChatMessage("r", "group"), Audience.Group("r"), alice.Id));
        Assert.Equal(403, await app.PublishAsync(http, new ChatMessage("r", "hi"), Audience.User("bob")));
        Assert.Equal(403, await app.PublishAsync(http, new OrderUpdated(1, "no rule")));
        Assert.Equal(401, await app.PublishAsync(app.Http(), new ChatMessage("r", "anonymous")));

        // Another user's connection ID neither passes the group check nor is skipped.
        Assert.Equal(403, await app.PublishAsync(app.Http("mallory"), new ChatMessage("r", "group"), Audience.Group("r"), alice.Id));
        Assert.Equal(204, await app.PublishAsync(app.Http("mallory"), new ChatMessage("r", "spoof"), connection: alice.Id));
        await app.Publisher.PublishAsync(new Marker(1));

        Assert.Contains("\"hi\"", await bob.NextEventAsync(app.Hub));
        Assert.Contains("spoof", await bob.NextEventAsync(app.Hub));
        Assert.StartsWith(Mark, await bob.NextEventAsync(app.Hub));
        Assert.Contains("spoof", await alice.NextEventAsync(app.Hub));
        Assert.StartsWith(Mark, await alice.NextEventAsync(app.Hub));

        app.Hub.Options.IncludeSelf = true;
        Assert.Equal(204, await app.PublishAsync(http, new ChatMessage("r", "self"), connection: alice.Id));
        Assert.Contains("self", await alice.NextEventAsync(app.Hub));
    }

    [Fact]
    public async Task Client_publishes_check_CSRF_content_type_size_signature_and_rate_limit()
    {
        await using var app = await TestApp.StartAsync(static o =>
        {
            o.AllowAnonymous()
                .LimitPublish(static c => c.Request.Headers["X-Limit"] != "1")
                .AllowClientPublish<ChatMessage>(AudienceKinds.All, static (_, _) => true);
            o.MaxPublishBodySize = 64;
        });
        var http = app.Http();

        Assert.Equal(204, await app.PublishAsync(http, new ChatMessage("r", "ok")));
        Assert.Equal(204, await app.PublishAsync(http, new ChatMessage("r", "ok"), contentType: "application/vnd.msgpack"));
        Assert.Equal(400, await app.PublishAsync(http, new ChatMessage("r", "no header"), csrf: false));
        Assert.Equal(415, await app.PublishAsync(http, new ChatMessage("r", "form"), contentType: "text/plain"));
        Assert.Equal(413, await app.PublishAsync(http, new ChatMessage("r", new string('x', 100))));
        Assert.Equal(409, await app.PublishAsync(http, new ChatMessage("r", "old build"), signature: "0000"));
        var limited = app.Http();
        limited.DefaultRequestHeaders.Add("X-Limit", "1");
        Assert.Equal(429, await app.PublishAsync(limited, new ChatMessage("r", "flood")));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/_nwui/live/publish") { Content = new StringContent("{", null, "application/json") };
        request.Headers.Add("NwUi-Realtime", "chat.message@" + app.Hub.Find("chat.message")!.Signature);
        request.Headers.Add("NwUi-Realtime-To", "all");
        Assert.Equal(400, (int)(await http.SendAsync(request)).StatusCode);
        using var unknown = new HttpRequestMessage(HttpMethod.Post, "/_nwui/live/publish") { Content = new StringContent("{}", null, "application/json") };
        unknown.Headers.Add("NwUi-Realtime", "nope@1");
        unknown.Headers.Add("NwUi-Realtime-To", "all");
        Assert.Equal(404, (int)(await http.SendAsync(unknown)).StatusCode);
    }

    [Fact]
    public async Task Streams_send_heartbeats_and_MessagePack_payloads_on_request()
    {
        await using var app = await TestApp.StartAsync(static o =>
        {
            o.AllowAnonymous();
            o.HeartbeatInterval = TimeSpan.FromMilliseconds(50);
        });
        using var json = await app.ConnectAsync();
        using var mp = await app.ConnectAsync(query: "?f=mp");

        // Read, not given a fixed time: on a busy machine a heartbeat can take much longer than the interval.
        await mp.NextHeartbeatAsync();
        await mp.NextHeartbeatAsync();
        await app.Publisher.PublishAsync(new OrderUpdated(7, "packed"));

        var (_, data) = await mp.NextAsync();
        var parts = data.Split('|', 3);
        var value = (OrderUpdated)app.Hub.Find(parts[0])!.Decode(Convert.FromBase64String(parts[2]), ServerFormat.MessagePack);
        Assert.Equal(new OrderUpdated(7, "packed"), value);
        Assert.StartsWith(Order + "|", await json.NextEventAsync(app.Hub));
    }

    [Fact]
    public async Task A_backplane_carries_the_partition_audience_and_excluded_connection()
    {
        var bus = new RecordingBus();
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().UseBus(bus).PartitionBy(static c => c.Request.Query["t"].ToString() is { Length: > 0 } t ? t : null));
        using var a = await app.ConnectAsync(query: "?t=a");

        await app.Publisher.InPartition("a").PublishAsync(new OrderUpdated(1, "x"), Audience.Group("g"));

        var message = Assert.Single(bus.Messages);
        Assert.Equal(("a", Audience.Group("g"), Order), (message.Partition, message.Audience, message.EventId));
        await app.Publisher.InPartition("a").PublishAsync(new OrderUpdated(2, "y"));
        Assert.True(RealtimeMessage.TryParse(bus.Messages[1].ToBytes(), out var copy));
        bus.Raise(copy);
        Assert.StartsWith(Order + """|{"id":2""", await a.NextEventAsync(app.Hub));
    }

    [Fact]
    public async Task A_message_survives_the_trip_through_bytes()
    {
        var bus = new RecordingBus();
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().UseBus(bus));
        var type = app.Hub.Find(typeof(OrderUpdated))!;

        foreach (var (partition, audience, skip) in new (string?, Audience, string?)[]
        {
            (null, Audience.All, null),
            ("acme", Audience.User("ada:å 1"), "ABC"),
            ("", Audience.Group("room/201"), null),
        })
        {
            var sent = new RealtimeMessage(type, new OrderUpdated(1, "x"), partition, audience, skip);
            Assert.True(RealtimeMessage.TryParse(sent.ToBytes(), out var received));
            Assert.Equal(
                (sent.EventId, sent.Signature, partition, audience, skip, Convert.ToHexString(sent.Payload)),
                (received.EventId, received.Signature, received.Partition, received.Audience, received.ExcludeConnection, Convert.ToHexString(received.Payload)));
        }
    }

    [Fact]
    public async Task Messages_of_other_versions_are_read_or_skipped()
    {
        var bus = new RecordingBus();
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().UseBus(bus));
        await app.Publisher.PublishAsync(new OrderUpdated(1, "x"));
        var data = bus.Messages[0].ToBytes();
        Assert.Equal([0x97, 1], data[..2]);

        // A later node appended an element: still readable.
        byte[] longer = [0x98, .. data[1..], 0xa1, (byte)'x'];
        Assert.True(RealtimeMessage.TryParse(longer, out var message));
        Assert.Equal(Order, message.EventId);

        byte[] nextVersion = [0x97, 2, .. data[2..]];
        Assert.False(RealtimeMessage.TryParse(nextVersion, out _));
        Assert.False(RealtimeMessage.TryParse(data.AsSpan(0, data.Length - 1), out _));
        Assert.False(RealtimeMessage.TryParse([.. data, 0], out _));
        Assert.False(RealtimeMessage.TryParse("hello"u8, out _));
        Assert.False(RealtimeMessage.TryParse([], out _));
    }

    [Fact]
    public async Task The_app_creates_subscribes_and_disposes_a_registered_bus()
    {
        ServiceBus bus;
        await using (var app = await TestApp.StartAsync(static o => o.AllowAnonymous().UseBus<ServiceBus>()))
        {
            bus = app.Services<ServiceBus>();
            Assert.Same(bus, app.Hub.Bus);
            Assert.Equal(1, bus.Subscriptions);
            using (await app.ConnectAsync())
            {
                Assert.Equal(1, bus.Subscriptions);
            }

            await app.App.StopAsync();
            Assert.Equal(0, bus.Subscriptions);
            Assert.False(bus.Disposed);
        }

        Assert.True(bus.Disposed);
    }

    [Fact]
    public async Task A_bus_that_is_down_at_startup_is_tried_again_when_an_app_connects()
    {
        var bus = new RecordingBus { Down = true };
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().UseBus(bus));
        await Assert.ThrowsAsync<IOException>(() => app.ConnectAsync());

        bus.Down = false;
        using var stream = await app.ConnectAsync();
        await app.Publisher.PublishAsync(new OrderUpdated(3, "x"));
        bus.Raise(bus.Messages[0]);
        Assert.StartsWith(Order + """|{"id":3""", await stream.NextEventAsync(app.Hub));
    }

    [Fact]
    public async Task A_bus_that_missed_messages_closes_the_streams_so_the_apps_refetch()
    {
        var bus = new RecordingBus();
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().UseBus(bus));
        using var stream = await app.ConnectAsync();

        bus.Missed!();
        await Assert.ThrowsAsync<EndOfStreamException>(() => stream.NextAsync());

        using var again = await app.ConnectAsync();
        await app.Publisher.PublishAsync(new OrderUpdated(4, "x"));
        bus.Raise(bus.Messages[0]);
        Assert.StartsWith(Order + """|{"id":4""", await again.NextEventAsync(app.Hub));
    }

    [Fact]
    public async Task The_app_disposes_a_bus_that_a_delegate_creates()
    {
        ServiceBus? bus = null;
        await using (var app = await TestApp.StartAsync(o => o.AllowAnonymous().UseBus(sp => bus = new ServiceBus(sp.GetRequiredService<ILogger<ServiceBus>>()))))
        {
            Assert.Same(bus, app.Hub.Bus);
            Assert.Equal(1, bus!.Subscriptions);
        }

        Assert.True(bus.Disposed);
    }

    private sealed class ServiceBus(ILogger<ServiceBus> logger) : IRealtimeBus, IAsyncDisposable, IDisposable
    {
        public ILogger Logger => logger;

        public int Subscriptions { get; private set; }

        public bool Disposed { get; private set; }

        public ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken) => default;

        public ValueTask<IAsyncDisposable> SubscribeAsync(Action<RealtimeMessage> handler, Action missed, CancellationToken cancellationToken)
        {
            Subscriptions++;
            return new(new Unsubscribe(() => Subscriptions--));
        }

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }
    }

    private sealed class Unsubscribe(Action dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            dispose();
            return default;
        }
    }

    private sealed class RecordingBus : IRealtimeBus
    {
        private Action<RealtimeMessage>? handler;

        public List<RealtimeMessage> Messages { get; } = [];

        public ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return default;
        }

        public bool Down { get; set; }

        public Action? Missed { get; private set; }

        public ValueTask<IAsyncDisposable> SubscribeAsync(Action<RealtimeMessage> handler, Action missed, CancellationToken cancellationToken)
        {
            if (Down)
            {
                throw new IOException("down");
            }

            this.handler = handler;
            Missed = missed;
            return new(new Unsubscribe(() => this.handler = null));
        }

        public void Raise(RealtimeMessage message) => handler!(message);
    }
}

internal static class TestAppExtensions
{
    public static T Services<T>(this TestApp app)
        where T : notnull => app.App.Services.GetRequiredService<T>();
}
