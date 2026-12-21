using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace LazyRouting;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        BrowserApp.Start(new AppRoot(), "#app");
    }
}
