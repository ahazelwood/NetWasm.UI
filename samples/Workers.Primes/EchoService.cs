#if DEBUG
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI.Workers;
using Workers.Contracts;

namespace Workers.Primes;

[WorkerService]
public sealed class EchoService : IEcho
{
    public Task<Sample> NextAsync(Sample sample)
    {
        var totals = new Dictionary<string, decimal>();
        foreach (var (name, total) in sample.Totals!)
        {
            totals[name + "!"] = total * 2;
        }

        return Task.FromResult(new Sample
        {
            Price = sample.Price + 0.01m,
            Date = sample.Date.AddDays(1),
            Moment = sample.Moment.AddMinutes(1),
            Length = -sample.Length,
            Day = sample.Day.AddDays(1),
            Time = sample.Time.AddMinutes(1),
            Id = sample.Id,
            Totals = totals,
            Seen = sample.Seen,
        });
    }
}
#endif
