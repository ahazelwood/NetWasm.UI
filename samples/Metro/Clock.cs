namespace Metro;

/// <summary>Times as text. Written out here because .NET's formatting brings in culture data the page doesn't need.</summary>
internal static class Clock
{
    /// <summary>"08:05".</summary>
    public static string Text(double seconds) => Two(Minutes(seconds) / 60) + ":" + Two(Minutes(seconds) % 60);

    /// <summary>"0805", for the page's address.</summary>
    public static string Compact(double seconds) => Two(Minutes(seconds) / 60) + Two(Minutes(seconds) % 60);

    /// <summary>Reads "0805" as seconds since midnight; null when it isn't a time the metro runs.</summary>
    public static int? Parse(string? text)
    {
        if (text is not { Length: 4 } || Number(text) is not { } number || number % 100 > 59)
        {
            return null;
        }

        var seconds = (number / 100 * 60 + number % 100) * 60;
        return seconds is >= Timetable.Open and < Timetable.Close ? seconds : null;
    }

    /// <summary>A whole number written in digits, or null.</summary>
    public static int? Number(string text)
    {
        var value = 0;
        foreach (var c in text)
        {
            if (c is < '0' or > '9' || value > 100_000)
            {
                return null;
            }

            value = value * 10 + (c - '0');
        }

        return text.Length == 0 ? null : value;
    }

    /// <summary>"40 s" or "2 min 30 s".</summary>
    public static string Length(int seconds)
    {
        var minutes = seconds / 60;
        var rest = seconds % 60;
        return minutes == 0 ? rest.ToString() + " s" : minutes.ToString() + " min" + (rest == 0 ? "" : " " + rest.ToString() + " s");
    }

    private static int Minutes(double seconds) => (int)(seconds / 60);

    private static string Two(int value) => value < 10 ? "0" + value.ToString() : value.ToString();
}
