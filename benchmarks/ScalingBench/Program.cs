using System.Runtime.InteropServices.JavaScript;
using System.Text;
using NetWasm.UI.Browser;

namespace NetWasmBench;

public static partial class Program
{
    [JSExport("start")]
    public static void Start() => BrowserApp.Start(new ScalingApp(), "#main", "/");

    /// <summary>Runs the shared cases against the page's DOM and returns their lines.</summary>
    [JSExport("cases")]
    public static string Cases(string filter, int runs)
    {
        var lines = new StringBuilder();
        ScalingCases.Run(filter, runs, [1_000, 10_000], [100, 1_000, 4_000], line => lines.Append(line).Append('\n'));
        return lines.ToString();
    }

    [JSExport("showMenu")]
    public static void ShowMenu(int n) => ScalingCases.ShowMenu(n);
}
