using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NetWasm.UI.Workers;

/// <summary>
/// Writes the values of a contract without a <c>JsonContext</c> as bytes. Used by generated code, which writes and reads
/// the members of a type in one fixed order, so nothing but the values is sent.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WorkerWriter
{
    private byte[] buffer = new byte[64];
    private int length;

    /// <summary>Starts a value. <paramref name="shape"/> identifies its type's members; the reader checks it.</summary>
    public WorkerWriter(int shape) => Bits(shape, 4);

    /// <summary>Writes a value.</summary>
    public void Bool(bool value) => Bits(value ? 1 : 0, 1);

    /// <summary>Writes an integer of any size; small ones, also negative, take fewer bytes.</summary>
    public void Int(long value)
    {
        var rest = (ulong)((value << 1) ^ (value >> 63));
        while (rest > 127)
        {
            Bits((long)(rest & 127) | 128, 1);
            rest >>= 7;
        }

        Bits((long)rest, 1);
    }

    /// <summary>Writes a value.</summary>
    public void Single(float value) => Bits(BitConverter.SingleToInt32Bits(value), 4);

    /// <summary>Writes a value.</summary>
    public void Double(double value) => Bits(BitConverter.DoubleToInt64Bits(value), 8);

    /// <summary>Writes a value, which may be null.</summary>
    public void String(string? value)
    {
        Int(value is null ? -1 : value.Length);

        // As UTF-16, so no encoder is needed and every string comes back the same, also one with half a surrogate pair.
        Raw(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    /// <summary>Writes a value, which may be null.</summary>
    public void Bytes(byte[]? value)
    {
        Int(value is null ? -1 : value.Length);
        Raw(value);
    }

    /// <summary>What was written.</summary>
    public byte[] ToArray() => buffer.AsSpan(0, length).ToArray();

    private void Raw(ReadOnlySpan<byte> value)
    {
        Room(value.Length);
        value.CopyTo(buffer.AsSpan(length));
        length += value.Length;
    }

    // The low bytes of value, the lowest first.
    private void Bits(long value, int bytes)
    {
        Room(bytes);
        for (; bytes > 0; bytes--)
        {
            buffer[length++] = (byte)value;
            value >>= 8;
        }
    }

    private void Room(int bytes)
    {
        if (buffer.Length - length < bytes)
        {
            Array.Resize(ref buffer, Math.Max(buffer.Length * 2, length + bytes));
        }
    }
}

/// <summary>
/// Reads what a <see cref="WorkerWriter"/> wrote. Used by generated code. Bytes that are cut off, damaged or of another
/// contract end in a <see cref="WorkerException"/>, and a count is checked against the bytes left before anything is
/// allocated for it.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WorkerReader
{
    private readonly byte[] data;
    private int position;

    /// <summary>Starts reading a value whose type has the members <paramref name="shape"/> stands for.</summary>
    public WorkerReader(byte[]? data, int shape)
    {
        this.data = data ?? Array.Empty<byte>();
        if ((int)Bits(4) != shape)
        {
            throw Unreadable();
        }
    }

    /// <summary>Reads a value.</summary>
    public bool Bool() => Next() != 0;

    /// <summary>Reads an integer.</summary>
    public long Int()
    {
        ulong rest = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var next = Next();
            rest |= (ulong)(next & 127) << shift;
            if (next < 128)
            {
                return (long)(rest >> 1) ^ -(long)(rest & 1);
            }
        }

        throw Unreadable();
    }

    /// <summary>Reads how many elements follow, each of at least one byte; -1 stands for null.</summary>
    public int Count()
    {
        var count = Int();
        return count >= -1 && count <= data.Length - position ? (int)count : throw Unreadable();
    }

    /// <summary>Reads a value.</summary>
    public float Single() => BitConverter.Int32BitsToSingle((int)Bits(4));

    /// <summary>Reads a value.</summary>
    public double Double() => BitConverter.Int64BitsToDouble(Bits(8));

    /// <summary>Reads a value.</summary>
    public string? String()
    {
        var count = Count();
        return count < 0 ? null : new string(MemoryMarshal.Cast<byte, char>(Raw(count * 2L)));
    }

    /// <summary>Reads a value.</summary>
    public byte[]? Bytes()
    {
        var count = Count();
        return count < 0 ? null : Raw(count).ToArray();
    }

    /// <summary>Checks that everything was read.</summary>
    public void End()
    {
        if (position != data.Length)
        {
            throw Unreadable();
        }
    }

    private static WorkerException Unreadable() =>
        new("A value between the app and a worker can't be read: they may be from different builds.");

    private byte Next() => position < data.Length ? data[position++] : throw Unreadable();

    private ReadOnlySpan<byte> Raw(long count)
    {
        if (count > data.Length - position)
        {
            throw Unreadable();
        }

        var value = data.AsSpan(position, (int)count);
        position += (int)count;
        return value;
    }

    private long Bits(int bytes)
    {
        long value = 0;
        for (var i = 0; i < bytes; i++)
        {
            value |= (long)Next() << (8 * i);
        }

        return value;
    }
}
