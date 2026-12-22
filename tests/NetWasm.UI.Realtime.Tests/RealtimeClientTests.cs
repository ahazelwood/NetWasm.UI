using NetWasm.UI.Reactive;
using NetWasm.UI.ServerFunctions;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Realtime.Tests;

public sealed class RealtimeClientTests
{
    private const string Order = "NetWasm.UI.Realtime.Tests.OrderUpdated";

    [Fact]
    public async Task The_connection_opens_when_a_channel_is_injected_and_delivers_to_subscribers_until_their_scope_ends()
    {
        var transport = new FakeTransport();
        var visible = new Signal<bool>(true);
        var seen = new List<OrderUpdated>();
        EventChannel<OrderUpdated>? channel = null;
        await RunAsync(s => s.AddRealtime(o => o.UseTransport(transport)), () =>
        {
            Assert.Null(transport.Url);
            channel = Inject<EventChannel<OrderUpdated>>();
            return Div(When(() => visible.Value, () =>
            {
                channel.Subscribe(seen.Add);
                return P("orders");
            }));
        }, client =>
        {
            Assert.Equal("http://localhost/_nwui/live", transport.Url);
            Assert.Equal(ServerFormat.Json, transport.Format);
            transport.Receiver!.OnConnected("c1");
            Assert.Equal("c1", client.ConnectionId);

            transport.Receiver.OnMessage(Envelope(client, Order, """{"id":1,"status":"paid"}"""));
            transport.Receiver.OnMessage(Order + "|0000|" + """{"id":2,"status":"old build"}""");
            transport.Receiver.OnMessage("unknown.event|1|{}");
            transport.Receiver.OnMessage("garbage");
            transport.Receiver.OnMessage(Envelope(client, Order, "{not json"));
            Assert.Equal([new OrderUpdated(1, "paid")], seen);

            visible.Value = false;
            Assert.False(channel!.HasSubscribers);
            transport.Receiver.OnMessage(Envelope(client, Order, """{"id":3,"status":"gone"}"""));
            Assert.Single(seen);
            return Task.CompletedTask;
        });

        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task Reconnects_publish_RealtimeReconnected_and_Reconnect_opens_a_new_connection()
    {
        var transport = new FakeTransport();
        var reconnects = 0;
        await RunAsync(s => s.AddRealtime(o => o.UseTransport(transport)), () =>
        {
            Inject<EventChannel<RealtimeReconnected>>().Subscribe(_ => reconnects++);
            return P("app");
        }, client =>
        {
            transport.Receiver!.OnConnected("c1");
            Assert.Equal(0, reconnects);
            transport.Receiver.OnConnected("c2");
            Assert.Equal(1, reconnects);

            client.Reconnect();
            Assert.Null(client.ConnectionId);
            Assert.Equal((1, 2), (transport.Disconnects, transport.Connects));
            transport.Receiver.OnConnected("c3");
            Assert.Equal(2, reconnects);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Publishing_sends_the_event_with_its_audience_and_connection()
    {
        var transport = new FakeTransport();
        await RunAsync(s => s.AddRealtime(o => o.UseTransport(transport).Path = "/live"), () => P("app"), async client =>
        {
            transport.Receiver!.OnConnected("c1");
            await client.PublishAsync(new ChatMessage("r", "hi"), Audience.Group("r"));

            var p = Assert.Single(transport.Published);
            Assert.Equal("http://localhost/live", client.Url);
            Assert.Equal(("chat.message", ServerFormat.Json, Audience.Group("r"), "c1"), (p.EventId, p.Format, p.To, p.ConnectionId));
            Assert.Equal("""{"room":"r","text":"hi"}""", System.Text.Encoding.UTF8.GetString(p.Payload));
        });
    }

    [Fact]
    public async Task Receive_limits_the_event_types_and_UseMessagePack_picks_the_format()
    {
        var transport = new FakeTransport();
        var seen = new List<ChatMessage>();
        await RunAsync(s => s.AddRealtime(o => o.UseMessagePack().UseTransport(transport).Receive<ChatMessage>()), () =>
        {
            Inject<EventChannel<ChatMessage>>().Subscribe(seen.Add);
            return P("app");
        }, async client =>
        {
            Assert.Equal(ServerFormat.MessagePack, transport.Format);
            Assert.Equal(["chat.message"], client.Types.Select(static t => t.Id));
            await Assert.ThrowsAsync<ArgumentException>(() => client.PublishAsync(new OrderUpdated(1, "x")));

            var type = client.Types[0];
            transport.Receiver!.OnMessage(RealtimeEventType.Envelope(type.Id, type.Signature, Convert.ToBase64String(type.Encode(new ChatMessage("r", "packed"), ServerFormat.MessagePack)!)));
            Assert.Equal([new ChatMessage("r", "packed")], seen);
        });
    }

    private static string Envelope(RealtimeClient client, string id, string payload) =>
        RealtimeEventType.Envelope(id, client.Types.Single(t => t.Id == id).Signature, payload);

    private static EventChannel<T> Channel<T>(RealtimeClient client)
    {
        EventChannel<T>? channel = null;
        using var scope = new Scope();
        _ = client;
        return channel!;
    }

    // Starts a browser app with the registration, mounts a root built by build, and runs use with the app's client.
    private static async Task RunAsync(Action<NetWasmAppServices> configure, Func<Node> build, Func<RealtimeClient, Task> use)
    {
        using var renderer = TestRenderer.Render(new Root(static () => P("probe")));
        App.Unmount();

        var builder = new NetWasmAppBuilder("http://localhost/");
        configure(builder.Services);
        var app = builder.Build();
        RealtimeClient? client = null;
        try
        {
            app.Mount(new Root(() =>
            {
                var node = build();
                client = Inject<RealtimeClient>();
                return node;
            }));
            await use(client!);
        }
        finally
        {
            app.Stop();
        }
    }

    private sealed class Root(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed class FakeTransport : IRealtimeTransport
    {
        public string? Url { get; private set; }

        public ServerFormat Format { get; private set; }

        public IRealtimeReceiver? Receiver { get; private set; }

        public int Connects { get; private set; }

        public int Disconnects { get; private set; }

        public bool Disposed { get; private set; }

        public List<RealtimePublication> Published { get; } = [];

        public void Connect(string url, ServerFormat format, IRealtimeReceiver receiver)
        {
            (Url, Format, Receiver) = (url, format, receiver);
            Connects++;
        }

        public void Disconnect() => Disconnects++;

        public Task PublishAsync(string url, RealtimePublication publication, CancellationToken cancellationToken)
        {
            Published.Add(publication);
            return Task.CompletedTask;
        }

        public void Dispose() => Disposed = true;
    }
}
