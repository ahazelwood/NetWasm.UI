using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Workers;

namespace Metro;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddWorker<IDelayForecast>();
        builder.Services.AddSingleton<ControlRoom>();
        builder.AddRouting();
        builder.Build().Mount<MetroPage>("#app");
    }
}
