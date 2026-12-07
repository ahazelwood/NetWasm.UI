using System;
using System.Globalization;

namespace NetWasm.UI;

/// <summary>
/// The fixed text forms the date and time inputs use (<c>yyyy-MM-dd</c>, <c>HH:mm</c>, <c>yyyy-MM-ddTHH:mm</c>), parsed
/// and formatted without culture data. Binders and template attribute values (<c>value="@date"</c>) share them, so an
/// option's value and the binder that reads it agree.
/// </summary>
internal static class ValueText
{
    /// <summary><c>yyyy-MM-ddTHH:mm</c>, with <c>:ss</c> when the seconds aren't zero and <c>.fff</c> when the milliseconds aren't.</summary>
    public static string FormatDateTime(DateTime dt) => FormatDate(dt) + "T" + FormatTime(dt.TimeOfDay);

    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public static string FormatDate(DateTime dt) => Pad(dt.Year, 4) + "-" + Pad(dt.Month, 2) + "-" + Pad(dt.Day, 2);

    /// <summary><c>HH:mm</c>, with <c>:ss</c> when the seconds aren't zero and <c>.fff</c> when the milliseconds aren't.</summary>
    public static string FormatTime(TimeSpan t) =>
        Pad(t.Hours, 2) + ":" + Pad(t.Minutes, 2)
        + (t.Seconds == 0 && t.Milliseconds == 0 ? string.Empty
            : ":" + Pad(t.Seconds, 2) + (t.Milliseconds == 0 ? string.Empty : "." + Pad(t.Milliseconds, 3)));

    /// <summary><c>yyyy-MM-ddTHH:mm</c>, optionally with <c>:ss</c> and 1 to 3 fraction digits.</summary>
    public static bool TryParseDateTime(string text, out DateTime value)
    {
        value = default;
        if (text is null || text.Length < 16 || text[10] != 'T'
            || !TryParseDate(text.Substring(0, 10), out var date) || !TryParseTime(text.Substring(11), out var time))
        {
            return false;
        }

        value = date + time;
        return true;
    }

    /// <summary><c>yyyy-MM-dd</c>, as a <see cref="DateTime"/> at midnight with <see cref="DateTimeKind.Unspecified"/>.</summary>
    public static bool TryParseDate(string text, out DateTime value)
    {
        value = default;
        if (text is null || text.Length != 10 || text[4] != '-' || text[7] != '-'
            || !Digits(text, 0, 4, out var year) || !Digits(text, 5, 2, out var month) || !Digits(text, 8, 2, out var day)
            || year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        value = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
        return true;
    }

    /// <summary><c>HH:mm</c>, optionally with <c>:ss</c> and 1 to 3 fraction digits; 00:00 to 23:59:59.999.</summary>
    public static bool TryParseTime(string text, out TimeSpan value)
    {
        value = default;
        if (text is null || text.Length < 5 || text[2] != ':'
            || !Digits(text, 0, 2, out var hour) || !Digits(text, 3, 2, out var minute) || hour > 23 || minute > 59)
        {
            return false;
        }

        var second = 0;
        var millisecond = 0;
        if (text.Length > 5)
        {
            if (text.Length < 8 || text[5] != ':' || !Digits(text, 6, 2, out second) || second > 59)
            {
                return false;
            }

            if (text.Length > 8)
            {
                var fraction = text.Length - 9;
                if (text[8] != '.' || fraction < 1 || fraction > 3 || !Digits(text, 9, fraction, out millisecond))
                {
                    return false;
                }

                for (var i = fraction; i < 3; i++)
                {
                    millisecond *= 10;
                }
            }
        }

        value = new TimeSpan(0, hour, minute, second, millisecond);
        return true;
    }

    /// <summary><c>yyyy-MM</c>, the form of <c>&lt;input type="month"&gt;</c>.</summary>
    public static string FormatMonth(DateTime dt) => Pad(dt.Year, 4) + "-" + Pad(dt.Month, 2);

    /// <summary><c>yyyy-MM</c>, as the first day of that month at midnight.</summary>
    public static bool TryParseMonth(string text, out DateTime value)
    {
        value = default;
        if (text is null || text.Length != 7 || text[4] != '-'
            || !Digits(text, 0, 4, out var year) || !Digits(text, 5, 2, out var month) || year < 1 || month < 1 || month > 12)
        {
            return false;
        }

        value = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        return true;
    }

    /// <summary>
    /// <c>yyyy-Www</c>, the ISO 8601 week <c>&lt;input type="week"&gt;</c> uses: weeks start on Monday, and week 1 is
    /// the week with the year's first Thursday, so a date near New Year can belong to the other year's week.
    /// </summary>
    public static string FormatWeek(DateTime dt)
    {
        var thursday = dt.Date.AddDays(3 - MondayBased(dt));
        return Pad(thursday.Year, 4) + "-W" + Pad(((thursday.DayOfYear - 1) / 7) + 1, 2);
    }

    /// <summary><c>yyyy-Www</c>, as the Monday of that ISO week at midnight.</summary>
    public static bool TryParseWeek(string text, out DateTime value)
    {
        value = default;
        if (text is null || text.Length != 8 || text[4] != '-' || text[5] != 'W'
            || !Digits(text, 0, 4, out var year) || !Digits(text, 6, 2, out var week) || year < 1 || year > 9998 || week < 1)
        {
            return false;
        }

        var monday = WeekOneMonday(year).AddDays((week - 1) * 7);
        if (week > 52 && WeekOneMonday(year + 1) <= monday)
        {
            return false;
        }

        value = DateTime.SpecifyKind(monday, DateTimeKind.Unspecified);
        return true;
    }

#if NET6_0_OR_GREATER
    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public static string FormatDate(DateOnly d) => FormatDate(d.ToDateTime(TimeOnly.MinValue));

    /// <summary><c>yyyy-MM-dd</c>, as a <see cref="DateOnly"/>.</summary>
    public static bool TryParseDateOnly(string text, out DateOnly value)
    {
        var ok = TryParseDate(text, out DateTime date);
        value = ok ? DateOnly.FromDateTime(date) : default;
        return ok;
    }

    /// <summary><c>HH:mm</c>, with <c>:ss</c> when the seconds aren't zero and <c>.fff</c> when the milliseconds aren't.</summary>
    public static string FormatTime(TimeOnly t) => FormatTime(t.ToTimeSpan());

    /// <summary><c>HH:mm</c>, optionally with <c>:ss</c> and 1 to 3 fraction digits, as a <see cref="TimeOnly"/>.</summary>
    public static bool TryParseTimeOnly(string text, out TimeOnly value)
    {
        var ok = TryParseTime(text, out TimeSpan time);
        value = ok ? TimeOnly.FromTimeSpan(time) : default;
        return ok;
    }
#endif

    // Monday = 0 … Sunday = 6.
    private static int MondayBased(DateTime dt) => ((int)dt.DayOfWeek + 6) % 7;

    // The Monday of ISO week 1: the week that holds 4 January.
    private static DateTime WeekOneMonday(int year)
    {
        var jan4 = new DateTime(year, 1, 4);
        return jan4.AddDays(-MondayBased(jan4));
    }

    private static bool Digits(string text, int start, int length, out int value)
    {
        value = 0;
        for (var i = start; i < start + length; i++)
        {
            var c = text[i];
            if (c < '0' || c > '9')
            {
                return false;
            }

            value = (value * 10) + (c - '0');
        }

        return true;
    }

    private static string Pad(int value, int width)
    {
        var s = value.ToString(CultureInfo.InvariantCulture);
        return s.Length >= width ? s : new string('0', width - s.Length) + s;
    }
}
