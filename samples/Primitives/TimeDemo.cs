using System;
using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>Times in the user's time zone (<see cref="UserTime"/>): now, today, and any moment given in milliseconds since 1970.</summary>
public sealed class TimeDemo : Component
{
    private readonly Signal<string> moment = new("0");
    private readonly Signal<string> converted = new("");
    private readonly Signal<string> now = new("");

    protected override Node Build() => Section(Id("time-demo"),
        H2("The user's time"),
        Input(Id("time-moment"), Attr("aria-label", "Milliseconds since 1970"), Attr("inputmode", "numeric"),
            Value(() => moment.Value), OnInput(e => moment.Value = e.Value)),
        Button(Id("time-convert"), Type("button"), "Convert", OnClick(() =>
        {
            var utc = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(moment.Value, CultureInfo.InvariantCulture));
            converted.Value = Show(UserTime.From(utc)) + " " + (UserTime.FromUtc(utc.UtcDateTime) == utc ? "same" : "other");
        })),
        Button(Id("time-now"), Type("button"), "Now", OnClick(() =>
            now.Value = Show(UserTime.Now) + " " + UserTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
        P(Id("time-converted"), Text(() => converted.Value)),
        P(Id("time-current"), Text(() => now.Value)));

    private static string Show(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);
}
