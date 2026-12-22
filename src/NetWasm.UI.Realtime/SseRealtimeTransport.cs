using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

// The default transport: one EventSource (realtime.mjs) for the app, and publishes as fetch POSTs.
internal sealed class SseRealtimeTransport : IRealtimeTransport
{
    private const string Module = "nwui.realtime";
    private static SseRealtimeTransport? current;
    private JSSubscription? subscription;
    private IRealtimeReceiver? receiver;

    public void Connect(string url, ServerFormat format, IRealtimeReceiver receiver)
    {
        this.receiver = receiver;
        current = this;
        subscription ??= SubscribeJs(Dispatch);
        ConnectJs(format == ServerFormat.MessagePack ? url + (url.IndexOf('?') < 0 ? "?f=mp" : "&f=mp") : url);
    }

    public void Disconnect()
    {
        if (subscription is not null)
        {
            DisconnectJs();
        }
    }

    public async Task PublishAsync(string url, RealtimePublication publication, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var type = publication.Format == ServerFormat.MessagePack ? "application/vnd.msgpack" : "application/json";
        var status = await PublishJs(url + "/publish", type, publication.EventId + "@" + publication.Signature, publication.To.ToString(), publication.Payload);
        if (status < 200 || status > 299)
        {
            throw new RealtimePublishException(status);
        }
    }

    public void Dispose()
    {
        Disconnect();
        subscription?.Dispose();
        subscription = null;
        receiver = null;
        if (current == this)
        {
            current = null;
        }
    }

    private static void Dispatch(string data)
    {
        if (current?.receiver is not { } r)
        {
            return;
        }

        if (data.Length > 0 && data[0] == '@')
        {
            r.OnConnected(data.Substring(1));
        }
        else
        {
            r.OnMessage(data);
        }
    }

    [JSImport("subscribe", Module)]
    private static extern JSSubscription SubscribeJs(Action<string> dispatch);

    [JSImport("connect", Module)]
    private static extern void ConnectJs(string url);

    [JSImport("disconnect", Module)]
    private static extern void DisconnectJs();

    [JSImport("publish", Module)]
    private static extern Task<int> PublishJs(string url, string contentType, string eventType, string to, byte[] body);
}
