using System;
using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.Text.Json;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Reads and writes the values of generated JSON codecs the way System.Text.Json's web defaults do, without its
/// serializer. Every read checks the token type and throws <see cref="FormatException"/> or <see cref="JsonException"/>
/// for anything else.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ServerJson
{
    /// <summary>Moves to the next token, which must exist.</summary>
    public static void Next(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            throw Invalid("the data ends early");
        }
    }

    /// <summary>Throws unless the current token is <paramref name="type"/>.</summary>
    public static void Expect(ref Utf8JsonReader reader, JsonTokenType type)
    {
        if (reader.TokenType != type)
        {
            throw Invalid("expected " + Name(type) + " but found " + Name(reader.TokenType));
        }
    }

    /// <summary>
    /// The index in <paramref name="names"/> (UTF-8, as written) of the current property name, or -1. Tries
    /// <paramref name="next"/> first, then every name exactly, then ignoring ASCII case; sets <paramref name="next"/> to the
    /// index after a match, so properties in written order are matched with one comparison each.
    /// </summary>
    public static int Match(ref Utf8JsonReader reader, byte[][] names, ref int next)
    {
        if ((uint)next < (uint)names.Length && reader.ValueTextEquals(names[next]))
        {
            return next++;
        }

        for (var i = 0; i < names.Length; i++)
        {
            if (reader.ValueTextEquals(names[i]))
            {
                next = i + 1;
                return i;
            }
        }

        var length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (length > 256)
        {
            return -1;
        }

        Span<byte> buffer = stackalloc byte[256];
        var name = buffer.Slice(0, reader.CopyString(buffer));
        for (var i = 0; i < names.Length; i++)
        {
            if (EqualsIgnoreAsciiCase(name, names[i]))
            {
                next = i + 1;
                return i;
            }
        }

        return -1;
    }

    /// <summary>Whether the current token is <c>null</c>.</summary>
    public static bool IsNull(ref Utf8JsonReader reader) => reader.TokenType == JsonTokenType.Null;

    /// <summary>Reads a boolean.</summary>
    public static bool ReadBoolean(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => throw Invalid("expected a boolean but found " + Name(reader.TokenType)),
    };

    /// <summary>Reads a string, or <c>null</c>.</summary>
    public static string? ReadString(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        Expect(ref reader, JsonTokenType.String);
        return reader.GetString();
    }

    /// <summary>Reads a number (or a number in a string).</summary>
    public static int ReadInt32(ref Utf8JsonReader reader)
    {
        var value = ReadInt64(ref reader);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : throw Invalid("a number is out of range");
    }

    /// <summary>Reads a number (or a number in a string).</summary>
    public static long ReadInt64(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.TryGetInt64(out var number) ? number : throw Invalid("a number is not a whole number in range");
        }

        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        return Utf8Parser.TryParse(text, out long value, out var used) && used == text.Length
            ? value
            : throw Invalid("a string is not a whole number");
    }

    /// <summary>Reads a number (or a number in a string).</summary>
    public static ulong ReadUInt64(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.TryGetUInt64(out var number) ? number : throw Invalid("a number is not a whole number in range");
        }

        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        return Utf8Parser.TryParse(text, out ulong value, out var used) && used == text.Length
            ? value
            : throw Invalid("a string is not a whole number");
    }

    /// <summary>Reads a number (or a number in a string) in a range.</summary>
    public static long ReadInt64(ref Utf8JsonReader reader, long minimum, long maximum)
    {
        var value = ReadInt64(ref reader);
        return value >= minimum && value <= maximum ? value : throw Invalid("a number is out of range");
    }

    /// <summary>Reads a number (or a number in a string) up to a maximum.</summary>
    public static ulong ReadUInt64(ref Utf8JsonReader reader, ulong maximum)
    {
        var value = ReadUInt64(ref reader);
        return value <= maximum ? value : throw Invalid("a number is out of range");
    }

    /// <summary>Reads a number (or a number in a string).</summary>
    public static double ReadDouble(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.GetDouble();
        }

        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        return Utf8Parser.TryParse(text, out double value, out var used) && used == text.Length
            ? value
            : throw Invalid("a string is not a number");
    }

    /// <summary>Reads a number (or a number in a string).</summary>
    public static float ReadSingle(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.GetSingle();
        }

        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        return Utf8Parser.TryParse(text, out float value, out var used) && used == text.Length
            ? value
            : throw Invalid("a string is not a number");
    }

    /// <summary>Reads a number (or a number in a string).</summary>
    public static decimal ReadDecimal(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.GetDecimal();
        }

        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        return Utf8Parser.TryParse(text, out decimal value, out var used) && used == text.Length
            ? value
            : throw Invalid("a string is not a number");
    }

    /// <summary>Reads a GUID string.</summary>
    public static Guid ReadGuid(ref Utf8JsonReader reader)
    {
        Expect(ref reader, JsonTokenType.String);
        return reader.GetGuid();
    }

    /// <summary>Reads an ISO 8601 date and time string.</summary>
    public static DateTime ReadDateTime(ref Utf8JsonReader reader)
    {
        Expect(ref reader, JsonTokenType.String);
        return reader.GetDateTime();
    }

    /// <summary>Reads an ISO 8601 date and time string with an offset.</summary>
    public static DateTimeOffset ReadDateTimeOffset(ref Utf8JsonReader reader)
    {
        Expect(ref reader, JsonTokenType.String);
        return reader.GetDateTimeOffset();
    }

    /// <summary>Reads a <c>yyyy-MM-dd</c> date.</summary>
    public static DateOnly ReadDateOnly(ref Utf8JsonReader reader)
    {
        Expect(ref reader, JsonTokenType.String);
        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        if (text.Length != 10 || text[4] != '-' || text[7] != '-'
            || !Digits(text.Slice(0, 4), out var year) || !Digits(text.Slice(5, 2), out var month) || !Digits(text.Slice(8, 2), out var day)
            || year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            throw Invalid("a string is not a yyyy-MM-dd date");
        }

        return new DateOnly(year, month, day);
    }

    /// <summary>Writes a <c>yyyy-MM-dd</c> date.</summary>
    public static void Write(Utf8JsonWriter writer, DateOnly value)
    {
        Span<byte> text = stackalloc byte[10];
        Format(text.Slice(0, 4), value.Year);
        text[4] = (byte)'-';
        Format(text.Slice(5, 2), value.Month);
        text[7] = (byte)'-';
        Format(text.Slice(8, 2), value.Day);
        writer.WriteStringValue(text);
    }

    /// <summary>Reads a <c>[-][d.]hh:mm:ss[.fffffff]</c> time span.</summary>
    public static TimeSpan ReadTimeSpan(ref Utf8JsonReader reader)
    {
        Expect(ref reader, JsonTokenType.String);
        Span<byte> buffer = stackalloc byte[64];
        var text = Quoted(in reader, buffer);
        return Utf8Parser.TryParse(text, out TimeSpan value, out var used, 'c') && used == text.Length
            ? value
            : throw Invalid("a string is not a time span");
    }

    /// <summary>Writes a <c>[-][d.]hh:mm:ss[.fffffff]</c> time span.</summary>
    public static void Write(Utf8JsonWriter writer, TimeSpan value)
    {
        Span<byte> text = stackalloc byte[32];
        Utf8Formatter.TryFormat(value, text, out var written, 'c');
        writer.WriteStringValue(text.Slice(0, written));
    }

    /// <summary>Reads an <c>hh:mm:ss[.fffffff]</c> time of day.</summary>
    public static TimeOnly ReadTimeOnly(ref Utf8JsonReader reader)
    {
        var value = ReadTimeSpan(ref reader);
        return value.Ticks is >= 0 and < TimeSpan.TicksPerDay ? new TimeOnly(value.Ticks) : throw Invalid("a string is not a time of day");
    }

    /// <summary>Writes an <c>hh:mm:ss[.fffffff]</c> time of day.</summary>
    public static void Write(Utf8JsonWriter writer, TimeOnly value) => Write(writer, value.ToTimeSpan());

    /// <summary>Reads base64 bytes, or <c>null</c>.</summary>
    public static byte[]? ReadBytes(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        Expect(ref reader, JsonTokenType.String);
        return reader.GetBytesFromBase64();
    }

    /// <summary>The exception generated codecs throw for a value they cannot read.</summary>
    public static FormatException Invalid(string problem) => new("Invalid JSON: " + problem + ".");

    // The unescaped bytes of the current string token, copied when escaped or split; numbers in strings are short.
    private static ReadOnlySpan<byte> Quoted(in Utf8JsonReader reader, Span<byte> buffer)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw Invalid("expected a string but found " + Name(reader.TokenType));
        }

        if (!reader.HasValueSequence && !reader.ValueIsEscaped)
        {
            return reader.ValueSpan;
        }

        if ((reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length) > buffer.Length)
        {
            throw Invalid("a string is too long");
        }

        return buffer.Slice(0, reader.CopyString(buffer));
    }


    private static bool Digits(ReadOnlySpan<byte> text, out int value)
    {
        value = 0;
        foreach (var c in text)
        {
            if (c is < (byte)'0' or > (byte)'9')
            {
                return false;
            }

            value = (value * 10) + (c - '0');
        }

        return true;
    }

    private static void Format(Span<byte> text, int value)
    {
        for (var i = text.Length - 1; i >= 0; i--)
        {
            text[i] = (byte)('0' + (value % 10));
            value /= 10;
        }
    }

    private static bool EqualsIgnoreAsciiCase(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x != y && ((x | 0x20) != (y | 0x20) || (x | 0x20) is < (byte)'a' or > (byte)'z'))
            {
                return false;
            }
        }

        return true;
    }

    private static string Name(JsonTokenType type) => type switch
    {
        JsonTokenType.StartObject => "an object",
        JsonTokenType.StartArray => "an array",
        JsonTokenType.String => "a string",
        JsonTokenType.Number => "a number",
        JsonTokenType.True or JsonTokenType.False => "a boolean",
        JsonTokenType.Null => "null",
        JsonTokenType.PropertyName => "a property name",
        _ => "the end of the data",
    };
}
