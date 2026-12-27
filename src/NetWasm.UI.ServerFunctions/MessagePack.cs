using System;
using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Writes MessagePack (nil, bool, integers, floats, str, bin, array, map and the timestamp extension) to an
/// <see cref="IBufferWriter{T}"/>, always in the smallest encoding. Used by generated codecs, not for
/// direct use: its members may change in any version.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct MessagePackWriter
{
    private readonly IBufferWriter<byte> output;

    /// <summary>Creates a writer that appends to <paramref name="output"/>.</summary>
    /// <param name="output">The buffer to write to.</param>
    public MessagePackWriter(IBufferWriter<byte> output) => this.output = output ?? throw new ArgumentNullException(nameof(output));

    /// <summary>Writes nil.</summary>
    public void WriteNil() => WriteByte(0xc0);

    /// <summary>Writes a boolean.</summary>
    /// <param name="value">The value.</param>
    public void Write(bool value) => WriteByte(value ? (byte)0xc3 : (byte)0xc2);

    /// <summary>Writes a signed integer.</summary>
    /// <param name="value">The value.</param>
    public void Write(long value)
    {
        if (value >= 0)
        {
            Write((ulong)value);
            return;
        }

        var span = output.GetSpan(9);
        int length;
        if (value >= -32)
        {
            span[0] = unchecked((byte)value);
            length = 1;
        }
        else if (value >= sbyte.MinValue)
        {
            span[0] = 0xd0;
            span[1] = unchecked((byte)value);
            length = 2;
        }
        else if (value >= short.MinValue)
        {
            span[0] = 0xd1;
            BinaryPrimitives.WriteInt16BigEndian(span.Slice(1), (short)value);
            length = 3;
        }
        else if (value >= int.MinValue)
        {
            span[0] = 0xd2;
            BinaryPrimitives.WriteInt32BigEndian(span.Slice(1), (int)value);
            length = 5;
        }
        else
        {
            span[0] = 0xd3;
            BinaryPrimitives.WriteInt64BigEndian(span.Slice(1), value);
            length = 9;
        }

        output.Advance(length);
    }

    /// <summary>Writes an unsigned integer.</summary>
    /// <param name="value">The value.</param>
    public void Write(ulong value)
    {
        var span = output.GetSpan(9);
        int length;
        if (value <= 0x7f)
        {
            span[0] = (byte)value;
            length = 1;
        }
        else if (value <= byte.MaxValue)
        {
            span[0] = 0xcc;
            span[1] = (byte)value;
            length = 2;
        }
        else if (value <= ushort.MaxValue)
        {
            span[0] = 0xcd;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(1), (ushort)value);
            length = 3;
        }
        else if (value <= uint.MaxValue)
        {
            span[0] = 0xce;
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(1), (uint)value);
            length = 5;
        }
        else
        {
            span[0] = 0xcf;
            BinaryPrimitives.WriteUInt64BigEndian(span.Slice(1), value);
            length = 9;
        }

        output.Advance(length);
    }

    /// <summary>Writes a 32-bit float.</summary>
    /// <param name="value">The value.</param>
    public void Write(float value)
    {
        var span = output.GetSpan(5);
        span[0] = 0xca;
        BinaryPrimitives.WriteSingleBigEndian(span.Slice(1), value);
        output.Advance(5);
    }

    /// <summary>Writes a 64-bit float.</summary>
    /// <param name="value">The value.</param>
    public void Write(double value)
    {
        var span = output.GetSpan(9);
        span[0] = 0xcb;
        BinaryPrimitives.WriteDoubleBigEndian(span.Slice(1), value);
        output.Advance(9);
    }

    /// <summary>Writes a UTF-8 string, or nil for <c>null</c>.</summary>
    /// <param name="value">The value.</param>
    public void Write(string? value)
    {
        if (value is null)
        {
            WriteNil();
            return;
        }

        var length = Encoding.UTF8.GetByteCount(value);
        var span = output.GetSpan(length + 5);
        int header;
        if (length <= 31)
        {
            span[0] = (byte)(0xa0 | length);
            header = 1;
        }
        else if (length <= byte.MaxValue)
        {
            span[0] = 0xd9;
            span[1] = (byte)length;
            header = 2;
        }
        else if (length <= ushort.MaxValue)
        {
            span[0] = 0xda;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(1), (ushort)length);
            header = 3;
        }
        else
        {
            span[0] = 0xdb;
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(1), (uint)length);
            header = 5;
        }

        Encoding.UTF8.GetBytes(value, span.Slice(header));
        output.Advance(header + length);
    }

    /// <summary>Writes binary data, or nil for <c>null</c>.</summary>
    /// <param name="value">The value.</param>
    public void WriteBinary(byte[]? value)
    {
        if (value is null)
        {
            WriteNil();
            return;
        }

        var length = value.Length;
        var span = output.GetSpan(length + 5);
        int header;
        if (length <= byte.MaxValue)
        {
            span[0] = 0xc4;
            span[1] = (byte)length;
            header = 2;
        }
        else if (length <= ushort.MaxValue)
        {
            span[0] = 0xc5;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(1), (ushort)length);
            header = 3;
        }
        else
        {
            span[0] = 0xc6;
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(1), (uint)length);
            header = 5;
        }

        value.CopyTo(span.Slice(header));
        output.Advance(header + length);
    }

    /// <summary>Writes the header of an array of <paramref name="count"/> values; write the values next.</summary>
    /// <param name="count">The number of values.</param>
    public void WriteArrayHeader(int count) => WriteHeader(count, 0x90, 15, 0xdc);

    /// <summary>Writes the header of a map of <paramref name="count"/> key/value pairs; write each key and value next.</summary>
    /// <param name="count">The number of pairs.</param>
    public void WriteMapHeader(int count) => WriteHeader(count, 0x80, 15, 0xde);

    /// <summary>
    /// Writes a timestamp (extension type -1). A <see cref="DateTimeKind.Local"/> value is converted to UTC; an
    /// unspecified one is written as UTC.
    /// </summary>
    /// <param name="value">The value.</param>
    public void Write(DateTime value)
    {
        if (value.Kind == DateTimeKind.Local)
        {
            value = value.ToUniversalTime();
        }

        var ticks = value.Ticks - DateTime.UnixEpoch.Ticks;
        var seconds = ticks / TimeSpan.TicksPerSecond;
        var remainder = ticks % TimeSpan.TicksPerSecond;
        if (remainder < 0)
        {
            seconds--;
            remainder += TimeSpan.TicksPerSecond;
        }

        var nanoseconds = (uint)(remainder * 100);
        var span = output.GetSpan(15);
        if (seconds >= 0 && seconds >> 34 == 0)
        {
            if (nanoseconds == 0 && seconds <= uint.MaxValue)
            {
                span[0] = 0xd6;
                span[1] = 0xff;
                BinaryPrimitives.WriteUInt32BigEndian(span.Slice(2), (uint)seconds);
                output.Advance(6);
                return;
            }

            span[0] = 0xd7;
            span[1] = 0xff;
            BinaryPrimitives.WriteUInt64BigEndian(span.Slice(2), ((ulong)nanoseconds << 34) | (ulong)seconds);
            output.Advance(10);
            return;
        }

        span[0] = 0xc7;
        span[1] = 12;
        span[2] = 0xff;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(3), nanoseconds);
        BinaryPrimitives.WriteInt64BigEndian(span.Slice(7), seconds);
        output.Advance(15);
    }

    private void WriteByte(byte value)
    {
        output.GetSpan(1)[0] = value;
        output.Advance(1);
    }

    private void WriteHeader(int count, byte fix, int fixMax, byte code16)
    {
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        var span = output.GetSpan(5);
        if (count <= fixMax)
        {
            span[0] = (byte)(fix | count);
            output.Advance(1);
        }
        else if (count <= ushort.MaxValue)
        {
            span[0] = code16;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(1), (ushort)count);
            output.Advance(3);
        }
        else
        {
            span[0] = (byte)(code16 + 1);
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(1), (uint)count);
            output.Advance(5);
        }
    }
}

/// <summary>
/// Reads MessagePack written by <see cref="MessagePackWriter"/> or any other encoder, for untrusted input: every length
/// is checked against the bytes left before anything is allocated, nesting is limited to <see cref="MaxDepth"/>,
/// strings must be valid UTF-8 and <see cref="EnsureEnd"/> rejects trailing data. Invalid input throws
/// <see cref="FormatException"/>. Used by generated codecs, not for direct use: its members may change in any version.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct MessagePackReader
{
    /// <summary>The deepest nesting of arrays and maps <see cref="Enter"/> allows.</summary>
    public const int MaxDepth = 64;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ReadOnlySpan<byte> data;
    private int position;
    private int depth;

    /// <summary>Creates a reader over <paramref name="data"/>.</summary>
    /// <param name="data">The encoded bytes.</param>
    public MessagePackReader(ReadOnlySpan<byte> data)
    {
        this.data = data;
        position = 0;
        depth = 0;
    }

    // The number of bytes read so far.
    internal readonly int Consumed => position;

    /// <summary>Reads nil and returns <c>true</c> if the next value is nil; otherwise reads nothing and returns <c>false</c>.</summary>
    public bool TryReadNil()
    {
        if (Peek() == 0xc0)
        {
            position++;
            return true;
        }

        return false;
    }

    /// <summary>Reads a boolean.</summary>
    public bool ReadBoolean() => Take() switch
    {
        0xc2 => false,
        0xc3 => true,
        var code => throw Unexpected(code, "a boolean"),
    };

    /// <summary>Reads an integer that fits in a <see cref="long"/>.</summary>
    public long ReadInt64()
    {
        var code = Take();
        if (code <= 0x7f)
        {
            return code;
        }

        if (code >= 0xe0)
        {
            return unchecked((sbyte)code);
        }

        switch (code)
        {
            case 0xcc:
                return Bytes(1)[0];
            case 0xcd:
                return BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
            case 0xce:
                return BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));
            case 0xcf:
                var big = BinaryPrimitives.ReadUInt64BigEndian(Bytes(8));
                return big <= long.MaxValue ? (long)big : throw Invalid("an integer is too large");
            case 0xd0:
                return unchecked((sbyte)Bytes(1)[0]);
            case 0xd1:
                return BinaryPrimitives.ReadInt16BigEndian(Bytes(2));
            case 0xd2:
                return BinaryPrimitives.ReadInt32BigEndian(Bytes(4));
            case 0xd3:
                return BinaryPrimitives.ReadInt64BigEndian(Bytes(8));
            default:
                throw Unexpected(code, "an integer");
        }
    }

    /// <summary>Reads a non-negative integer.</summary>
    public ulong ReadUInt64()
    {
        if (Peek() == 0xcf)
        {
            position++;
            return BinaryPrimitives.ReadUInt64BigEndian(Bytes(8));
        }

        var value = ReadInt64();
        return value >= 0 ? (ulong)value : throw Invalid("an integer is negative");
    }

    /// <summary>Reads an integer that fits in an <see cref="int"/>.</summary>
    public int ReadInt32()
    {
        var value = ReadInt64();
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : throw Invalid("an integer is too large");
    }

    /// <summary>Reads a float (32- or 64-bit) or an integer as a <see cref="double"/>.</summary>
    public double ReadDouble()
    {
        switch (Peek())
        {
            case 0xca:
                position++;
                return BinaryPrimitives.ReadSingleBigEndian(Bytes(4));
            case 0xcb:
                position++;
                return BinaryPrimitives.ReadDoubleBigEndian(Bytes(8));
            case 0xcf:
                return ReadUInt64();
            default:
                return ReadInt64();
        }
    }

    /// <summary>Reads a float (32- or 64-bit) or an integer as a <see cref="float"/>.</summary>
    public float ReadSingle() => (float)ReadDouble();

    /// <summary>Reads a string, or <c>null</c> for nil.</summary>
    public string? ReadString()
    {
        var code = Take();
        int length;
        if (code is >= 0xa0 and <= 0xbf)
        {
            length = code & 0x1f;
        }
        else
        {
            switch (code)
            {
                case 0xc0:
                    return null;
                case 0xd9:
                    length = Bytes(1)[0];
                    break;
                case 0xda:
                    length = BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
                    break;
                case 0xdb:
                    length = Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4)));
                    break;
                default:
                    throw Unexpected(code, "a string");
            }
        }

        var bytes = Bytes(length);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (ArgumentException)
        {
            throw Invalid("a string is not valid UTF-8");
        }
    }

    /// <summary>Reads binary data, or <c>null</c> for nil.</summary>
    public byte[]? ReadBinary()
    {
        int length;
        switch (Take())
        {
            case 0xc0:
                return null;
            case 0xc4:
                length = Bytes(1)[0];
                break;
            case 0xc5:
                length = BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
                break;
            case 0xc6:
                length = Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4)));
                break;
            case var code:
                throw Unexpected(code, "binary data");
        }

        return Bytes(length).ToArray();
    }

    /// <summary>Reads an array header and returns the number of values that follow (at most the bytes left).</summary>
    public int ReadArrayHeader()
    {
        var code = Take();
        var count = code switch
        {
            >= 0x90 and <= 0x9f => code & 0x0f,
            0xdc => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)),
            0xdd => Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4))),
            _ => throw Unexpected(code, "an array"),
        };

        // Every value takes at least one byte: a larger count cannot be honest and must not size an allocation.
        return count <= data.Length - position ? count : throw Invalid("an array is longer than the data");
    }

    /// <summary>Reads a map header and returns the number of key/value pairs that follow (at most half the bytes left).</summary>
    public int ReadMapHeader()
    {
        var code = Take();
        var count = code switch
        {
            >= 0x80 and <= 0x8f => code & 0x0f,
            0xde => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)),
            0xdf => Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4))),
            _ => throw Unexpected(code, "a map"),
        };

        return count <= (data.Length - position) / 2 ? count : throw Invalid("a map is longer than the data");
    }

    /// <summary>Reads a timestamp (extension type -1) as a UTC <see cref="DateTime"/>.</summary>
    public DateTime ReadDateTime()
    {
        long seconds;
        uint nanoseconds;
        switch (Take())
        {
            case 0xd6:
                ExpectTimestamp();
                seconds = BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));
                nanoseconds = 0;
                break;
            case 0xd7:
                ExpectTimestamp();
                var packed = BinaryPrimitives.ReadUInt64BigEndian(Bytes(8));
                seconds = (long)(packed & 0x3_ffff_ffffUL);
                nanoseconds = (uint)(packed >> 34);
                break;
            case 0xc7:
                if (Bytes(1)[0] != 12)
                {
                    throw Invalid("a timestamp has the wrong length");
                }

                ExpectTimestamp();
                nanoseconds = BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));
                seconds = BinaryPrimitives.ReadInt64BigEndian(Bytes(8));
                break;
            case var code:
                throw Unexpected(code, "a timestamp");
        }

        const long min = -62135596800; // 0001-01-01T00:00:00Z
        const long max = 253402300799; // 9999-12-31T23:59:59Z
        if (nanoseconds >= 1_000_000_000 || seconds < min || seconds > max)
        {
            throw Invalid("a timestamp is out of range");
        }

        return new DateTime(DateTime.UnixEpoch.Ticks + (seconds * TimeSpan.TicksPerSecond) + (nanoseconds / 100), DateTimeKind.Utc);
    }

    /// <summary>Skips the next value, including everything nested in it.</summary>
    public void Skip()
    {
        var code = Take();
        if (code <= 0x7f || code >= 0xe0 || code is 0xc0 or 0xc2 or 0xc3)
        {
            return;
        }

        if (code is >= 0xa0 and <= 0xbf)
        {
            Bytes(code & 0x1f);
            return;
        }

        if (code is >= 0x90 and <= 0x9f)
        {
            SkipValues(code & 0x0f);
            return;
        }

        if (code is >= 0x80 and <= 0x8f)
        {
            SkipValues((code & 0x0f) * 2);
            return;
        }

        switch (code)
        {
            case 0xcc or 0xd0:
                Bytes(1);
                break;
            case 0xcd or 0xd1:
                Bytes(2);
                break;
            case 0xca or 0xce or 0xd2:
                Bytes(4);
                break;
            case 0xcb or 0xcf or 0xd3:
                Bytes(8);
                break;
            case 0xc4 or 0xd9:
                Bytes(Bytes(1)[0]);
                break;
            case 0xc5 or 0xda:
                Bytes(BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)));
                break;
            case 0xc6 or 0xdb:
                Bytes(Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4))));
                break;
            case 0xd4:
                Bytes(2);
                break;
            case 0xd5:
                Bytes(3);
                break;
            case 0xd6:
                Bytes(5);
                break;
            case 0xd7:
                Bytes(9);
                break;
            case 0xd8:
                Bytes(17);
                break;
            case 0xc7:
                Bytes(Bytes(1)[0] + 1);
                break;
            case 0xc8:
                Bytes(BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)) + 1);
                break;
            case 0xc9:
                Bytes(Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4))));
                Bytes(1);
                break;
            case 0xdc:
                SkipValues(BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)));
                break;
            case 0xdd:
                SkipValues(Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4))));
                break;
            case 0xde:
                SkipValues(BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)) * 2L);
                break;
            case 0xdf:
                SkipValues(Length(BinaryPrimitives.ReadUInt32BigEndian(Bytes(4))) * 2L);
                break;
            default:
                throw Unexpected(code, "a value");
        }
    }

    /// <summary>Enters a nested array, map or object; throws past <see cref="MaxDepth"/>. Pair with <see cref="Leave"/>.</summary>
    public void Enter()
    {
        if (++depth > MaxDepth)
        {
            throw Invalid("the data is nested too deeply");
        }
    }

    /// <summary>Leaves what <see cref="Enter"/> entered.</summary>
    public void Leave() => depth--;

    /// <summary>Throws unless every byte has been read.</summary>
    public readonly void EnsureEnd()
    {
        if (position != data.Length)
        {
            throw Invalid("there is data after the value");
        }
    }

    /// <summary>The <see cref="FormatException"/> generated codecs throw for a value they cannot read.</summary>
    /// <param name="problem">What is wrong.</param>
    public static FormatException Invalid(string problem) => new("Invalid MessagePack: " + problem + ".");

    private void SkipValues(long count)
    {
        if (count > data.Length - position)
        {
            throw Invalid("an array or map is longer than the data");
        }

        Enter();
        for (var i = 0L; i < count; i++)
        {
            Skip();
        }

        Leave();
    }

    private void ExpectTimestamp()
    {
        if (Bytes(1)[0] != 0xff)
        {
            throw Invalid("an extension is not a timestamp");
        }
    }

    private readonly byte Peek() => position < data.Length ? data[position] : throw Invalid("the data ends early");

    private byte Take()
    {
        var value = Peek();
        position++;
        return value;
    }

    private ReadOnlySpan<byte> Bytes(int length)
    {
        if (length > data.Length - position)
        {
            throw Invalid("the data ends early");
        }

        var slice = data.Slice(position, length);
        position += length;
        return slice;
    }

    private static int Length(uint length) => length <= int.MaxValue ? (int)length : throw Invalid("a length is too large");

    private static FormatException Unexpected(byte code, string expected) =>
        Invalid("expected " + expected + " but found 0x" + code.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
}
