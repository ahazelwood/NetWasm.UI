using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Workers;
using Tsp.Contracts;

namespace Tsp;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        // navigator.hardwareConcurrency - 1 workers, each running one solver at a time.
        builder.Services.AddWorkerPool<ITspSolver>();
        var app = builder.Build();
        // An instance: Mount<TspPage>() doesn't compile yet for a root written in a .nwui file.
        app.Mount(new TspPage(), "#app");
    }
}
