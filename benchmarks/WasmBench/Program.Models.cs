using System;
using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Dom;

namespace NetWasmBench;

// "models [filter] [runs]": one edit in a keyed list of 1,000 and 10,000 rows, by a signal of a list (today), a
// SignalList and a SignalList of [Reactive] items (ModelCases). Each run starts from a freshly filled list (not
// timed). A line ends with "WRONG" if the list's length after the edit is not what the edit should leave. This host
// drops the render batches, so the rendered rows are checked by the unit tests (ModelCasesTests) and by the browser
// driver (ModelsDriver), which run these same cases.
public static partial class Program
{
    private static int Models(string[] args)
    {
        if (args.Length > 1)
        {
            filter = args[1];
        }

        if (args.Length > 2)
        {
            runs = int.Parse(args[2], CultureInfo.InvariantCulture);
        }

        Renderer.Initialize(Host);
        var models = new ModelsApp();
        App.Mount(models, "#main");

        foreach (var n in new[] { 1000, 10000 })
        {
            var size = n.ToString("N0", CultureInfo.InvariantCulture) + ": ";
            foreach (var name in ModelCases.Names)
            {
                Case(size + name, () => ModelCases.Prepare(models, name, n), () => ModelCases.Run(models, name, n), batched: false,
                    suffix: () => ModelCases.Count(models, name) == ModelCases.ExpectedCount(name, n) ? string.Empty : "\tWRONG");
            }
        }

        return 0;
    }
}
