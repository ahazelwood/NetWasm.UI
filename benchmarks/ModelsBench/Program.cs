using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace NetWasmBench;

// The ModelCases edits in a browser, rendered into the page's DOM.
public static partial class Program
{
    private static ModelsApp app = null!;

    [JSExport("start")]
    public static void Start()
    {
        app = new ModelsApp();
        BrowserApp.Start(app, "#main");
    }

    [JSExport("prepare")]
    public static void Prepare(string name, int n) => ModelCases.Prepare(app, name, n);

    [JSExport("run")]
    public static void Run(string name, int n) => ModelCases.Run(app, name, n);

    [JSExport("expected")]
    public static string Expected(string name) => ModelCases.Expected(app, name);

    [JSExport("container")]
    public static string Container(string name) => ModelCases.Container(name);
}
