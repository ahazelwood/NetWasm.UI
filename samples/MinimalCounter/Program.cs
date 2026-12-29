using System.Runtime.InteropServices.JavaScript;
#if !STEP_EMPTY
using NetWasm.UI.Browser;
#endif

namespace MinimalCounter;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
#if STEP_STATIC
        NetWasmApp.Run<StaticApp>();
#elif STEP_COUNTER
        NetWasmApp.Run<CounterApp>();
#elif STEP_ROUTED
        var builder = NetWasmApp.CreateBuilder();
        builder.AddRouting();
        builder.Build().Mount<RoutedApp>("#app");
#endif
    }
}
