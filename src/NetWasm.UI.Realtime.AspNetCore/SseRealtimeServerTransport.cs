using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// A server transport: maps the endpoints browser apps connect and publish to, under the realtime path, and attaches
/// their connections to the <see cref="RealtimeHub"/>. Server-Sent Events with POST publishes is the default; another
/// transport (WebSockets, SignalR) plugs in with <c>UseTransport</c>, along with its client side.
/// </summary>
[Experimental("NWUIEXP001")]
public interface IRealtimeServerTransport
{
    /// <summary>Maps the transport's endpoints on <paramref name="group"/>, which has the path and authorization.</summary>
    /// <param name="group">The realtime route group.</param>
    /// <param name="hub">The node's realtime state.</param>
    void Map(RouteGroupBuilder group, RealtimeHub hub);
}

// GET {path}: the event stream; POST {path}/publish: a client publish.
internal sealed class SseRealtimeServerTransport : IRealtimeServerTransport
{
    public static readonly SseRealtimeServerTransport Instance = new();

    private static readonly byte[] Heartbeat = Encoding.UTF8.GetBytes(": hb\n\n");

    public void Map(RouteGroupBuilder group, RealtimeHub hub)
    {
        group.MapGet("/", context => StreamAsync(context, hub));
        group.MapPost("/publish", context => PublishAsync(context, hub));
    }

    private static async Task PublishAsync(HttpContext context, RealtimeHub hub)
    {
        Func<int, Task<byte[]?>> read = limit => ReadAsync(context, limit);
        context.Response.StatusCode = await hub.PublishFromClientAsync(context, read, hub.Options.MaxPublishBodySize);
    }

    private static async Task StreamAsync(HttpContext context, RealtimeHub hub)
    {
        if (!hub.TryGetPartition(context, out var partition))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var options = hub.Options;
        var format = context.Request.Query["f"] == "mp" ? ServerFormat.MessagePack : ServerFormat.Json;
        var connection = new SseConnection(RealtimeHub.NewConnectionId(), context, hub.UserIdOf(context), partition, format, options.ConnectionBufferSize);
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var stopping = context.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
        var token = closed.Token;
        try
        {
            using var attached = await hub.AttachAsync(context, connection);

            // The browser retries after 2 s if the stream drops; the hello names the connection, for publishes.
            await WriteAsync(response, "retry: 2000\nevent: nwui-hello\ndata: " + connection.Id + "\n\n", token);
            var reader = connection.Reader;
            while (!token.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(options.HeartbeatInterval);
                bool ready;
                try
                {
                    ready = await reader.WaitToReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    await response.Body.WriteAsync(Heartbeat, token);
                    await response.Body.FlushAsync(token);
                    continue;
                }

                if (!ready)
                {
                    // The buffer overflowed, or the bus missed messages: closing makes the app reconnect, and refetch on RealtimeReconnected.
                    return;
                }

                var text = new StringBuilder();
                while (reader.TryRead(out var envelope))
                {
                    text.Append("data: ").Append(envelope).Append("\n\n");
                }

                await WriteAsync(response, text.ToString(), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (IOException) when (token.IsCancellationRequested)
        {
        }
    }

    private static async Task WriteAsync(HttpResponse response, string text, CancellationToken token)
    {
        await response.Body.WriteAsync(Encoding.UTF8.GetBytes(text), token);
        await response.Body.FlushAsync(token);
    }

    // Reads at most limit bytes; null when the body is larger.
    private static async Task<byte[]?> ReadAsync(HttpContext context, int limit)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[Math.Min(limit + 1, 8192)];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private sealed class SseConnection : RealtimeConnection
    {
        private readonly Channel<string> channel;

        public SseConnection(string id, HttpContext context, string? userId, string? partition, ServerFormat format, int capacity)
            : base(id, context.User, userId, partition, format)
        {
            channel = Channel.CreateBounded<string>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
            });
        }

        public ChannelReader<string> Reader => channel.Reader;

        public override bool TrySend(string envelope)
        {
            if (channel.Writer.TryWrite(envelope))
            {
                return true;
            }

            Close();
            return false;
        }

        public override void Close() => channel.Writer.TryComplete();
    }
}
