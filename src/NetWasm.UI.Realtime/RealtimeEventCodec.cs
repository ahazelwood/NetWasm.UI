using System;
using System.Buffers;
using System.ComponentModel;
using System.Text.Json;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// The browser app's codec of one event type, in its format. Not generic: the framing, the errors and the dispatch are in
/// the Wasm once, and an event type adds only its generated reader (and its writer, if the app publishes). Written by the
/// source generator.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class RealtimeEventCodec
{
    /// <summary>Called by generated code, through <see cref="JsonEventCodec"/> and <see cref="MessagePackEventCodec"/>.</summary>
    protected RealtimeEventCodec()
    {
    }

    // Whether payloads are MessagePack (base64 in an envelope) rather than JSON.
    internal abstract bool IsMessagePack { get; }

    // Reads an event that fills all of data.
    internal abstract object? Decode(ReadOnlySpan<byte> data);

    // Writes an event.
    internal abstract byte[] Encode(object value);
}

/// <summary>A JSON <see cref="RealtimeEventCodec"/>, written by the source generator.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class JsonEventCodec : RealtimeEventCodec
{
    /// <summary>Called by generated code.</summary>
    protected JsonEventCodec()
    {
    }

    internal sealed override bool IsMessagePack => false;

    /// <summary>Writes <paramref name="value"/>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The event.</param>
    protected abstract void Write(Utf8JsonWriter writer, object value);

    /// <summary>Reads an event; <paramref name="reader"/> is on its first token and is left on its last.</summary>
    /// <param name="reader">The reader.</param>
    protected abstract object? Read(ref Utf8JsonReader reader);

    internal sealed override object? Decode(ReadOnlySpan<byte> data)
    {
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = MessagePackReader.MaxDepth });
        ServerJson.Next(ref reader);
        var value = Read(ref reader);
        if (reader.Read())
        {
            throw ServerJson.Invalid("there is data after the value");
        }

        return value;
    }

    internal sealed override byte[] Encode(object value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { SkipValidation = true }))
        {
            Write(writer, value);
        }

        return buffer.WrittenSpan.ToArray();
    }
}

/// <summary>A MessagePack <see cref="RealtimeEventCodec"/>, written by the source generator.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class MessagePackEventCodec : RealtimeEventCodec
{
    /// <summary>Called by generated code.</summary>
    protected MessagePackEventCodec()
    {
    }

    internal sealed override bool IsMessagePack => true;

    /// <summary>Writes <paramref name="value"/>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The event.</param>
    protected abstract void Write(ref MessagePackWriter writer, object value);

    /// <summary>Reads an event.</summary>
    /// <param name="reader">The reader.</param>
    protected abstract object? Read(ref MessagePackReader reader);

    internal sealed override object? Decode(ReadOnlySpan<byte> data)
    {
        var reader = new MessagePackReader(data);
        var value = Read(ref reader);
        reader.EnsureEnd();
        return value;
    }

    internal sealed override byte[] Encode(object value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        Write(ref writer, value);
        return buffer.WrittenSpan.ToArray();
    }
}