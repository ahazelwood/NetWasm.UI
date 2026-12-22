using NetWasm.UI.Data;
using NetWasm.UI.Realtime;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.ServerFunctions.Realtime.Tests;

/// <summary>
/// The browser side, end to end in one process: a NetWasm.UI app calls the TestServer over HTTP as alice in tenant t1, and
/// its realtime connection is fed the events the server writes to alice's event stream.
/// </summary>
public sealed class ServerInvalidationClientTests
{
    [Fact]
    public async Task Another_users_command_refetches_the_active_list_and_the_view_shows_the_new_data()
    {
        await RunAsync(async (live, view) =>
        {
            var list = view.List!;
            await Until(() => list.Peek() is { Length: 2 });
            Assert.Equal(1, live.App.Store.Calls(nameof(IOrdersApi.ListAsync)));

            await live.App.CommandAsync(live.App.Http("bob", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":"paid"}""");
            await live.PumpAsync(2);

            await Until(() => list.Peek()![0].Status == "paid");
            Assert.Equal(2, live.App.Store.Calls(nameof(IOrdersApi.ListAsync)));
        });
    }

    [Fact]
    public async Task Invalidations_arriving_together_are_applied_once_and_unknown_operations_are_ignored()
    {
        await RunAsync(async (live, view) =>
        {
            await Until(() => view.List!.Peek() is not null && view.Held!.Peek() is not null);
            var wait = new TaskCompletionSource();
            var waits = 0;
            live.Invalidation.Wait = _ =>
            {
                waits++;
                return wait.Task;
            };

            live.Invalidation.Receive(new ServerInvalidated(OrdersApiOperations.ListAsync.Id, null));
            live.Invalidation.Receive(new ServerInvalidated("someone-elses.query", null));
            live.Invalidation.Receive(new ServerInvalidated(OrdersApiOperations.ListAsync.Id, null));
            live.Invalidation.Receive(new ServerInvalidated(OrdersApiOperations.GetAsync.Id, OrdersApiQueries.GetKey(2).ToString()));
            Assert.Equal(1, waits);
            Assert.Equal(1, live.App.Store.Calls(nameof(IOrdersApi.ListAsync)));

            wait.SetResult();
            await Until(() => live.App.Store.Calls(nameof(IOrdersApi.ListAsync)) == 2);
            await Task.Delay(50);
            Assert.Equal(2, live.App.Store.Calls(nameof(IOrdersApi.ListAsync)));

            // Get(2) is not read: the held Get(1) did not load again.
            Assert.Equal(1, live.App.Store.Calls(nameof(IOrdersApi.GetAsync)));
        });
    }

    [Fact]
    public async Task A_pushed_key_refetches_only_that_argument()
    {
        await RunAsync(async (live, view) =>
        {
            await Until(() => view.Held!.Peek() is not null);
            live.Invalidation.Wait = static _ => Task.CompletedTask;

            await live.App.Invalidator.InPartition("t1").InvalidateAsync(OrdersApiQueries.GetKey(2));
            await live.PumpAsync(1);
            await Task.Delay(50);
            Assert.Equal(1, live.App.Store.Calls(nameof(IOrdersApi.GetAsync)));

            await live.App.Invalidator.InPartition("t1").InvalidateAsync(OrdersApiQueries.GetKey(1));
            await live.PumpAsync(1);
            await Until(() => live.App.Store.Calls(nameof(IOrdersApi.GetAsync)) == 2);
        });
    }

    [Fact]
    public async Task The_apps_own_command_is_applied_at_once_and_not_pushed_back_to_it()
    {
        await RunAsync(async (live, view) =>
        {
            await Until(() => view.List!.Peek() is not null && view.Held!.Peek() is not null);

            var saved = await view.Api!.SaveAsync(1, "packed", default);
            Assert.Equal("packed", saved.Status);

            // Invalidated locally when the command returned, and the held reader takes its own change.
            await Until(() => view.List!.Peek()![0].Status == "packed");
            await Until(() => view.Held!.Peek()?.Status == "packed");
            Assert.False(view.Held!.Changed);

            // The server skipped this app's connection: the next event on its stream is the marker.
            await live.App.Invalidator.InPartition("t1").InvalidateAsync("marker");
            var next = await live.Stream.NextEventAsync();
            Assert.Contains("\"marker\"", next, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_holding_reader_keeps_its_value_and_reports_the_change_until_accepted()
    {
        await RunAsync(async (live, view) =>
        {
            var held = view.Held!;
            await Until(() => held.Peek() is not null && view.List!.Peek() is not null);
            Assert.Equal("new", held.Peek()!.Status);
            live.Invalidation.Wait = static _ => Task.CompletedTask;

            await live.App.CommandAsync(live.App.Http("bob", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":"cancelled"}""");
            await live.PumpAsync(2);

            // The list (a default reader of the same data) updates; the form doesn't.
            await Until(() => view.List!.Peek()![0].Status == "cancelled");
            await Until(() => held.Changed);
            Assert.Equal("new", held.Peek()!.Status);
            Assert.Equal("cancelled", held.ChangedValue!.Status);
            Assert.Equal("cancelled", held.Query.Peek()!.Status);
            Assert.Equal("new", view.Rendered.Find("#held").Text);
            Assert.Equal("changed", view.Rendered.Find("#notice").Text);

            held.Accept();
            Assert.False(held.Changed);
            Assert.Null(held.ChangedValue);
            Assert.Equal("cancelled", held.Peek()!.Status);
            Assert.Equal("cancelled", view.Rendered.Find("#held").Text);
            Assert.Equal("", view.Rendered.Find("#notice").Text);
        });
    }

    [Fact]
    public async Task An_effect_can_accept_a_change_by_itself()
    {
        await RunAsync(async (live, view) =>
        {
            var held = view.Held!;
            await Until(() => held.Peek() is not null);
            live.Invalidation.Wait = static _ => Task.CompletedTask;

            // As in docs/data.md "Reacting in your own way": accept while the form has no edits.
            var draft = new NetWasm.UI.Reactive.Signal<string>(held.Peek()!.Status);
            using var accept = new NetWasm.UI.Reactive.Effect(() =>
            {
                if (held.Changed && draft.Value == held.Peek()?.Status)
                {
                    held.Accept();
                }
            });

            await live.App.CommandAsync(live.App.Http("bob", "t1"), OrdersApiOperations.SaveAsync, """{"id":1,"status":"cancelled"}""");
            await live.PumpAsync(2);

            await Until(() => held.Peek()!.Status == "cancelled");
            Assert.False(held.Changed);
        });
    }

    [Fact]
    public async Task A_reload_that_brings_the_same_data_is_no_change()
    {
        await RunAsync(async (live, view) =>
        {
            var held = view.Held!;
            await Until(() => held.Peek() is not null);
            live.Invalidation.Wait = static _ => Task.CompletedTask;

            // A job pushes order 1 although nothing changed: the form loads it again and finds an equal record.
            await live.App.Invalidator.InPartition("t1").InvalidateAsync(OrdersApiQueries.GetKey(1));
            await live.PumpAsync(1);
            await Until(() => live.App.Store.Calls(nameof(IOrdersApi.GetAsync)) == 2);
            await Task.Delay(30);
            Assert.False(held.Changed);
            Assert.Equal("new", held.Peek()!.Status);
        });
    }
    [Fact]
    public async Task A_reconnect_refetches_every_active_query()
    {
        await RunAsync(async (live, view) =>
        {
            await Until(() => view.List!.Peek() is not null && view.Held!.Peek() is not null);

            live.Transport.Receiver!.OnConnected("again");

            await Until(() => live.App.Store.Calls(nameof(IOrdersApi.ListAsync)) == 2 && live.App.Store.Calls(nameof(IOrdersApi.GetAsync)) == 2);
        });
    }

    [Fact]
    public async Task The_client_filter_names_the_realtime_connection_on_commands_only()
    {
        await RunAsync(async (live, view) =>
        {
            await Until(() => view.List!.Peek() is not null);
            Assert.Equal(live.Stream.Id, view.Realtime!.ConnectionId);

            var before = live.Invalidation.LocalVersion(OrdersApiOperations.ListAsync.Id);
            await view.Api!.SaveAsync(2, "paid", default);
            Assert.Equal(before + 1, live.Invalidation.LocalVersion(OrdersApiOperations.ListAsync.Id));
            Assert.Equal(1, live.Invalidation.LocalVersion(OrdersApiOperations.GetAsync.Id));
        });
    }

    [Fact]
    public async Task Without_AddRealtime_the_app_fails_to_start_with_a_clear_message()
    {
        using var renderer = TestRenderer.Render(new Root(static () => P("probe")));
        App.Unmount();
        var builder = new NetWasmAppBuilder("http://localhost/");
        builder.AddQueries();
        builder.AddServerInvalidation();
        var app = builder.Build();
        try
        {
            var e = Assert.Throws<InvalidOperationException>(() => app.Mount(new Root(static () => P("app"))));
            Assert.Contains("AddRealtime", e.Message, StringComparison.Ordinal);
        }
        finally
        {
            app.Stop();
        }

        await Task.CompletedTask;
    }

    // Starts the server, alice's event stream, and a browser app reading the order list and holding order 1. Everything
    // runs on one thread, as in the browser: the reactive runtime is single-threaded, and the app's HTTP calls complete
    // on pool threads, so without it two queries loading at once would enter it together.
    private static Task RunAsync(Func<Live, View, Task> use) => BrowserThread.RunAsync(() => RunOnBrowserThreadAsync(use));

    private static async Task RunOnBrowserThreadAsync(Func<Live, View, Task> use)
    {
        await using var server = await TestApp.StartAsync();
        using var stream = await server.ConnectAsync("alice", "t1");
        var http = server.Http("alice", "t1");
        http.BaseAddress = new Uri("http://localhost/");
        var transport = new FakeTransport();

        using var renderer = TestRenderer.Render(new Root(static () => P("probe")));
        App.Unmount();
        var builder = new NetWasmAppBuilder("http://localhost/");
        builder.AddQueries();
        builder.Services.Add(http);
        builder.Services.AddServerClient<IOrdersApi>();
        builder.Services.AddRealtime(o => o.UseTransport(transport));
        builder.AddServerInvalidation();
        var app = builder.Build();
        var view = new View();
        try
        {
            app.Mount(new Root(() =>
            {
                view.Api = Inject<IOrdersApi>();
                view.Realtime = Inject<RealtimeClient>();
                view.Invalidation = Inject<ServerInvalidation>();
                view.List = view.Api.ListQuery();
                view.Held = view.Api.GetQuery(1).HoldRemoteChanges();
                var held = view.Held;
                return Div(
                    P(Attr("id", "held"), Text(() => held.Value?.Status ?? "")),
                    P(Attr("id", "notice"), Text(() => held.Changed ? "changed" : "")));
            }));
            view.Rendered = renderer;
            transport.Receiver!.OnConnected(stream.Id);
            await use(new Live(server, stream, transport, view.Invalidation!), view);
        }
        finally
        {
            app.Stop();
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    internal sealed class View
    {
        public IOrdersApi? Api;
        public RealtimeClient? Realtime;
        public ServerInvalidation? Invalidation;
        public Query<Order[]>? List;
        public HeldQuery<Order?>? Held;
        public TestRenderer Rendered = null!;
    }

    internal sealed record Live(TestApp App, TestApp.Stream Stream, FakeTransport Transport, ServerInvalidation Invalidation)
    {
        // Moves the next events from alice's server stream into the app's realtime connection.
        public async Task PumpAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Transport.Receiver!.OnMessage(await Stream.NextEnvelopeAsync());
            }
        }
    }

    private sealed class Root(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    internal sealed class FakeTransport : IRealtimeTransport
    {
        public IRealtimeReceiver? Receiver { get; private set; }

        public void Connect(string url, ServerFormat format, IRealtimeReceiver receiver) => Receiver = receiver;

        public void Disconnect()
        {
        }

        public Task PublishAsync(string url, RealtimePublication publication, CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    // A dedicated thread that runs every continuation posted to it, one at a time, like the browser's event loop.
    private sealed class BrowserThread : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();

        private BrowserThread()
        {
            var thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (callback, state) in queue.GetConsumingEnumerable())
                {
                    callback(state);
                }
            })
            {
                IsBackground = true,
                Name = "browser",
            };
            thread.Start();
        }

        public static async Task RunAsync(Func<Task> body)
        {
            var thread = new BrowserThread();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            thread.Post(async _ =>
            {
                try
                {
                    await body();
                    done.SetResult();
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            }, null);
            try
            {
                await done.Task;
            }
            finally
            {
                // Continuations of calls still running when the app stopped are dropped.
                thread.queue.CompleteAdding();
            }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                queue.TryAdd((d, state));
            }
            catch (InvalidOperationException)
            {
                // The test ended.
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
    }
}
