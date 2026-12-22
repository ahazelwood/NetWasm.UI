using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// The app's realtime connection, registered by <see cref="RealtimeAppServicesExtensions.AddRealtime(NetWasmAppServices)"/>.
/// Most apps never touch it: they inject an <c>EventChannel&lt;T&gt;</c> of an event type and subscribe. Inject it to
/// publish from the app (<see cref="PublishAsync{T}"/>), or to reconnect after a sign-in or a tenant switch.
/// </summary>
/// <remarks>
/// The connection opens when the first handler subscribes to an event channel (or this client is injected), and is shared by every channel and
/// root of the app; the app closes it when it stops. After a drop the transport reconnects by itself, and the app's
/// <c>EventChannel&lt;RealtimeReconnected&gt;</c> publishes once it is back.
/// </remarks>
public sealed class RealtimeClient : IRealtimeReceiver, IDisposable
{
    private readonly RealtimeEventType[] types;
    private readonly IRealtimeTransport transport;
    private readonly ServerFormat format;
    private readonly string url;
    private EventChannel<RealtimeReconnected>? reconnected;
    private bool started;
    private bool connectedOnce;
    private bool disposed;

    internal RealtimeClient(RealtimeEventType[] types, IRealtimeTransport transport, ServerFormat format, string url)
    {
        this.types = types;
        this.transport = transport;
        this.format = format;
        this.url = url;
    }

    /// <summary>The server's ID of the current connection; <c>null</c> until connected. Publishes carry it, so the server can skip the sender.</summary>
    public string? ConnectionId { get; private set; }

    /// <summary>The absolute endpoint URL.</summary>
    public string Url => url;

    internal RealtimeEventType[] Types => types;

    /// <summary>
    /// Publishes <paramref name="value"/> to <paramref name="to"/> through the server, which must allow it
    /// (<c>AllowClientPublish&lt;T&gt;</c> on the server; 403 otherwise). The server skips this app's own connection
    /// unless it sets <c>IncludeSelf</c>. Most apps publish from a server function instead.
    /// </summary>
    /// <typeparam name="T">An event type this app receives.</typeparam>
    /// <param name="value">The event.</param>
    /// <param name="to">Who receives it, inside the sender's partition; <see cref="Audience.All"/> by default.</param>
    /// <param name="cancellationToken">Cancels the publish.</param>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> is not one of the app's event types (see <c>Receive&lt;T&gt;</c>).</exception>
    /// <exception cref="RealtimePublishException">The server refused the event.</exception>
    public Task PublishAsync<T>(T value, Audience to = default, CancellationToken cancellationToken = default)
        where T : IRealtimeEvent
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        foreach (var type in types)
        {
            // An app that never publishes has no writers in its Wasm.
            if (type.Channel is EventChannel<T> && type.Codec is { } codec)
            {
                return transport.PublishAsync(url, new RealtimePublication(type.Id, type.Signature, format, codec.Encode(value), to, ConnectionId), cancellationToken);
            }
        }

        throw new ArgumentException($"{typeof(T).Name} is not a realtime event type of this app (an IRealtimeEvent the app sees, in its Receive<T>() list if it has one).", nameof(value));
    }

    /// <summary>
    /// Closes the connection and opens a new one, for example after a sign-in, a sign-out or a tenant switch: the server
    /// reads the user and the partition when a connection opens. <c>EventChannel&lt;RealtimeReconnected&gt;</c>
    /// publishes when it is back.
    /// </summary>
    public void Reconnect()
    {
        if (disposed)
        {
            return;
        }

        if (!started)
        {
            Start();
            return;
        }

        ConnectionId = null;
        transport.Disconnect();
        transport.Connect(url, format, this);
    }

    /// <summary>Closes the connection; the app calls it when it stops.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        transport.Dispose();
    }

    /// <summary>
    /// Registers the client, its transport and the channels of <paramref name="types"/> and
    /// <see cref="RealtimeReconnected"/> in <paramref name="services"/>. Called by generated code.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWasmAppServices Register(NetWasmAppServices services, Action<RealtimeOptions>? configure, ServerFormat format, RealtimeEventType[] types)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        var options = RealtimeOptions.Create(configure, format);
        var client = new RealtimeClient(types, options.Transport ?? DefaultTransport(), format, Resolve(services.BaseUri, options.Path));
        services.AddSingleton(() =>
        {
            client.Start();
            return client;
        });
        // The channels are registered as instances (the event types' by generated code); the first handler that
        // subscribes to one opens the connection.
        Action start = client.Start;
        var reconnected = client.reconnected = new EventChannel<RealtimeReconnected>();
        reconnected.FirstSubscribed = start;
        services.Add(reconnected);
        foreach (var type in types)
        {
            if (type.Channel is { } channel)
            {
                channel.FirstSubscribed = start;
            }
        }

        return services;
    }

    void IRealtimeReceiver.OnConnected(string connectionId)
    {
        ConnectionId = connectionId;
        if (connectedOnce)
        {
            reconnected?.Publish(new RealtimeReconnected());
        }

        connectedOnce = true;
    }

    void IRealtimeReceiver.OnMessage(string envelope)
    {
        if (!RealtimeEventType.TrySplit(envelope, out var idEnd, out var signatureEnd))
        {
            return;
        }

        foreach (var type in types)
        {
            var id = type.Id;
            if (id.Length == idEnd && string.CompareOrdinal(envelope, 0, id, 0, idEnd) == 0)
            {
                var signature = type.Signature;
                if (signature.Length == signatureEnd - idEnd - 1
                    && string.CompareOrdinal(envelope, idEnd + 1, signature, 0, signature.Length) == 0)
                {
                    type.Deliver(envelope.Substring(signatureEnd + 1));
                }

                return;
            }
        }
    }

    // A client that never connects, for server-rendered components.
    internal static RealtimeClient Inert() => new([], NullRealtimeTransport.Instance, ServerFormat.Json, string.Empty);

    internal void Start()
    {
        if (started || disposed)
        {
            return;
        }

        started = true;
        transport.Connect(url, format, this);
    }

    private static IRealtimeTransport DefaultTransport() =>
#if NETWASM
        new SseRealtimeTransport();
#else
        NullRealtimeTransport.Instance;
#endif

    private static string Resolve(string baseUri, string path)
    {
        if (path.IndexOf("://", StringComparison.Ordinal) > 0)
        {
            return path.TrimEnd('/');
        }

        return baseUri.TrimEnd('/') + "/" + path.Trim('/');
    }
}
