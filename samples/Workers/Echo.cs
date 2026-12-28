#if DEBUG
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Browser;
using NetWasm.UI.Reactive;
using NetWasm.UI.Workers;
using Workers.Contracts;
using static NetWasm.UI.Html;

namespace Workers;

public static partial class Program
{
    /// <summary>For the E2E tests: shows <see cref="EchoCheck"/> in the element <c>#echo</c>.</summary>
    [JSExport("echo")]
    public static void Echo()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddWorker<IEcho>();
        builder.Build().Mount<EchoCheck>("#echo");
    }
}

/// <summary>Sends a <see cref="Sample"/> to the worker and names what came back wrong.</summary>
public sealed class EchoCheck : Component
{
    private readonly Signal<string> result = new("");

    protected override Node Build()
    {
        _ = RunAsync(Inject<IEcho>());
        return P(Text(() => result.Value));
    }

    private async Task RunAsync(IEcho echo)
    {
        try
        {
            result.Value = await CheckAsync(echo);
        }
        catch (Exception e)
        {
            result.Value = "Failed: " + e.Message;
        }
    }

    private static async Task<string> CheckAsync(IEcho echo)
    {
        var id = new Guid("00112233-4455-6677-8899-aabbccddeeff");
        var date = new DateTime(2024, 2, 28, 23, 59, 59, DateTimeKind.Utc).AddTicks(1);
        var moment = new DateTimeOffset(2024, 12, 31, 23, 59, 0, new TimeSpan(5, 30, 0));
        var got = await echo.NextAsync(new Sample
        {
            Price = -79228162514264337593543950.33m,
            Date = date,
            Moment = moment,
            Length = TimeSpan.FromTicks(123456789),
            Day = new DateOnly(2024, 2, 28),
            Time = new TimeOnly(23, 58, 59, 999),
            Id = id,
            Totals = new() { ["a"] = 0.10m, ["é"] = 1.5m },
            Seen = new Dictionary<Guid, DateTime?> { [id] = date, [Guid.Empty] = null },
        });

        var wrong = new List<string>();
        void Check(bool ok, string name)
        {
            if (!ok)
            {
                wrong.Add(name);
            }
        }

        Check(got.Price == -79228162514264337593543950.32m, "decimal");
        Check(got.Date == date.AddDays(1) && got.Date.Kind == DateTimeKind.Utc, "DateTime");
        Check(got.Moment == moment.AddMinutes(1) && got.Moment.Offset == moment.Offset, "DateTimeOffset");
        Check(got.Length.Ticks == -123456789, "TimeSpan");
        Check(got.Day == new DateOnly(2024, 2, 29), "DateOnly");
        Check(got.Time == new TimeOnly(23, 59, 59, 999), "TimeOnly");
        Check(got.Id == id, "Guid");
        Check(got.Totals is { Count: 2 } && got.Totals["a!"] == 0.20m && got.Totals["é!"] == 3m, "Dictionary");
        Check(got.Seen is { Count: 2 } && got.Seen[id] == date && got.Seen[Guid.Empty] is null, "IReadOnlyDictionary");
        return wrong.Count == 0 ? "all came back" : string.Join(", ", wrong);
    }
}
#endif
