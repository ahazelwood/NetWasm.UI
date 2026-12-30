using System;
using System.Globalization;
using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Ssr.App.Pages;

/// <summary>
/// A time as text, and an element that depends on it. The server renders both in UTC; hydration corrects the text without
/// a word, and replaces an element that is another one in the user's time zone, with a warning in the console.
/// </summary>
public sealed class TimePage : Component
{
    private static readonly DateTimeOffset Moment = new(2025, 7, 1, 0, 30, 0, TimeSpan.Zero);

    protected override Node Build()
    {
        var local = UserTime.From(Moment);
        return Section(
            H1("Time"),
            P(Id("moment"), local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            Div(Id("part"), local.Hour < 12 ? Strong("Morning") : Em("Evening")));
    }
}
