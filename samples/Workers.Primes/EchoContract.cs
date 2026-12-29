#if DEBUG
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI.Workers;

namespace Workers.Contracts;

/// <summary>
/// For the E2E tests, which run the Debug build: types the page itself doesn't send. The app compiles this file too:
/// Workers.Contracts targets netstandard2.1, which has no DateOnly and TimeOnly.
/// </summary>
[WorkerContract(Worker = "Workers.Primes")]
public interface IEcho
{
    /// <summary>Returns each value changed a little, so the worker has read it.</summary>
    Task<Sample> NextAsync(Sample sample);
}

public sealed class Sample
{
    public decimal Price { get; set; }

    public DateTime Date { get; set; }

    public DateTimeOffset Moment { get; set; }

    public TimeSpan Length { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly Time { get; set; }

    public Guid Id { get; set; }

    public Dictionary<string, decimal>? Totals { get; set; }

    public IReadOnlyDictionary<Guid, DateTime?>? Seen { get; set; }
}
#endif
