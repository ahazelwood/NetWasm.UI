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

        await Task.Delay(300);
        await app.Publisher.PublishAsync(new OrderUpdated(7, "packed"));

        var (_, data) = await mp.NextAsync();
        var parts = data.Split('|', 3);
        var value = (OrderUpdated)app.Hub.Find(parts[0])!.Decode(Convert.FromBase64String(parts[2]), ServerFormat.MessagePack);
        Assert.Equal(new OrderUpdated(7, "packed"), value);
        Assert.Contains(": hb", mp.Comments);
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
        var copy = new RealtimeMessage(message.EventId, message.Signature, message.Partition, Audience.All, null, message.Payload);
        bus.Raise(copy);
        Assert.StartsWith(Order + """|{"id":1""", await a.NextEventAsync(app.Hub));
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

        public IDisposable Subscribe(Action<RealtimeMessage> handler)
        {
            this.handler = handler;
            return new Unsubscribe(() => this.handler = null);
        }

        public void Raise(RealtimeMessage message) => handler!(message);

        private sealed class Unsubscribe(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}

internal static class TestAppExtensions
{
    public static T Services<T>(this TestApp app)
        where T : notnull => app.App.Services.GetRequiredService<T>();
}
