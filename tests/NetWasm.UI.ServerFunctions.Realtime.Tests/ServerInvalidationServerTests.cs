using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.Realtime;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NetWasm.UI.ServerFunctions.Realtime.Tests;

/// <summary>Who hears a command's invalidations: the server side, read off the apps' event streams.</summary>
public sealed class ServerInvalidationServerTests
{
    private static readonly string List = OrdersApiOperations.ListAsync.Id;
    private static readonly string Get = OrdersApiOperations.GetAsync.Id;

    [Fact]
    public async Task A_command_pushes_its_invalidated_operations_to_every_app_in_the_tenant_and_no_other()
    {
        await using var app = await TestApp.StartAsync();
        using var alice = await app.ConnectAsync("alice", "t1");
        using var bob = await app.ConnectAsync("bob", "t1");
        using var other = await app.ConnectAsync("dave", "t2");

        await app.CommandAsync(app.Http("carol", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":"paid"}""");

        foreach (var stream in new[] { alice, bob })
        {
            Assert.Equal(Invalidated(List), await stream.NextEventAsync());
            Assert.Equal(Invalidated(Get), await stream.NextEventAsync());
        }

        // The other tenant hears only its own marker: the push stayed in t1.
        await app.Invalidator.InPartition("t2").InvalidateAsync("marker");
        Assert.Equal(Invalidated("marker"), await other.NextEventAsync());
    }

    [Fact]
    public async Task The_calling_app_is_skipped_but_its_users_other_apps_are_not()
    {
        await using var app = await TestApp.StartAsync();
        using var tab1 = await app.ConnectAsync("alice", "t1");
        using var tab2 = await app.ConnectAsync("alice", "t1");

        await app.CommandAsync(app.Http("alice", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":"paid"}""", connection: tab1.Id);

        Assert.Equal(Invalidated(List), await tab2.NextEventAsync());
        await app.Invalidator.InPartition("t1").InvalidateAsync("marker");
        Assert.Equal(Invalidated("marker"), await tab1.NextEventAsync());
    }

    [Fact]
    public async Task BroadcastInvalidations_User_reaches_only_the_callers_apps_and_None_reaches_nobody()
    {
        await using var app = await TestApp.StartAsync();
        using var alice = await app.ConnectAsync("alice", "t1");
        using var bob = await app.ConnectAsync("bob", "t1");
        var http = app.Http("alice", "t1");

        await app.CommandAsync(http, OrdersApiOperations.TouchAsync, "{}");
        await app.CommandAsync(http, OrdersApiOperations.StarAsync, """{"id":1}""");

        Assert.Equal(Invalidated(List), await alice.NextEventAsync());
        await app.Invalidator.InPartition("t1").InvalidateAsync("marker");
        Assert.Equal(Invalidated("marker"), await alice.NextEventAsync());
        Assert.Equal(Invalidated("marker"), await bob.NextEventAsync());
    }

    [Fact]
    public async Task A_failed_command_pushes_nothing()
    {
        await using var app = await TestApp.StartAsync();
        using var alice = await app.ConnectAsync("alice", "t1");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            app.CommandAsync(app.Http("bob", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":""}"""));

        await app.Invalidator.InPartition("t1").InvalidateAsync("marker");
        Assert.Equal(Invalidated("marker"), await alice.NextEventAsync());
    }

    [Fact]
    public async Task The_invalidator_pushes_one_key_from_the_generated_helper_to_a_partition()
    {
        await using var app = await TestApp.StartAsync();
        using var alice = await app.ConnectAsync("alice", "t1");
        using var dave = await app.ConnectAsync("dave", "t2");

        var key = OrdersApiQueries.GetKey(42);
        Assert.Equal(Get, key.Operation);
        await app.Invalidator.InPartition("t2").InvalidateAsync(key, Audience.User("dave"));
        await app.Invalidator.InPartition("t1").InvalidateAsync("marker");

        var pushed = await dave.NextEventAsync();
        Assert.StartsWith("nwui.invalidate|", pushed, StringComparison.Ordinal);
        Assert.Contains(Get, pushed, StringComparison.Ordinal);
        Assert.Contains(System.Text.Json.JsonEncodedText.Encode(key.ToString()).ToString(), pushed, StringComparison.Ordinal);
        Assert.Equal(Invalidated("marker"), await alice.NextEventAsync());
    }

    [Fact]
    public async Task Without_AddServerInvalidation_commands_push_nothing()
    {
        await using var app = await TestApp.StartAsync(invalidation: false);
        using var alice = await app.ConnectAsync("alice", "t1");

        await app.CommandAsync(app.Http("bob", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":"paid"}""");
        await app.App.Services.GetRequiredService<IRealtimePublisher>().InPartition("t1").PublishAsync(new ServerInvalidated("marker", null));
        Assert.Equal(Invalidated("marker"), await alice.NextEventAsync());
    }

    [Fact]
    public void AddServerInvalidation_needs_AddRealtime()
    {
        var builder = WebApplication.CreateSlimBuilder();
        var e = Assert.Throws<InvalidOperationException>(() => builder.Services.AddServerInvalidation());
        Assert.Contains("AddRealtime", e.Message, StringComparison.Ordinal);
    }

    private static string Invalidated(string op) => "nwui.invalidate|" + System.Text.Json.JsonSerializer.Serialize(new { op, key = (string?)null });
}
