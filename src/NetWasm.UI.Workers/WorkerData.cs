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

/// <summary>Reads what a <see cref="WorkerWriter"/> wrote. Used by generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WorkerReader
{
    private readonly byte[] data;
    private int position;

    /// <summary>Starts reading a value whose type has the members <paramref name="shape"/> stands for.</summary>
    public WorkerReader(byte[]? data, int shape)
    {
        this.data = data ?? Array.Empty<byte>();
        if (this.data.Length < 4 || (int)Bits(4) != shape)
        {
            // A browser can hold an older file of one of the two.
            throw new InvalidOperationException("The app and the worker were built with different versions of their contract.");
        }
    }

    /// <summary>Reads a value.</summary>
    public bool Bool() => data[position++] != 0;

    /// <summary>Reads an integer.</summary>
    public long Int()
    {
        ulong rest = 0;
        byte next;
        var shift = 0;
        do
        {
            next = data[position++];
            rest |= (ulong)(next & 127) << shift;
            shift += 7;
        }
        while (next > 127);

        return (long)(rest >> 1) ^ -(long)(rest & 1);
    }

    /// <summary>Reads a value.</summary>
    public float Single() => BitConverter.Int32BitsToSingle((int)Bits(4));

    /// <summary>Reads a value.</summary>
    public double Double() => BitConverter.Int64BitsToDouble(Bits(8));

    /// <summary>Reads a value.</summary>
    public string? String()
    {
        var count = (int)Int();
        return count < 0 ? null : new string(MemoryMarshal.Cast<byte, char>(Raw(count * 2)));
    }

    /// <summary>Reads a value.</summary>
    public byte[]? Bytes()
    {
        var count = (int)Int();
        return count < 0 ? null : Raw(count).ToArray();
    }

    private ReadOnlySpan<byte> Raw(int count)
    {
        var value = data.AsSpan(position, count);
        position += count;
        return value;
    }

    private long Bits(int bytes)
    {
        long value = 0;
        for (var i = 0; i < bytes; i++)
        {
            value |= (long)data[position++] << (8 * i);
        }

        return value;
    }
}
