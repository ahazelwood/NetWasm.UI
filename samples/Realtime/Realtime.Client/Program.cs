using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Realtime;

namespace Realtime.Client;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        // Every IRealtimeEvent the app sees (ChatMessage and Announcement in Realtime.Shared) gets an EventChannel<T>.
        // The connection to /_nwui/live opens when the first channel is injected.
        builder.Services.AddRealtime(o => o.UseJson());

        var app = builder.Build();
        app.Mount<ChatRoot>("#app");
    }
}