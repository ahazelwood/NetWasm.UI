using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

// A streaming query's endpoint. The response is a sequence of frames, sent as the items come:
//   JSON (application/x-ndjson): {"item":v}\n … then {"end":true}\n, or {"error":"Code","message":"…"}\n;
//   MessagePack (application/vnd.msgpack): [0, v] … then [2], or [1, "Code", "…"].
// Errors before the first item get a normal error response with its status; after it, an error frame. A response with no
// end frame was cut off, which the client reports instead of a shorter list.
internal sealed class ServerStreamEndpoint<TItem>(
    ServerServiceRegistration registration,
    ServerOperation<IAsyncEnumerable<TItem>> operation,
    ServerCodec<TItem> json,
    ServerCodec<TItem>? messagePack,
    Func<object, ServerRequest, Task<IAsyncEnumerable<TItem>>> invoke) : ServerEndpoint(registration, operation)
{
    // Items are written to the body and sent when the next one is not ready yet, or once this much is waiting.
    private const int FlushSize = 16 * 1024;

    public override async Task HandleAsync(IServerExchange exchange)
    {
        var registration = Registration;
        var operation = Operation;
        var useMessagePack = messagePack is not null && ServerHttp.AcceptsMessagePack(exchange.Origin.GetRequestHeader("Accept"));
        exchange.SetHeader(ServerOperation.SignatureHeader, operation.Signature);
        exchange.SetHeader("Vary", "Accept");
        exchange.SetHeader("Cache-Control", "no-store");
        // Tells nginx (and proxies that follow it) not to buffer the response.
        exchange.SetHeader("X-Accel-Buffering", "no");
        IAsyncEnumerator<TItem>? items = null;
        try
        {
            var requested = exchange.Origin.GetRequestHeader(ServerOperation.SignatureHeader);
            if (!string.IsNullOrEmpty(requested) && !string.Equals(requested, operation.Signature, StringComparison.Ordinal))
            {
                throw new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The client has a different version of '{operation.Id}'. Reload the page.");
            }

            var call = new ServerCallContext(exchange.Origin, operation, exchange.Aborted, isHttp: true);
            await registration.AuthorizeAsync(call).ConfigureAwait(false);
            var guard = registration.CreateGuard(registration, exchange.Origin);
            var source = await invoke(guard, new ServerRequest(call, exchange, registration, ReadOnlyMemory<byte>.Empty, false)).ConfigureAwait(false);
            items = source.GetAsyncEnumerator(exchange.Aborted);

            // The first item is awaited before the response starts, so an error up to there gets its status code.
            var more = await items.MoveNextAsync().ConfigureAwait(false);
            exchange.Start(200, useMessagePack ? ServerHttp.MessagePackType : ServerHttp.NdjsonType);
            var writer = new ServerFrameWriter(exchange.Body, useMessagePack);
            try
            {
                while (more)
                {
                    writer.WriteItem(useMessagePack ? messagePack! : json, items.Current);
                    var next = items.MoveNextAsync();
                    if (!next.IsCompleted || writer.Pending >= FlushSize)
                    {
                        writer.Pending = 0;
                        await exchange.FlushAsync().ConfigureAwait(false);
                    }

                    more = await next.ConfigureAwait(false);
                }

                writer.WriteEnd();
            }
            catch (ServerFunctionException e) when (!exchange.Aborted.IsCancellationRequested)
            {
                writer.WriteError(e.Error, ServerHttp.SafeMessage(e.Error, e.Message));
            }
            catch (Exception e) when (!exchange.Aborted.IsCancellationRequested && e is not OperationCanceledException)
            {
                registration.Registry.Host.LogFailure(exchange.Origin, operation, e);
                writer.WriteError(ServerFunctionError.Failed, ServerHttp.FailedMessage);
            }

            await exchange.CompleteAsync().ConfigureAwait(false);
        }
        catch (ServerFunctionException e) when (!exchange.HasStarted)
        {
            if (e.RetryAfter is { } retryAfter && e.Error is ServerFunctionError.Unavailable)
            {
                exchange.SetHeader("Retry-After", ((long)Math.Ceiling(Math.Max(0, retryAfter.TotalSeconds))).ToString(CultureInfo.InvariantCulture));
            }

            await ServerHttp.WriteErrorAsync(exchange, e.Error, e.Message, useMessagePack, e.StatusCode).ConfigureAwait(false);
        }
        catch (Exception) when (exchange.Aborted.IsCancellationRequested)
        {
            // The client went away: nobody reads the rest.
        }
        catch (Exception e) when (!exchange.HasStarted)
        {
            registration.Registry.Host.LogFailure(exchange.Origin, operation, e);
            await ServerHttp.WriteErrorAsync(exchange, ServerFunctionError.Failed, ServerHttp.FailedMessage, useMessagePack).ConfigureAwait(false);
        }
        finally
        {
            if (items is not null)
            {
                await items.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

// Writes the frames of a streaming response to the response body.
internal sealed class ServerFrameWriter(IBufferWriter<byte> body, bool messagePack)
{
    private ArrayBufferWriter<byte>? scratch;

    // Bytes written since the last flush.
    public int Pending { get; set; }

    public void WriteItem<T>(ServerCodec<T> codec, T item)
    {
        var buffer = scratch ??= new ArrayBufferWriter<byte>();
        buffer.Clear();
        if (messagePack)
        {
            var writer = new MessagePackWriter(buffer);
            writer.WriteArrayHeader(2);
            writer.Write(0L);
            codec.Serialize(buffer, item);
            Write(buffer.WrittenSpan);
            return;
        }

        Write("{\"item\":"u8);
        codec.Serialize(buffer, item);
        // A line holds one frame. JSON escapes line breaks inside strings, so any here are whitespace (an indented
        // JsonSerializerContext) and a space keeps the JSON the same.
        var span = buffer.WrittenSpan;
        var start = 0;
        int line;
        while ((line = span.Slice(start).IndexOfAny((byte)'\n', (byte)'\r')) >= 0)
        {
            Write(span.Slice(start, line));
            Write(" "u8);
            start += line + 1;
        }

        Write(span.Slice(start));
        Write("}\n"u8);
    }

    public void WriteEnd() => Write(messagePack ? [0x91, 0x02] : "{\"end\":true}\n"u8);

    public void WriteError(ServerFunctionError error, string message)
    {
        if (messagePack)
        {
            var writer = new MessagePackWriter(body);
            writer.WriteArrayHeader(3);
            writer.Write(1L);
            writer.Write(error.ToString());
            writer.Write(message);
            return;
        }

        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("error"u8, error.ToString());
            writer.WriteString("message"u8, message);
            writer.WriteEndObject();
        }

        Write("\n"u8);
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        body.Write(bytes);
        Pending += bytes.Length;
    }
}
