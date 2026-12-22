using System;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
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
public class RealtimeEventType
{
    // The browser app's codec and channel; the server's types have no channel.
    private readonly RealtimeEventCodec? codec;
    private readonly EventChannel? channel;

    private protected RealtimeEventType(string id, string signature, RealtimeEventCodec? codec, EventChannel? channel)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
        this.codec = codec;
        this.channel = channel;
    }

    /// <summary>The wire ID: <c>[RealtimeEvent("…")]</c> or the type's full name.</summary>
    public string Id { get; }

    /// <summary>The hash of the type's ID and shape, which both sides compute at build time.</summary>
    public string Signature { get; }

    // The codec of the app's format.
    internal RealtimeEventCodec? Codec => codec;

    internal EventChannel? Channel => channel;

    // The event type, for the server's lookups.
    internal virtual Type Type => throw new NotSupportedException();

    /// <summary>
    /// The type <typeparamref name="T"/> on the server, with both codecs. Called by generated code.
    /// </summary>
    public static RealtimeEventType Create<T>(string id, string signature, ServerCodec<T>? json, ServerCodec<T>? messagePack)
        where T : IRealtimeEvent => new RealtimeEventType<T>(id, signature, json, messagePack);

    /// <summary>
    /// The type <typeparamref name="T"/> in a browser app, with the codec of its format: registers its
    /// <c>EventChannel&lt;T&gt;</c> in <paramref name="services"/>. Called by generated code.
    /// </summary>
    public static RealtimeEventType Client<T>(NetWasmAppServices services, string id, string signature, RealtimeEventCodec codec)
        where T : IRealtimeEvent
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        // Registered as an instance: only this method, the channel's cast and the codec's reader are compiled per event type.
        var channel = new EventChannel<T>();
        services.Add(channel);
        return new RealtimeEventType(id, signature, codec ?? throw new ArgumentNullException(nameof(codec)), channel);
    }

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

    // Client: decodes the payload and publishes it on the channel, if anything subscribed. Not generic, so the dispatch
    // is in the Wasm once: an event type adds its codec's reader and its channel's cast.
    internal void Deliver(string payload)
    {
        if (channel is not { HasSubscribers: true } target || codec is null)
        {
            return;
        }

        object? value;
        try
        {
            value = codec.Decode(codec.IsMessagePack ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(payload));
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or OverflowException or ArgumentException)
        {
            return;
        }

        target.PublishObject(value);
    }

    // Server: the event in the format, from the value.
    internal virtual byte[] Encode(object value, ServerFormat format) => throw new NotSupportedException();

    // Server: the event as transfer text in the format, from the value.
    internal virtual string ToTransfer(object value, ServerFormat format) => throw new NotSupportedException();

    // Server: reads a body (or a backplane payload) in the format.
    internal virtual object Decode(ReadOnlySpan<byte> data, ServerFormat format) => throw new NotSupportedException();
}

// A server's event type: both codecs, typed.
internal sealed class RealtimeEventType<T> : RealtimeEventType
    where T : IRealtimeEvent
{
    private readonly ServerCodec<T>? json;
    private readonly ServerCodec<T>? messagePack;

    public RealtimeEventType(string id, string signature, ServerCodec<T>? json, ServerCodec<T>? messagePack)
        : base(id, signature, null, null)
    {
        this.json = json;
        this.messagePack = messagePack;
    }

    internal override Type Type => typeof(T);

    internal override byte[] Encode(object value, ServerFormat format) => For(format).Serialize((T)value);

    internal override string ToTransfer(object value, ServerFormat format) => For(format).ToTransfer((T)value);

    internal override object Decode(ReadOnlySpan<byte> data, ServerFormat format) => For(format).Deserialize(data)!;

    private ServerCodec<T> For(ServerFormat format) =>
        (format == ServerFormat.MessagePack ? messagePack : json) ?? throw new NotSupportedException($"{typeof(T).Name} has no {format} codec.");
}