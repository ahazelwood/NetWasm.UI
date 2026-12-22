using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Data;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasmBench;

public static partial class Program
{
    private const int Operations = 10_000;

    private static readonly QueryTransfer<string> Text = new("v1", static s => s, static s => s);
    // Generated query helpers keep the operation's key in a static field and add the arguments per read.
    private static readonly QueryKey Search = QueryKey.Create("quotes.search.v1");
    private static readonly Func<CancellationToken, Task<string>> Fetch = static _ => Task.FromResult("value");

    // "queries": what NwUi.Data costs on its hot paths, per operation: building a key, reading a loaded query, and a
    // reader joining (and leaving) an entry that another reader keeps loaded. Each line is: case, bytes allocated per
    // operation, nanoseconds per operation (the fastest of five runs).
    private static int Queries()
    {
        Renderer.Initialize(Host);
        var host = new ScopeHost();
        App.Mount(host, "#main", new Services().Add(new QueryClient()));
        var scope = host.Scope;
        var term = "read";
        var request = new QueryRequest<string>(Search.With(term), Fetch) { Transfer = Text };
        var held = scope.Run(() => Query.Create(request));
        _ = held.Value;

        PerOperation("key", () => _ = Search.With(term));
        PerOperation("read", () => _ = held.Value);
        PerOperation("subscribe + dispose", () => scope.Run(() => Query.Create(request)).Dispose());
        PerOperation("key + request + subscribe + dispose", () => scope.Run(
            () => Query.Create(new QueryRequest<string>(Search.With(term), Fetch) { Transfer = Text })).Dispose());
        PerOperation("resource (for comparison) + dispose", () => scope.Run(() => Resource.Create(Fetch)).Dispose());
        return 0;
    }

    private static void PerOperation(string name, Action operation)
    {
        long allocated = 0;
        var fastest = long.MaxValue;
        for (var run = 0; run < 5; run++)
        {
            GC.Collect();
            var before = GC.GetTotalAllocatedBytes();
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var i = 0; i < Operations; i++)
            {
                operation();
            }

            fastest = Math.Min(fastest, System.Diagnostics.Stopwatch.GetTimestamp() - start);
            allocated = GC.GetTotalAllocatedBytes() - before;
        }

        Console.WriteLine(
            name + "\t" + (allocated / Operations).ToString(CultureInfo.InvariantCulture) + "\t" +
            (fastest * 1_000_000_000 / System.Diagnostics.Stopwatch.Frequency / Operations).ToString(CultureInfo.InvariantCulture));
    }

    // A component that only leaves a scope (under the app's services) for the cases to run in.
    private sealed class ScopeHost : Component
    {
        public Scope Scope { get; private set; } = null!;

        protected override Node Build()
        {
            Scope = new Scope();
            return Html.Text("");
        }
    }
}
