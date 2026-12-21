using System;

namespace NetWasm.UI;

/// <summary>
/// UTF-8 for the strings NetWasm.UI exchanges with the page (op batches, event payloads) and for percent-encoding
/// (<see cref="Routing.Url"/>). <c>Encoding.UTF8</c> writes and reads the same bytes, but in a NetWasm module it brings
/// the whole encoder and decoder of the base library with it (fallback buffers, <c>Rune</c>, exception formatting),
/// several times the size of this class.
/// </summary>
/// <remarks>
/// The replacement rules are <c>Encoding.UTF8</c>'s, which are the browser's too: a lone surrogate is written as
/// U+FFFD, and each maximal invalid subsequence of bytes reads as one U+FFFD (the WHATWG UTF-8 decoder).
/// </remarks>
internal static class Utf8
{
    private const char Replacement = '\uFFFD';

    // Up to this many bytes, GetString decodes into a stack buffer (512 bytes of stack).
    private const int StackChars = 256;

    /// <summary>The number of bytes <paramref name="value"/> takes from <paramref name="start"/> on.</summary>
    internal static int Count(string value, int start = 0)
    {
        var count = 0;
        for (var i = start; i < value.Length; i++)
        {
            var c = value[i];
            if (c < 0x80)
            {
                count++;
            }
            else if (c < 0x800)
            {
                count += 2;
            }
            else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                count += 4;
                i++;
            }
            else
            {
                // Any other char, a lone surrogate included (written as U+FFFD, also three bytes).
                count += 3;
            }
        }

        return Checked(count);
    }

    // A string has at most 2^30 chars and a char at most 3 bytes here, so a count can pass int.MaxValue only once and
    // lands negative: one check finds it. Encoding.UTF8 throws for such a string too, and a negative count must not
    // reach a buffer size. A method of its own so a test can reach it without a 1.4 GB string.
    internal static int Checked(int count) => count >= 0 ? count : throw new OverflowException();

    /// <summary>
    /// Writes <paramref name="value"/> as UTF-8 into <paramref name="buffer"/> at <paramref name="at"/>, which must
    /// have room for <see cref="Count"/> bytes. Returns the number of bytes written.
    /// </summary>
    internal static int Write(string value, byte[] buffer, int at)
    {
        var p = at;
        for (var i = 0; i < value.Length; i++)
        {
            int c = value[i];
            if (c < 0x80)
            {
                buffer[p++] = (byte)c;
                continue;
            }

            if (c < 0x800)
            {
                buffer[p++] = (byte)(0xC0 | (c >> 6));
                buffer[p++] = (byte)(0x80 | (c & 0x3F));
                continue;
            }

            if (char.IsHighSurrogate((char)c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                // Not char.ConvertToUtf32: the pair is already checked, and its argument checks bring exception code.
                var cp = 0x10000 + ((c - 0xD800) << 10) + (value[++i] - 0xDC00);
                buffer[p++] = (byte)(0xF0 | (cp >> 18));
                buffer[p++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                buffer[p++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                buffer[p++] = (byte)(0x80 | (cp & 0x3F));
                continue;
            }

            if (char.IsSurrogate((char)c))
            {
                c = Replacement;
            }

            buffer[p++] = (byte)(0xE0 | (c >> 12));
            buffer[p++] = (byte)(0x80 | ((c >> 6) & 0x3F));
            buffer[p++] = (byte)(0x80 | (c & 0x3F));
        }

        return p - at;
    }

    /// <summary><paramref name="value"/> as UTF-8 bytes.</summary>
    internal static byte[] GetBytes(string value)
    {
        if (value.Length == 0)
        {
            return [];
        }

        var bytes = new byte[Count(value)];
        Write(value, bytes, 0);
        return bytes;
    }

    /// <summary>Reads <paramref name="count"/> bytes of UTF-8 from <paramref name="bytes"/> at <paramref name="index"/>.</summary>
    internal static string GetString(byte[] bytes, int index, int count)
    {
        // Event payloads come from the page, so a length can be anything: check the range before sizing the buffer
        // by it, as Encoding.GetString does (a huge length must not allocate first and fail after).
        if (index < 0 || count < 0 || index > bytes.Length - count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        if (count == 0)
        {
            return string.Empty;
        }

        // A string never has more chars than its UTF-8 has bytes: a 4-byte sequence is two chars, and every other
        // sequence (or invalid byte) is one. Short strings (event keys and values, URL parts) decode on the stack, so
        // the string is the only allocation, as with Encoding.UTF8.
        Span<char> chars = count <= StackChars ? stackalloc char[StackChars] : new char[count];
        var n = 0;
        var i = index;
        var end = index + count;
        while (i < end)
        {
            int b = bytes[i++];
            if (b < 0x80)
            {
                chars[n++] = (char)b;
                continue;
            }

            // The WHATWG decoder: the lead byte sets how many continuation bytes follow and the range the first of
            // them must be in (which rules out overlong forms, surrogates and code points past U+10FFFF).
            int need, cp, lower = 0x80, upper = 0xBF;
            if (b is >= 0xC2 and <= 0xDF)
            {
                need = 1;
                cp = b & 0x1F;
            }
            else if (b is >= 0xE0 and <= 0xEF)
            {
                need = 2;
                cp = b & 0x0F;
                if (b == 0xE0)
                {
                    lower = 0xA0;
                }
                else if (b == 0xED)
                {
                    upper = 0x9F;
                }
            }
            else if (b is >= 0xF0 and <= 0xF4)
            {
                need = 3;
                cp = b & 0x07;
                if (b == 0xF0)
                {
                    lower = 0x90;
                }
                else if (b == 0xF4)
                {
                    upper = 0x8F;
                }
            }
            else
            {
                chars[n++] = Replacement;
                continue;
            }

            var read = 0;
            while (read < need && i < end && bytes[i] >= lower && bytes[i] <= upper)
            {
                cp = (cp << 6) | (bytes[i++] & 0x3F);
                lower = 0x80;
                upper = 0xBF;
                read++;
            }

            if (read < need)
            {
                // A sequence cut short: one U+FFFD for what was read, and the byte that broke it is read again
                // as the start of the next sequence.
                chars[n++] = Replacement;
                continue;
            }

            if (cp >= 0x10000)
            {
                cp -= 0x10000;
                chars[n++] = (char)(0xD800 + (cp >> 10));
                chars[n++] = (char)(0xDC00 + (cp & 0x3FF));
            }
            else
            {
                chars[n++] = (char)cp;
            }
        }

        return new string(chars.Slice(0, n));
    }
}
