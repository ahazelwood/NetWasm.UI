using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using NetWasm.UI.Workers;

namespace Metro.Simulation;

/// <summary>Runs a <see cref="DelaySimulation"/> in a Web Worker and streams the forecast as it gets better.</summary>
[WorkerService]
public sealed class DelayForecastService : IDelayForecast
{
    // Each update redraws the chart and moves trains, so a few a second are enough.
    private const int UpdateMs = 200;

    public async IAsyncEnumerable<int[]> RunAsync(int[] closed, int days, int seed, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var simulation = new DelaySimulation(closed, seed);
        var clock = Stopwatch.StartNew();
        var sent = 0L;
        while (simulation.Days < days)
        {
            simulation.PlayDay();
            // Lets a cancel from the page through: another station was closed, so this forecast is out of date.
            await Worker.YieldAsync(cancellationToken);
            if (simulation.Days < days && clock.ElapsedMilliseconds - sent >= UpdateMs)
            {
                sent = clock.ElapsedMilliseconds;
                yield return simulation.Result();
            }
        }

        yield return simulation.Result();
    }
}
