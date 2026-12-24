using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Workers;
using Workers.Contracts;

namespace Workers;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services
            .AddWorker<IPrimeWorker>()           // one worker that keeps its state
            .AddWorkerPool<IPrimeMath>(size: 4); // four workers for parallel, stateless calls
        var app = builder.Build();
        // An instance: Mount<PrimesPage>() doesn't compile yet for a root written in a .nwui file.
        app.Mount(new PrimesPage(), "#app");
    }
}
