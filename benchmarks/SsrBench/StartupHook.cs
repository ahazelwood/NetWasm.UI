using System.Globalization;

#pragma warning disable CA1050 // The runtime looks for a StartupHook type outside any namespace.
/// <summary>
/// Loaded into the Weather server by <c>DOTNET_STARTUP_HOOKS</c> for <c>SsrBench weather --throughput 1</c>: answers
/// each line on its stdin with the process's allocated bytes, so the harness measures the server's allocations.
/// </summary>
internal static class StartupHook
#pragma warning restore CA1050
{
    public const string Variable = "SSRBENCH_ALLOCATIONS";
    public const string Prefix = "ssrbench-allocated ";

    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            return;
        }

        new Thread(() =>
        {
            while (Console.In.ReadLine() is not null)
            {
                Console.Out.WriteLine(Prefix + GC.GetTotalAllocatedBytes(precise: true).ToString(CultureInfo.InvariantCulture));
                Console.Out.Flush();
            }
        })
        { IsBackground = true, Name = "SsrBench allocations" }.Start();
    }
}
