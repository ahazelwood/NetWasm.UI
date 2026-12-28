using System;
using System.Collections.Generic;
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

    /// <summary>Writes a value: its four parts, so that also its scale comes back.</summary>
    public void Decimal(decimal value)
    {
        foreach (var part in decimal.GetBits(value))
        {
            Bits(part, 4);
        }
    }

    /// <summary>Writes a value and its kind. No time zone is looked up: a local time stays the same clock time.</summary>
    public void DateTime(DateTime value)
    {
        Int(value.Ticks);
        Bits((int)value.Kind, 1);
    }

    /// <summary>Writes a value as its clock time and its offset, which is always whole minutes.</summary>
    public void DateTimeOffset(DateTimeOffset value)
    {
        Int(value.Ticks);
        Int(value.Offset.Ticks / TimeSpan.TicksPerMinute);
    }

    /// <summary>Writes a value.</summary>
    public void DateOnly(DateOnly value) => Int(value.DayNumber);

    /// <summary>Writes a value.</summary>
    public void TimeOnly(TimeOnly value) => Int(value.Ticks);

    /// <summary>Writes a value.</summary>
    public void Guid(Guid value) => Raw(value.ToByteArray());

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
    // DateTime.MaxValue.Ticks and DateOnly.MaxValue.DayNumber; both types' names are methods here.
    private const ulong MaxTicks = 3155378975999999999;
    private const ulong MaxDay = 3652058;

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

    /// <summary>Reads a value.</summary>
    public decimal Decimal()
    {
        int low = (int)Bits(4), middle = (int)Bits(4), high = (int)Bits(4), flags = (int)Bits(4);
        var scale = (flags >> 16) & 255;

        // The sign and a scale of up to 28 are all the flags there are.
        return (flags & 0x7F00FFFF) == 0 && scale <= 28 ? new decimal(low, middle, high, flags < 0, (byte)scale) : throw Unreadable();
    }

    /// <summary>Reads a value.</summary>
    public DateTime DateTime()
    {
        var ticks = Ticks();
        var kind = Next();
        return kind <= (byte)DateTimeKind.Local ? new DateTime(ticks, (DateTimeKind)kind) : throw Unreadable();
    }

    /// <summary>Reads a value.</summary>
    public DateTimeOffset DateTimeOffset()
    {
        var clock = Ticks();
        var minutes = Int();
        if (minutes is < -14 * 60 or > 14 * 60)
        {
            throw Unreadable();
        }

        var offset = minutes * TimeSpan.TicksPerMinute;
        return (ulong)(clock - offset) <= MaxTicks ? new DateTimeOffset(clock, new TimeSpan(offset)) : throw Unreadable();
    }

    /// <summary>Reads a value.</summary>
    public DateOnly DateOnly()
    {
        var day = Int();
        return (ulong)day <= MaxDay ? global::System.DateOnly.FromDayNumber((int)day) : throw Unreadable();
    }

    /// <summary>Reads a value.</summary>
    public TimeOnly TimeOnly()
    {
        var ticks = Int();
        return ticks is >= 0 and < TimeSpan.TicksPerDay ? new TimeOnly(ticks) : throw Unreadable();
    }

    /// <summary>Reads a value.</summary>
    public Guid Guid() => new(Raw(16));

    /// <summary>Adds an entry that was read. Damaged data can hold a key twice, or none.</summary>
    public void Add<TKey, TValue>(Dictionary<TKey, TValue> entries, TKey key, TValue value)
        where TKey : notnull
    {
        if (key is null || !entries.TryAdd(key, value))
        {
            throw Unreadable();
        }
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

    private long Ticks()
    {
        var ticks = Int();
        return (ulong)ticks <= MaxTicks ? ticks : throw Unreadable();
    }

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
