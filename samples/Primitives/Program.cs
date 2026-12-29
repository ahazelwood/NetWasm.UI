using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace Primitives;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var app = NetWasmApp.CreateBuilder().Build();
        app.Mount<App>("#app");
        // A root of its own, so the focus tests' demo leaves App's generated code (a generator snapshot) as it is.
        app.Mount<FocusMoveDemo>("#focus-move");
        // A root of its own, so the cycle test's demo leaves App's generated code (a generator snapshot) as it is.
        app.Mount<CycleGuardDemo>("#cycle-guard");
        app.Mount<KeyedThrowDemo>("#keyed-throw");
        app.Mount<TargetDemo>("#target");
        app.Mount<TimeDemo>("#time");
        app.Mount<FormResetDemo>("#form-reset");
    }
}
