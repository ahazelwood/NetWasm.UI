using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetWasm.UI.Realtime;

// Subscribes the node to the bus before the server accepts requests, and unsubscribes when it stops.
internal sealed class RealtimeBusListener(RealtimeHub hub, ILogger<RealtimeBusListener> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!hub.Mapped)
        {
            return;
        }

        try
        {
            await hub.EnsureSubscribedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The rest of the app works without the bus. Each connecting browser app tries again, and gets 500 until it works.
            logger.LogError(e, "Could not subscribe to the realtime bus {Bus}. Browser apps cannot connect to realtime events until it works.", hub.Bus.GetType().Name);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => hub.UnsubscribeAsync(cancellationToken);
}
