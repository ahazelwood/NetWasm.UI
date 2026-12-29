using System.Runtime.InteropServices.JavaScript;
using Darkroom.Contracts;
using NetWasm.UI.Browser;
using NetWasm.UI.Workers;

namespace Darkroom;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddWorkerPool<IPhotoFilter>(PhotoDesk.Workers);
        builder.Services.AddSingleton<PhotoDesk>();
        builder.Build().Mount<DarkroomPage>("#app");
    }
}
