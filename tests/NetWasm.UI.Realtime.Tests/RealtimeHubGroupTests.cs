using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.ServerFunctions;
using Xunit;

namespace NetWasm.UI.Realtime.Tests;

/// <summary>The hub's groups when connections join, leave and close.</summary>
public class RealtimeHubGroupTests
{
    [Fact]
    public async Task A_connection_that_closes_does_not_look_at_the_groups_of_others()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous());
        var open = new List<(Peer Peer, IDisposable Attached)>();
        for (var i = 0; i < 300; i++)
        {
            var peer = new Peer();
            open.Add((peer, await app.Hub.AttachAsync(new DefaultHttpContext(), peer)));
            Assert.True(app.Hub.Add(peer.Id, "own-" + i));
            Assert.True(app.Hub.Add(peer.Id, "room-" + (i % 10)));
        }

        foreach (var (peer, attached) in open)
        {
            peer.Lookups = 0;
            attached.Dispose();

            // One for each set it is in: all connections, its own group and its room.
            Assert.InRange(peer.Lookups, 1, 5);
        }

        Assert.Equal(0, app.Hub.ConnectionCount);
    }

    [Fact]
    public async Task Closing_a_connection_leaves_the_others_in_its_groups()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous());
        Peer first = new(), second = new();
        var attached = await app.Hub.AttachAsync(new DefaultHttpContext(), first);
        using var other = await app.Hub.AttachAsync(new DefaultHttpContext(), second);
        app.Hub.Add(first.Id, "shared");
        app.Hub.Add(second.Id, "shared");
        app.Hub.Add(first.Id, "own");

        attached.Dispose();
        attached.Dispose();

        Assert.False(app.Hub.Contains(first.Id, "shared"));
        Assert.False(app.Hub.Add(first.Id, "late"));
        Assert.False(app.Hub.Remove(first.Id, "shared"));
        Assert.True(app.Hub.Contains(second.Id, "shared"));
        Assert.Equal(new[] { second }, Reached(app, "shared", [first, second]));
        Assert.Empty(Reached(app, "own", [first, second]));

        // The same connection, attached again, starts without groups and can join them.
        using var again = await app.Hub.AttachAsync(new DefaultHttpContext(), first);
        Assert.False(app.Hub.Contains(first.Id, "shared"));
        Assert.True(app.Hub.Add(first.Id, "shared"));
        Assert.Equal(new[] { first, second }, Reached(app, "shared", [first, second]));
    }

    [Fact]
    public async Task A_connection_that_joins_while_it_closes_does_not_stay_in_the_group()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous());
        var closed = new List<Peer>();
        for (var round = 0; round < 2_000; round++)
        {
            var peer = new Peer();
            var attached = await app.Hub.AttachAsync(new DefaultHttpContext(), peer);
            await AtOnce(
                () =>
                {
                    for (var i = 0; i < 4; i++)
                    {
                        app.Hub.Add(peer.Id, "room-" + i);
                    }
                },
                attached.Dispose);
            closed.Add(peer);
        }

        for (var i = 0; i < 4; i++)
        {
            Assert.Empty(Reached(app, "room-" + i, closed));
        }
    }

    [Fact]
    public async Task A_group_joined_and_left_at_once_has_the_connection_only_if_it_is_in_it()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous());
        var peer = new Peer();
        using var attached = await app.Hub.AttachAsync(new DefaultHttpContext(), peer);
        for (var round = 0; round < 2_000; round++)
        {
            await AtOnce(
                () => app.Hub.Add(peer.Id, "room"),
                () => app.Hub.Remove(peer.Id, "room"));
            Assert.Equal(app.Hub.Contains(peer.Id, "room") ? 1 : 0, Reached(app, "room", [peer]).Length);
        }
    }

    [Fact]
    public async Task A_user_added_to_a_group_while_connections_open_and_close_reaches_the_open_ones()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous());
        for (var round = 0; round < 1_000; round++)
        {
            Peer closes = new("ann"), opens = new("ann");
            var attached = await app.Hub.AttachAsync(new DefaultHttpContext(), closes);
            IDisposable? second = null;
            await AtOnce(
                () => app.Hub.AddUser("ann", "team"),
                () =>
                {
                    attached.Dispose();
                    second = app.Hub.AttachAsync(new DefaultHttpContext(), opens).GetAwaiter().GetResult();
                });
            Assert.Equal(new[] { opens }, Reached(app, "team", [closes, opens]));

            app.Hub.RemoveUser("ann", "team");
            Assert.Empty(Reached(app, "team", [closes, opens]));
            second!.Dispose();
        }
    }

    [Fact]
    public async Task A_connection_attached_again_while_it_closes_stays_attached()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous());
        var type = app.Hub.Find(typeof(Marker))!;
        var peer = new Peer();
        var attached = await app.Hub.AttachAsync(new DefaultHttpContext(), peer);
        for (var round = 0; round < 2_000; round++)
        {
            IDisposable? again = null;
            await AtOnce(
                attached.Dispose,
                () => Assert.True(SpinWait.SpinUntil(() => (again = Attach()) is not null, TimeSpan.FromSeconds(10))));
            attached = again!;

            peer.Received = 0;
            app.Hub.Deliver(new RealtimeMessage(type, new Marker(1), null, Audience.All, null));
            Assert.Equal(1, peer.Received);
        }

        attached.Dispose();

        // Null while the hub still has the connection.
        IDisposable? Attach()
        {
            try
            {
                return app.Hub.AttachAsync(new DefaultHttpContext(), peer).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    [Fact]
    public async Task A_connection_refused_by_OnConnected_is_in_no_group()
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().OnConnected((context, connection) =>
        {
            context.RequestServices.GetRequiredService<IRealtimeGroups>().Add(connection.Id, "room");
            throw new InvalidOperationException("Refused.");
        }));
        var peer = new Peer();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => app.Hub.AttachAsync(new DefaultHttpContext { RequestServices = app.App.Services }, peer));

        Assert.Equal(0, app.Hub.ConnectionCount);
        Assert.Empty(Reached(app, "room", [peer]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Random_changes_leave_each_group_with_its_open_connections(int seed)
    {
        await using var app = await TestApp.StartAsync(o => o.AllowAnonymous().PartitionBy(c => c.Request.Headers["X-Tenant"].ToString()));
        var random = new Random(seed);
        var open = new List<(Peer Peer, IDisposable Attached, HashSet<string> Groups)>();
        var peers = new List<Peer>();
        var userGroups = new Dictionary<(string User, string Tenant), HashSet<string>>();
        string[] tenants = ["a", "b"];
        for (var step = 0; step < 600; step++)
        {
            var group = "g" + random.Next(6);
            var user = "u" + random.Next(4);
            var tenant = tenants[random.Next(2)];
            var own = userGroups.TryGetValue((user, tenant), out var known) ? known : userGroups[(user, tenant)] = [];
            switch (random.Next(6))
            {
                case 0:
                case 1:
                    var peer = new Peer(user, tenant);
                    var context = new DefaultHttpContext();
                    context.Request.Headers["X-Tenant"] = tenant;
                    peers.Add(peer);
                    open.Add((peer, await app.Hub.AttachAsync(context, peer), [.. own]));
                    break;
                case 2 when open.Count > 0:
                    var joins = open[random.Next(open.Count)];
                    Assert.Equal(joins.Groups.Add(group), app.Hub.Add(joins.Peer.Id, group));
                    break;
                case 3 when open.Count > 0:
                    var leaves = open[random.Next(open.Count)];
                    Assert.Equal(leaves.Groups.Remove(group), app.Hub.Remove(leaves.Peer.Id, group));
                    break;
                case 4:
                    var add = random.Next(2) == 0;
                    _ = add ? own.Add(group) : own.Remove(group);
                    foreach (var one in open.Where(o => o.Peer.UserId == user && o.Peer.Partition == tenant))
                    {
                        _ = add ? one.Groups.Add(group) : one.Groups.Remove(group);
                    }

                    if (add)
                    {
                        app.Hub.AddUser(user, group, tenant);
                    }
                    else
                    {
                        app.Hub.RemoveUser(user, group, tenant);
                    }

                    break;
                case 5 when open.Count > 0:
                    var at = random.Next(open.Count);
                    open[at].Attached.Dispose();
                    open.RemoveAt(at);
                    break;
            }

            if (step % 20 == 19)
            {
                foreach (var t in tenants)
                {
                    var expected = open.Where(o => o.Peer.Partition == t && o.Groups.Contains(group)).Select(o => o.Peer);
                    Assert.Equal(expected, Reached(app, group, peers, t));
                }
            }
        }
    }

    // Both start at the same moment, on two threads.
    private static async Task AtOnce(Action first, Action second)
    {
        using var together = new Barrier(2);
        var other = Task.Run(() =>
        {
            together.SignalAndWait();
            first();
        });
        together.SignalAndWait();
        second();
        await other;
    }

    // The connections that an event to the group gets to.
    private static Peer[] Reached(TestApp app, string group, List<Peer> peers, string? partition = null)
    {
        foreach (var peer in peers)
        {
            peer.Received = 0;
        }

        app.Hub.Deliver(new RealtimeMessage(app.Hub.Find(typeof(Marker))!, new Marker(1), partition, Audience.Group(group), null));
        Assert.All(peers, p => Assert.InRange(p.Received, 0, 1));
        return [.. peers.Where(p => p.Received == 1)];
    }

    private sealed class Peer(string? userId = null, string? partition = null)
        : RealtimeConnection(RealtimeHub.NewConnectionId(), new ClaimsPrincipal(), userId, partition, ServerFormat.Json)
    {
        public int Received { get; set; }

        // How often a set was asked for this connection.
        public int Lookups { get; set; }

        public override bool TrySend(string envelope)
        {
            Received++;
            return true;
        }

        public override void Close()
        {
        }

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode()
        {
            Lookups++;
            return StringComparer.Ordinal.GetHashCode(Id);
        }
    }
}
