using System.Collections.Generic;
using System.Threading;
using NetWasm.UI.Workers;

namespace Metro;

/// <summary>Works out in a Web Worker how late trains will be while stations are closed.</summary>
[WorkerContract(Worker = "Metro.Simulation")]
public interface IDelayForecast
{
    /// <summary>
    /// Plays <paramref name="days"/> days with the <paramref name="closed"/> stations (indexes into
    /// <see cref="City.Stations"/>) and streams a <see cref="Forecast"/> that gets better as more days are played.
    /// </summary>
    IAsyncEnumerable<int[]> RunAsync(int[] closed, int days, int seed, CancellationToken cancellationToken = default);
}
