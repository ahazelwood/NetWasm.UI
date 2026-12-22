using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

// The response of a streaming query, as ServerClient's non-generic code sees it: it sends the Accept header and starts
// the reader on each try. Only ServerClient.StreamAsync creates one, so an app without streams has none of this code.
internal abstract class ServerStreamReader
{
    internal abstract string MediaType { get; }


    // Takes the 2xx response (and disposes it on failure), reads up to the first item (or the end) and sets the Result.
    // An error frame before the first item throws here, inside the pipeline, so it may be retried.
    internal abstract Task StartAsync(ServerRequestContext context, HttpResponseMessage response);
}

internal enum ServerFrame
{
    Item,
    End,
}

// Reads the frames of a streaming response as they arrive:
//   JSON (application/x-ndjson): one object per line, {"item":v}, {"error":"Code","message":"…"} or {"end":true};
//   MessagePack (application/vnd.msgpack): a sequence of arrays, [0, v], [1, "Code", "…"] or [2].
// A response that ends without the end frame was cut off, and is an error rather than a shorter list.
// The codec creates the reader of its format (ServerCodec.CreateFrames), so an app has the parser of its format only.
internal abstract class ServerFrameReader(ServerOperation operation) : IDisposable
{
    private HttpResponseMessage? response;
    private Stream? body;
    private bool eof;

    // The buffered bytes: [start, end) are unparsed, and the frame parsers advance start past each frame they return.
    protected byte[] buffer = [];
    protected int start;
    protected int end;
    protected int itemStart;
    protected int itemEnd;

    public abstract string MediaType { get; }

    // The bytes of the item NextAsync returned, until the next call.
    public ReadOnlySpan<byte> Item => buffer.AsSpan(itemStart, itemEnd - itemStart);

    public abstract bool IsFormat(string? mediaType);

    public async Task StartAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Dispose();
        this.response = response;
        start = end = 0;
        Reset();
        eof = false;
        if (buffer.Length == 0)
        {
            buffer = new byte[4096];
        }

        try
        {
            body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            Dispose();
            throw Lost();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // The next frame. An error frame throws its ServerFunctionException; a broken connection throws Unavailable, and a
    // response that ends early or is malformed throws InvalidResponse.
    public async ValueTask<ServerFrame> NextAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (TryParse(out var frame))
            {
                return frame;
            }

            if (eof)
            {
                throw new ServerFunctionException(
                    ServerFunctionError.InvalidResponse,
                    start == end ? $"The response to '{operation.Id}' ended early." : $"The response to '{operation.Id}' is malformed.");
            }

            await FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        // Disposing the response aborts the request when the stream is still being read.
        body?.Dispose();
        body = null;
        response?.Dispose();
        response = null;
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (start > 0)
        {
            Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
            Shifted(start);
            end -= start;
            start = 0;
        }

        if (end == buffer.Length)
        {
            Array.Resize(ref buffer, buffer.Length * 2);
        }

        int read;
        try
        {
            read = await body!.ReadAsync(buffer.AsMemory(end), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Lost();
        }
        catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Lost();
        }

        if (read == 0)
        {
            eof = true;
        }
        else
        {
            end += read;
        }
    }

    private ServerFunctionException Lost() =>
        new(ServerFunctionError.Unavailable, $"The connection to the server was lost while reading '{operation.Id}'.");

    protected ServerFunctionException Malformed() =>
        new(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is malformed.");

    // Parses the next whole frame in [start, end), or returns false to read more. An error frame throws.
    protected abstract bool TryParse(out ServerFrame frame);

    // A new response begins.
    protected virtual void Reset()
    {
    }

    // The unparsed bytes moved down by count.
    protected virtual void Shifted(int count)
    {
    }

    protected ServerFunctionException Failure(string? error, string? message)
    {
        var kind = error switch
        {
            "InvalidArgument" => ServerFunctionError.InvalidArgument,
            "Unauthenticated" => ServerFunctionError.Unauthenticated,
            "Forbidden" => ServerFunctionError.Forbidden,
            "NotFound" => ServerFunctionError.NotFound,
            "ContractMismatch" => ServerFunctionError.ContractMismatch,
            "Unavailable" => ServerFunctionError.Unavailable,
            "InvalidResponse" => ServerFunctionError.InvalidResponse,
            "Conflict" => ServerFunctionError.Conflict,
            "InProgress" => ServerFunctionError.InProgress,
            _ => ServerFunctionError.Failed,
        };
        message ??= $"'{operation.Id}' failed.";
        return kind == ServerFunctionError.Conflict ? new ServerConflictException(message) : new ServerFunctionException(kind, message);
    }
}

// application/x-ndjson: one JSON object per line.
internal sealed class JsonFrameReader(ServerOperation operation) : ServerFrameReader(operation)
{
    public const string Ndjson = "application/x-ndjson";

    private static readonly JsonReaderOptions ReaderOptions = new() { MaxDepth = MessagePackReader.MaxDepth };

    // How far [start, end) has been searched for a newline.
    private int scanned;

    public override string MediaType => Ndjson;

    public override bool IsFormat(string? mediaType) => mediaType is not null && ServerClient.EqualsAscii(mediaType, Ndjson);

    protected override void Reset() => scanned = 0;

    protected override void Shifted(int count) => scanned -= count;

    protected override bool TryParse(out ServerFrame frame)
    {
        frame = default;
        while (true)
        {
            var newline = buffer.AsSpan(scanned, end - scanned).IndexOf((byte)'\n');
            if (newline < 0)
            {
                scanned = end;
                return false;
            }

            var lineStart = start;
            var line = buffer.AsSpan(lineStart, scanned + newline - lineStart);
            start = scanned = scanned + newline + 1;
            if (IsBlank(line))
            {
                continue;
            }

            string? error;
            try
            {
                var reader = new Utf8JsonReader(line, ReaderOptions);
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject || !reader.Read() || reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw Malformed();
                }

                if (reader.ValueTextEquals("item"u8))
                {
                    reader.Read();
                    var valueStart = (int)reader.TokenStartIndex;
                    reader.Skip();
                    itemStart = lineStart + valueStart;
                    itemEnd = lineStart + (int)reader.BytesConsumed;
                    frame = ServerFrame.Item;
                    return true;
                }

                if (reader.ValueTextEquals("end"u8))
                {
                    frame = ServerFrame.End;
                    return true;
                }

                if (!reader.ValueTextEquals("error"u8))
                {
                    throw Malformed();
                }
            }
            catch (JsonException)
            {
                throw Malformed();
            }

            var message = ServerMedia.ReadJsonMessage(line, out error);
            throw Failure(error, message);
        }
    }

    private static bool IsBlank(ReadOnlySpan<byte> line)
    {
        foreach (var b in line)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r'))
            {
                return false;
            }
        }

        return true;
    }
}

// application/vnd.msgpack: a sequence of MessagePack arrays.
internal sealed class MessagePackFrameReader(ServerOperation operation) : ServerFrameReader(operation)
{
    public override string MediaType => ServerMedia.MessagePack;

    public override bool IsFormat(string? mediaType) => ServerClient.IsFormat(mediaType, ServerFormat.MessagePack);

    protected override bool TryParse(out ServerFrame frame)
    {
        frame = default;
        if (start == end)
        {
            return false;
        }

        // A frame split across reads fails to parse with "the data ends early"; it is parsed again once more has arrived.
        string? error;
        string? message;
        try
        {
            var reader = new MessagePackReader(buffer.AsSpan(start, end - start));
            var count = reader.ReadArrayHeader();
            var kind = reader.ReadInt32();
            if (kind == 0 && count == 2)
            {
                var valueStart = reader.Consumed;
                reader.Skip();
                itemStart = start + valueStart;
                itemEnd = start + reader.Consumed;
                start += reader.Consumed;
                frame = ServerFrame.Item;
                return true;
            }

            if (kind == 2 && count == 1)
            {
                start += reader.Consumed;
                frame = ServerFrame.End;
                return true;
            }

            if (kind != 1 || count != 3)
            {
                throw Malformed();
            }

            error = reader.ReadString();
            message = reader.ReadString();
        }
        catch (FormatException)
        {
            return false;
        }

        throw Failure(error, message);
    }
}

// The items of one streaming call. ServerClient.StreamAsync reads it once; filters see it as the Result.
internal sealed class ServerStreamReader<T>(ServerOperation operation, ServerCodec<T> codec) : ServerStreamReader, IAsyncEnumerable<T>, IDisposable
{
    private readonly ServerFrameReader frames = codec.CreateFrames(operation);
    private readonly bool nullable = ((ServerOperation<IAsyncEnumerable<T>>)operation).ResultNullable;
    private ServerFrame first = ServerFrame.End;
    private int read;

    internal override string MediaType => frames.MediaType;

    internal override async Task StartAsync(ServerRequestContext context, HttpResponseMessage response)
    {
        if (!frames.IsFormat(response.Content.Headers.ContentType?.MediaType))
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is not a {codec.Format} stream.", status);
        }

        await frames.StartAsync(response, context.CancellationToken).ConfigureAwait(false);
        try
        {
            first = await frames.NextAsync(context.CancellationToken).ConfigureAwait(false);
        }
        catch
        {
            frames.Dispose();
            throw;
        }

        context.Result = this;
    }

    public async IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref read, 1) != 0)
        {
            throw new InvalidOperationException($"The stream of '{operation.Id}' can be read once; call the server function again to read it again.");
        }

        try
        {
            var frame = first;
            while (frame == ServerFrame.Item)
            {
                yield return ReadItem();
                frame = await frames.NextAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            frames.Dispose();
        }
    }

    public void Dispose() => frames.Dispose();

    private T ReadItem()
    {
        T item;
        try
        {
            item = codec.Deserialize(frames.Item);
        }
        catch (FormatException)
        {
            throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"An item of the response to '{operation.Id}' is malformed.");
        }

        return item is null && !nullable
            ? throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"An item of the response to '{operation.Id}' is empty.")
            : item;
    }
}
