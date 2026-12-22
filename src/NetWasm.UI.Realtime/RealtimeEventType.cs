using System;
using System.ComponentModel;
using NetWasm.UI.Reactive;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// A realtime event type as the source generator registers it: its wire ID, the signature of its shape and its codecs.
/// Transports carry an event as the envelope <c>id|signature|payload</c> (<see cref="Envelope"/>), where the payload is
/// the codec's transfer text (JSON as is, MessagePack as base64); a client that finds an unknown ID or another signature
/// ignores the event.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class RealtimeEventType
{
    private protected RealtimeEventType(string id, string signature)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
    }

    /// <summary>The wire ID: <c>[RealtimeEvent("…")]</c> or the type's full name.</summary>
    public string Id { get; }

    /// <summary>The hash of the type's ID and shape, which both sides compute at build time.</summary>
    public string Signature { get; }

    // The event type, for the server's lookups.
    internal abstract Type Type { get; }

    /// <summary>
    /// The type <typeparamref name="T"/> with <paramref name="json"/> and <paramref name="messagePack"/>: a browser app
    /// passes the codec of its format only, the server both. Called by generated code.
    /// </summary>
    public static RealtimeEventType Create<T>(string id, string signature, ServerCodec<T>? json, ServerCodec<T>? messagePack)
        where T : IRealtimeEvent => new RealtimeEventType<T>(id, signature, json, messagePack);

    /// <summary>The envelope of an event: <c>id|signature|payload</c>.</summary>
    /// <param name="id">The event ID.</param>
    /// <param name="signature">The event signature.</param>
    /// <param name="payload">The codec's transfer text.</param>
    public static string Envelope(string id, string signature, string payload) => id + "|" + signature + "|" + payload;

    // Splits an envelope; false for anything else.
    internal static bool TrySplit(string envelope, out int idEnd, out int signatureEnd)
    {
        idEnd = envelope.IndexOf('|');
        signatureEnd = idEnd <= 0 ? -1 : envelope.IndexOf('|', idEnd + 1);
        return signatureEnd > idEnd + 1;
    }

    // Client: registers the type's EventChannel<T> in the app, created on first Inject, which starts the connection.
    internal abstract void Register(NetWasmAppServices services);

    // Client: decodes the payload and publishes it on the channel, if anything subscribed.
    internal abstract void Deliver(string payload);

    // Client: encodes an event the app publishes.
    internal abstract byte[]? Encode(object value, ServerFormat format);

    // Server: the event as transfer text in the format, from the value.
    internal abstract string ToTransfer(object value, ServerFormat format);

    // Server: reads a body (or a backplane payload) in the format.
    internal abstract object Decode(ReadOnlySpan<byte> data, ServerFormat format);
}

internal sealed class RealtimeEventType<T> : RealtimeEventType
    where T : IRealtimeEvent
{
    private readonly ServerCodec<T>? json;
    private readonly ServerCodec<T>? messagePack;
    private EventChannel<T>? channel;

    public RealtimeEventType(string id, string signature, ServerCodec<T>? json, ServerCodec<T>? messagePack)
        : base(id, signature)
    {
        this.json = json;
        this.messagePack = messagePack;
    }

    internal override Type Type => typeof(T);

    internal override void Register(NetWasmAppServices services) =>
        services.AddSingleton(() =>
        {
            Html.Inject<RealtimeClient>();
            return channel ??= new EventChannel<T>();
        });

    internal override void Deliver(string payload)
    {
        if (channel is not { HasSubscribers: true } target || (json ?? messagePack) is not { } codec)
        {
            return;
        }

        T value;
        try
        {
            value = codec.FromTransfer(payload);
        }
        catch (FormatException)
        {
            return;
        }

        target.Publish(value);
    }

    internal override byte[]? Encode(object value, ServerFormat format) => Codec(format)?.Serialize((T)value);

    internal override string ToTransfer(object value, ServerFormat format) => Codec(format)!.ToTransfer((T)value);

    internal override object Decode(ReadOnlySpan<byte> data, ServerFormat format) => Codec(format)!.Deserialize(data)!;

    private ServerCodec<T>? Codec(ServerFormat format) => format == ServerFormat.MessagePack ? messagePack : json;
}
