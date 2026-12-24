using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace Primitives;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        BrowserApp.Start(new App(), "#app");
        // A root of its own, so the focus tests' demo leaves App's generated code (a generator snapshot) as it is.
        BrowserApp.Start(new FocusMoveDemo(), "#focus-move");
        // A root of its own, so the cycle test's demo leaves App's generated code (a generator snapshot) as it is.
        BrowserApp.Start(new CycleGuardDemo(), "#cycle-guard");
        BrowserApp.Start(new KeyedThrowDemo(), "#keyed-throw");
    }
}
