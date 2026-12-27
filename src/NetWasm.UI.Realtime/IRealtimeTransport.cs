using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// How a browser app talks to the server's realtime endpoint: one connection that receives event envelopes, and a way
/// to publish. Server-Sent Events with POST publishes is the default (<see cref="RealtimeOptions.UseSse"/>); other
/// transports (a later NwUi.Realtime.SignalR, or a test double) plug in with <see cref="RealtimeOptions.UseTransport"/>.
/// </summary>
/// <remarks>
/// Envelopes are transport-neutral text, <c>id|signature|payload</c> (<see cref="RealtimeEventType.Envelope"/>). A
/// transport reconnects by itself after a drop and calls <see cref="IRealtimeReceiver.OnConnected"/> again each time the
/// connection is (re)established.
/// </remarks>
[Experimental("NWUIEXP001")]
public interface IRealtimeTransport : IDisposable
{
    /// <summary>Opens the connection to <paramref name="url"/>, asking for events in <paramref name="format"/>, and reports to <paramref name="receiver"/>.</summary>
    /// <param name="url">The absolute endpoint URL.</param>
    /// <param name="format">The payload format to ask for.</param>
    /// <param name="receiver">Receives the connection's events.</param>
    void Connect(string url, ServerFormat format, IRealtimeReceiver receiver);

    /// <summary>Closes the connection, if open.</summary>
    void Disconnect();

    /// <summary>Publishes an event from the app (an opt-in the server must allow).</summary>
    /// <param name="url">The absolute endpoint URL, as for <see cref="Connect"/>.</param>
    /// <param name="publication">The event.</param>
    /// <param name="cancellationToken">Cancels the publish.</param>
    /// <exception cref="RealtimePublishException">The server refused it.</exception>
    Task PublishAsync(string url, RealtimePublication publication, CancellationToken cancellationToken);
}

/// <summary>What an <see cref="IRealtimeTransport"/> reports: implemented by <see cref="RealtimeClient"/>.</summary>
[Experimental("NWUIEXP001")]
public interface IRealtimeReceiver
{
    /// <summary>The connection is (re)established; the server named it <paramref name="connectionId"/>.</summary>
    /// <param name="connectionId">The server's ID of the connection.</param>
    void OnConnected(string connectionId);

    /// <summary>An event envelope arrived: <c>id|signature|payload</c>.</summary>
    /// <param name="envelope">The envelope.</param>
    void OnMessage(string envelope);
}

/// <summary>An event the app publishes, encoded: what an <see cref="IRealtimeTransport"/> sends.</summary>
[Experimental("NWUIEXP001")]
public sealed class RealtimePublication
{
    internal RealtimePublication(string eventId, string signature, ServerFormat format, byte[] payload, Audience to, string? connectionId)
    {
        EventId = eventId;
        Signature = signature;
        Format = format;
        Payload = payload;
        To = to;
        ConnectionId = connectionId;
    }

    /// <summary>The event ID.</summary>
    public string EventId { get; }

    /// <summary>The event signature.</summary>
    public string Signature { get; }

    /// <summary>The format of <see cref="Payload"/>.</summary>
    public ServerFormat Format { get; }

    /// <summary>The encoded event.</summary>
    public byte[] Payload { get; }

    /// <summary>The audience.</summary>
    public Audience To { get; }

    /// <summary>The app's connection ID, so the server can skip it; <c>null</c> when not connected.</summary>
    public string? ConnectionId { get; }
}

/// <summary>The server refused a publish from the app.</summary>
public sealed class RealtimePublishException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="statusCode">The HTTP status code, or the transport's equivalent.</param>
    public RealtimePublishException(int statusCode)
        : base(Describe(statusCode))
    {
        StatusCode = statusCode;
    }

    /// <summary>
    /// The HTTP status: 400 (no CSRF header or a bad audience), 401 (not signed in), 403 (the server does not allow this
    /// event, audience or sender), 404 (the server does not know the event), 409 (the event changed shape: redeploy one
    /// side), 413 (too large), 415 (bad content type) or 429 (rate-limited).
    /// </summary>
    public int StatusCode { get; }

    private static string Describe(int status) => status switch
    {
        403 => "The server does not allow this realtime publish (403): no AllowClientPublish rule for the event, the audience or the sender.",
        404 => "The server does not know this realtime event (404).",
        409 => "The realtime event has another shape on the server (409): rebuild and redeploy both sides.",
        413 => "The realtime event is too large (413).",
        429 => "Too many realtime publishes (429).",
        _ => "The server refused the realtime publish (" + status.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").",
    };
}

// The transport of an app built without one: nothing to connect to (server rendering, .NET tests).
internal sealed class NullRealtimeTransport : IRealtimeTransport
{
    public static readonly NullRealtimeTransport Instance = new();

    public void Connect(string url, ServerFormat format, IRealtimeReceiver receiver)
    {
    }

    public void Disconnect()
    {
    }

    public Task PublishAsync(string url, RealtimePublication publication, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Realtime events can only be published from the browser.");

    public void Dispose()
    {
    }
}
