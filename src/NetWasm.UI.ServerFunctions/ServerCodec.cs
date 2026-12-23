using System;
using System.Buffers;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace NetWasm.UI.ServerFunctions;

/// <summary>The wire format of Server Functions results and transfer state.</summary>
public enum ServerFormat
{
    /// <summary>JSON, with System.Text.Json's web defaults (camelCase names).</summary>
    Json,

    /// <summary>MessagePack: smaller and faster to read; objects are positional arrays.</summary>
    MessagePack,
}

/// <summary>
/// Reads and writes <typeparamref name="T"/> in one <see cref="ServerFormat"/>. The NwUi.ServerFunctions source generator
/// writes one per result type and format (no reflection); <see cref="ServerCodec.Json{T}"/> wraps a
/// <see cref="JsonSerializerContext"/> instead.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public abstract class ServerCodec<T> : ServerCodec
{
    private protected ServerCodec()
    {
    }

    /// <summary>Writes <paramref name="value"/> to <paramref name="output"/>.</summary>
    /// <param name="output">The buffer to write to.</param>
    /// <param name="value">The value.</param>
    public abstract void Serialize(IBufferWriter<byte> output, T value);

    /// <summary>Writes <paramref name="value"/> to a new array.</summary>
    /// <param name="value">The value.</param>
    public byte[] Serialize(T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Serialize(buffer, value);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Reads a value that fills all of <paramref name="data"/>.</summary>
    /// <param name="data">The encoded value.</param>
    /// <exception cref="FormatException"><paramref name="data"/> is not a valid <typeparamref name="T"/>.</exception>
    public T Deserialize(ReadOnlySpan<byte> data)
    {
        try
        {
            return Read(data);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or OverflowException or ArgumentException)
        {
            throw new FormatException($"Invalid {Format} for {typeof(T).Name}: {e.Message}", e);
        }
    }

    /// <summary>The value as text for transfer state: JSON as is, MessagePack as base64.</summary>
    /// <param name="value">The value.</param>
    public string ToTransfer(T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Serialize(buffer, value);
        return Format == ServerFormat.MessagePack
            ? Convert.ToBase64String(buffer.WrittenSpan)
            : Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Reads a value written by <see cref="ToTransfer"/>.</summary>
    /// <param name="text">The transfer text.</param>
    /// <exception cref="FormatException"><paramref name="text"/> is not a valid <typeparamref name="T"/>.</exception>
    public T FromTransfer(string text)
    {
        if (text is null)
        {
            throw new ArgumentNullException(nameof(text));
        }

        return Deserialize(Format == ServerFormat.MessagePack ? Convert.FromBase64String(text) : Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// The transfer-state version of <paramref name="operation"/> in this format (<c>json:weather.forecast.v1@1f3a9c2e</c>):
    /// a page rendered in another format or by another contract version is not read, the browser fetches instead.
    /// </summary>
    /// <param name="operation">The operation.</param>
    public string TransferVersion(ServerOperation operation)
    {
        if (operation is null)
        {
            throw new ArgumentNullException(nameof(operation));
        }

        return (Format == ServerFormat.MessagePack ? "mp:" : "json:") + operation.Signature;
    }

    private protected abstract T Read(ReadOnlySpan<byte> data);

    internal sealed override object? DeserializeObject(ReadOnlySpan<byte> data) => Deserialize(data);
}

/// <summary>
/// The base of <see cref="ServerCodec{T}"/>, through which the client reads results without knowing their type (so its
/// HTTP code is in the Wasm once, not once per result type), and the factory of <see cref="Json{T}"/>.
/// </summary>
public abstract class ServerCodec
{
    private protected ServerCodec()
    {
    }

    /// <summary>The wire format.</summary>
    public abstract ServerFormat Format { get; }

    internal string MediaType => Format == ServerFormat.MessagePack ? ServerMedia.MessagePack : ServerMedia.Json;

    // Whether this is the codec of ServerVoid, whose 204 answers have no body.
    internal virtual bool IsVoid => false;

    // The "message" and "error" of an error body in this format, if it has them; each format reads its own so unused ones trim away.
    internal abstract string? ReadMessage(ReadOnlySpan<byte> body, out string? error);

    // Deserialize, boxed.
    internal abstract object? DeserializeObject(ReadOnlySpan<byte> data);

    // The frame reader of a streaming query in this format. Only stream code calls it, so an app without streams has no
    // frame reader, and an app with streams has the one of its format only.
    internal abstract ServerFrameReader CreateFrames(ServerOperation operation);

    /// <summary>A JSON codec that serializes with <paramref name="context"/>, which must declare <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="context">The source-generated JSON context.</param>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> does not declare <typeparamref name="T"/>.</exception>
    public static ServerCodec<T> Json<T>(JsonSerializerContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        return context.GetTypeInfo(typeof(T)) is JsonTypeInfo<T> info
            ? new ContextCodec<T>(info)
            : throw new InvalidOperationException(
                $"{context.GetType().Name} does not declare {typeof(T).Name}: add [JsonSerializable(typeof({typeof(T).Name}))] to it.");
    }

    private sealed class ContextCodec<T>(JsonTypeInfo<T> info) : JsonCodecBase<T>
    {
        public override void Serialize(IBufferWriter<byte> output, T value)
        {
            using var writer = new Utf8JsonWriter(output);
            JsonSerializer.Serialize(writer, value, info);
        }

        private protected override T Read(ReadOnlySpan<byte> data) => JsonSerializer.Deserialize(data, info)!;
    }
}

/// <summary>A JSON <see cref="ServerCodec{T}"/>; the base of <see cref="JsonServerCodec{T}"/> and <see cref="ServerCodec.Json{T}"/>.</summary>
/// <typeparam name="T">The value type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class JsonCodecBase<T> : ServerCodec<T>
{
    private protected JsonCodecBase()
    {
    }

    /// <inheritdoc/>
    public sealed override ServerFormat Format => ServerFormat.Json;

    internal sealed override string? ReadMessage(ReadOnlySpan<byte> body, out string? error) => ServerMedia.ReadJsonMessage(body, out error);

    internal sealed override ServerFrameReader CreateFrames(ServerOperation operation) => new JsonFrameReader(operation);
}

/// <summary>
/// A JSON codec written by the source generator: System.Text.Json's web defaults without its serializer (camelCase or
/// <c>[JsonPropertyName]</c> names, case-insensitive reads, numbers also read from strings, unknown properties skipped).
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class JsonServerCodec<T> : JsonCodecBase<T>
{
    private static readonly JsonWriterOptions WriterOptions = new() { SkipValidation = true };
    private static readonly JsonReaderOptions ReaderOptions = new() { MaxDepth = MessagePackReader.MaxDepth };

#pragma warning disable RS0022 // Generated codecs derive from this class; its base stays closed to other code.
    /// <summary>Called by generated code.</summary>
    protected JsonServerCodec()
    {
    }
#pragma warning restore RS0022

    /// <inheritdoc/>
    public sealed override void Serialize(IBufferWriter<byte> output, T value)
    {
        using var writer = new Utf8JsonWriter(output, WriterOptions);
        Write(writer, value);
    }

    /// <summary>Writes <paramref name="value"/>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    protected abstract void Write(Utf8JsonWriter writer, T value);

    /// <summary>Reads a value; <paramref name="reader"/> is on its first token and is left on its last.</summary>
    /// <param name="reader">The reader.</param>
    protected abstract T Read(ref Utf8JsonReader reader);

    private protected sealed override T Read(ReadOnlySpan<byte> data)
    {
        var reader = new Utf8JsonReader(data, ReaderOptions);
        ServerJson.Next(ref reader);
        var value = Read(ref reader);
        if (reader.Read())
        {
            throw ServerJson.Invalid("there is data after the value");
        }

        return value;
    }
}

/// <summary>A MessagePack codec written by the source generator: objects are arrays of their properties, in order.</summary>
/// <typeparam name="T">The value type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class MessagePackServerCodec<T> : ServerCodec<T>
{
#pragma warning disable RS0022 // Generated codecs derive from this class; its base stays closed to other code.
    /// <summary>Called by generated code.</summary>
    protected MessagePackServerCodec()
    {
    }
#pragma warning restore RS0022

    /// <inheritdoc/>
    public sealed override ServerFormat Format => ServerFormat.MessagePack;

    /// <inheritdoc/>
    public sealed override void Serialize(IBufferWriter<byte> output, T value)
    {
        var writer = new MessagePackWriter(output);
        Write(ref writer, value);
    }

    /// <summary>Writes <paramref name="value"/>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    protected abstract void Write(ref MessagePackWriter writer, T value);

    /// <summary>Reads a value.</summary>
    /// <param name="reader">The reader.</param>
    protected abstract T Read(ref MessagePackReader reader);

    private protected sealed override T Read(ReadOnlySpan<byte> data)
    {
        var reader = new MessagePackReader(data);
        var value = Read(ref reader);
        reader.EnsureEnd();
        return value;
    }

    internal sealed override string? ReadMessage(ReadOnlySpan<byte> body, out string? error) => ServerMedia.ReadMessagePackMessage(body, out error);

    internal sealed override ServerFrameReader CreateFrames(ServerOperation operation) => new MessagePackFrameReader(operation);
}

/// <summary>The JSON codec of <see cref="ServerVoid"/>, for operations without a result. Used by generated proxies.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class JsonVoidCodec : JsonCodecBase<ServerVoid>
{
    private JsonVoidCodec()
    {
    }

    /// <summary>The instance.</summary>
    public static JsonVoidCodec Instance { get; } = new();

    internal override bool IsVoid => true;

    /// <inheritdoc/>
    public override void Serialize(IBufferWriter<byte> output, ServerVoid value)
    {
    }

    private protected override ServerVoid Read(ReadOnlySpan<byte> data) => default;
}

/// <summary>The MessagePack codec of <see cref="ServerVoid"/>, for operations without a result. Used by generated proxies.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class MessagePackVoidCodec : MessagePackServerCodec<ServerVoid>
{
    private MessagePackVoidCodec()
    {
    }

    /// <summary>The instance.</summary>
    public static MessagePackVoidCodec Instance { get; } = new();

    internal override bool IsVoid => true;

    /// <inheritdoc/>
    protected override void Write(ref MessagePackWriter writer, ServerVoid value) => writer.WriteNil();

    /// <inheritdoc/>
    protected override ServerVoid Read(ref MessagePackReader reader)
    {
        reader.Skip();
        return default;
    }
}

/// <summary>
/// Lets query helpers find the codec of an operation's result, for transfer state. Implemented by the generated HTTP
/// proxy and server guard; a hand-written implementation of a contract (a test fake) has none, so it transfers nothing.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IServerCodecSource
{
    /// <summary>The codec of <paramref name="operation"/>'s result, or <c>null</c> when there is none.</summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="operation">The operation.</param>
    ServerCodec<TResult>? GetCodec<TResult>(ServerOperation<TResult> operation);
}

internal static class ServerMedia
{
    public const string Json = "application/json";
    public const string MessagePack = "application/vnd.msgpack";

    public static string? ReadJsonMessage(ReadOnlySpan<byte> body, out string? error)
    {
        error = null;
        string? message = null;
        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isMessage = reader.ValueTextEquals("message"u8);
                var isError = !isMessage && reader.ValueTextEquals("error"u8);
                if (!reader.Read())
                {
                    break;
                }

                if (reader.TokenType == JsonTokenType.String && isMessage)
                {
                    message = reader.GetString();
                }
                else if (reader.TokenType == JsonTokenType.String && isError)
                {
                    error = reader.GetString();
                }
                else
                {
                    reader.Skip();
                }
            }
        }
        catch (JsonException)
        {
        }

        return message;
    }

    public static string? ReadMessagePackMessage(ReadOnlySpan<byte> body, out string? error)
    {
        error = null;
        string? message = null;
        try
        {
            var reader = new MessagePackReader(body);
            var count = reader.ReadMapHeader();
            for (var i = 0; i < count; i++)
            {
                switch (reader.ReadString())
                {
                    case "message":
                        message = reader.ReadString();
                        break;
                    case "error":
                        error = reader.ReadString();
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }
        catch (FormatException)
        {
        }

        return message;
    }
}
