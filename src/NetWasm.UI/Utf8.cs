using System;
#if NET
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
#endif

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
/// <para>An app can send every call to <c>Encoding.UTF8</c> instead (<c>NetWasmUIUseSystemUtf8</c>): see
/// Utf8.SystemEncoding.cs.</para>
/// </remarks>
internal static partial class Utf8
{
    private const char Replacement = '\uFFFD';

    // Up to this many bytes, GetString decodes into a stack buffer (512 bytes of stack).
    private const int StackChars = 256;

    /// <summary>The number of bytes <paramref name="value"/> takes from <paramref name="start"/> on.</summary>
    internal static int Count(string value, int start = 0)
    {
#if NET
        if (UseSystemUtf8)
        {
            return SystemCount(value, start);
        }

#endif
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
            else
            {
                // Three bytes for any other char, a lone surrogate included (written as U+FFFD), and four for a pair.
                count += 3;
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    count++;
                    i++;
                }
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
#if NET
        if (UseSystemUtf8)
        {
            return SystemWrite(value, buffer, at);
        }

#endif
        var p = at;
        for (var i = 0; i < value.Length; i++)
        {
            int cp = value[i];
            if (cp < 0x80)
            {
                buffer[p++] = (byte)cp;
                continue;
            }

            // The lead byte's marker and how many continuation bytes follow it. One loop writes all of them: each
            // byte stored in the module costs a bounds check and its throw, so one store per kind of byte, not one per
            // byte of each form, keeps this method small.
            int lead, more;
            if (cp < 0x800)
            {
                lead = 0xC0;
                more = 1;
            }
            else if (char.IsHighSurrogate((char)cp) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                // Not char.ConvertToUtf32: the pair is already checked, and its argument checks bring exception code.
                cp = 0x10000 + ((cp - 0xD800) << 10) + (value[++i] - 0xDC00);
                lead = 0xF0;
                more = 3;
            }
            else
            {
                if (char.IsSurrogate((char)cp))
                {
                    cp = Replacement;
                }

                lead = 0xE0;
                more = 2;
            }

            buffer[p++] = (byte)(lead | (cp >> (6 * more)));
            while (more-- > 0)
            {
                buffer[p++] = (byte)(0x80 | ((cp >> (6 * more)) & 0x3F));
            }
        }

        return p - at;
    }

    /// <summary><paramref name="value"/> as UTF-8 bytes.</summary>
    internal static byte[] GetBytes(string value)
    {
#if NET
        if (UseSystemUtf8)
        {
            return SystemGetBytes(value);
        }

#endif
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
#if NET
        if (UseSystemUtf8)
        {
            return SystemGetString(bytes, index, count);
        }

#endif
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
        // The stack buffer is sized to the input, not to StackChars: .NET zeroes every stackalloc, and zeroing 512 bytes
        // for a 20-byte URL part is wasted work.
        Span<char> chars = count <= StackChars ? stackalloc char[count] : new char[count];
        var n = 0;
        var i = index;
        var end = index + count;
#if NET
        // ASCII runs are copied 16 bytes at a time, as Encoding.UTF8 does: a byte-by-byte loop is several times slower
        // for a long input value. Only an ASCII byte starts a block, so text with no ASCII (Japanese) never pays for the
        // check. A block with a non-ASCII byte is still copied, but only its ASCII bytes before that byte count: the
        // byte loop below decodes just the accented letter, and the next ASCII byte starts a block again, so
        // mostly-ASCII text (most European languages) stays on the fast path.
        var wide = MemoryMarshal.Cast<char, ushort>(chars);
        var simd = Vector128.IsHardwareAccelerated;
#endif
        while (i < end)
        {
            int cp = bytes[i];
#if NET
            if (cp < 0x80 && simd && end - i >= 16)
            {
                // chars has a slot per input byte and n never passes the bytes read, so 16 more always fit, even
                // when only some of them are kept.
                do
                {
                    var block = Vector128.Create(bytes, i);
                    var (lower, upper) = Vector128.Widen(block);
                    lower.CopyTo(wide.Slice(n));
                    upper.CopyTo(wide.Slice(n + 8));
                    var high = block.ExtractMostSignificantBits();
                    if (high != 0)
                    {
                        // 0 only for a later block that starts with a non-ASCII byte: the loop then goes on at that
                        // byte, which the byte loop decodes, so it always moves forward.
                        var ascii = BitOperations.TrailingZeroCount(high);
                        i += ascii;
                        n += ascii;
                        break;
                    }

                    i += 16;
                    n += 16;
                }
                while (end - i >= 16);

                continue;
            }
#endif
            i++;
            if (cp >= 0x80)
            {
                if (cp is >= 0xC2 and <= 0xDF && i < end && (bytes[i] & 0xC0) == 0x80)
                {
                    // A two-byte letter (Latin accents, Cyrillic, Greek, Hebrew, Arabic) and its continuation byte:
                    // the general decoder below reads the same char, but one check of each byte reads Russian text
                    // about a third faster (docs/architecture.md, "What Utf8 costs in speed").
                    cp = ((cp & 0x1F) << 6) | (bytes[i++] & 0x3F);
                }
                else
                {
                    // The WHATWG decoder: the lead byte sets how many continuation bytes follow and the range the
                    // first of them must be in (which rules out overlong forms, surrogates and code points past
                    // U+10FFFF).
                    int need, lower = 0x80, upper = 0xBF;
                    if (cp is >= 0xC2 and <= 0xDF)
                    {
                        need = 1;
                        cp &= 0x1F;
                    }
                    else if (cp is >= 0xE0 and <= 0xEF)
                    {
                        need = 2;
                        if (cp == 0xE0)
                        {
                            lower = 0xA0;
                        }
                        else if (cp == 0xED)
                        {
                            upper = 0x9F;
                        }

                        cp &= 0x0F;
                    }
                    else if (cp is >= 0xF0 and <= 0xF4)
                    {
                        need = 3;
                        if (cp == 0xF0)
                        {
                            lower = 0x90;
                        }
                        else if (cp == 0xF4)
                        {
                            upper = 0x8F;
                        }

                        cp &= 0x07;
                    }
                    else
                    {
                        // Not a lead byte: one U+FFFD.
                        need = 0;
                        cp = Replacement;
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
                        // A sequence cut short: one U+FFFD for what was read, and the byte that broke it is read
                        // again as the start of the next sequence.
                        cp = Replacement;
                    }
                    else if (cp >= 0x10000)
                    {
                        cp -= 0x10000;
                        chars[n++] = (char)(0xD800 + (cp >> 10));
                        cp = 0xDC00 + (cp & 0x3FF);
                    }
                }
            }

            // Every path ends in this one store (a pair's high half is stored above), so the method carries one bounds
            // check here instead of one per form.
            chars[n++] = (char)cp;
        }

        return new string(chars.Slice(0, n));
    }
}
