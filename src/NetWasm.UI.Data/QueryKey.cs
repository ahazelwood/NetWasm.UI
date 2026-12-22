using System;

namespace NetWasm.UI.Data;

/// <summary>
/// What a query reads: an operation ID and its typed arguments, in order. Two readers with equal keys (and the same
/// <see cref="QueryRequest{T}.Source"/>) share one entry, and a server render transfers a result under its key.
/// <see cref="QueryClient.Invalidate(string)"/> reloads every key of an operation.
/// <code>
/// var key = QueryKey.Create("catalog.items").With(category).With(page);
/// </code>
/// </summary>
/// <remarks>
/// <para>The encoding is length-prefixed and culture-independent, the same on .NET and in the browser: null, an empty
/// string, delimiters inside strings, argument types and argument order all give different keys, and no hash or case
/// folding is involved. Keys are written into server-rendered pages, so never put a credential or a private identifier
/// in one.</para>
/// <para>Each <c>With</c> allocates the new key's string once. An enum is added as its <see cref="long"/> value
/// (<c>.With((long?)status)</c>), a <c>DateOnly</c> as its <c>DayNumber</c> and a <c>TimeOnly</c> as its <c>Ticks</c>.</para>
/// </remarks>
public readonly struct QueryKey : IEquatable<QueryKey>
{
    // Format "1." + operation length + ':' + operation, then per argument: s<length>:<chars>, i<digits>;, l<digits>;,
    // t, f or n (null), g<32 hex digits> (Guid), d<ticks>; (DateTime), p<ticks>; (TimeSpan), m<lo>.<mid>.<hi>.<flags>;
    // (decimal, without trailing zeros). The leading "1." versions the encoding itself.
    private readonly string? value;
    private readonly string? operation;

    private QueryKey(string value, string operation)
    {
        this.value = value;
        this.operation = operation;
    }

    /// <summary>Starts a key for <paramref name="operation"/>, a stable operation ID (<c>weather.forecast</c>).</summary>
    /// <exception cref="ArgumentException"><paramref name="operation"/> is null or empty.</exception>
    public static QueryKey Create(string operation)
    {
        if (string.IsNullOrEmpty(operation))
        {
            throw new ArgumentException("A query key needs an operation ID, such as 'weather.forecast'.", nameof(operation));
        }

        Span<char> header = stackalloc char[16];
        header[0] = '1';
        header[1] = '.';
        var n = 2 + Digits((ulong)operation.Length, header.Slice(2));
        header[n++] = ':';
        return new QueryKey(Concat(header.Slice(0, n), operation.AsSpan()), operation);
    }

    /// <summary>Adds a string argument (<c>null</c> and <c>""</c> differ).</summary>
    public QueryKey With(string? argument)
    {
        if (argument is null)
        {
            return Append('n');
        }

        Span<char> header = stackalloc char[16];
        header[0] = 's';
        var n = 1 + Digits((ulong)argument.Length, header.Slice(1));
        header[n++] = ':';
        return new QueryKey(Concat(Value.AsSpan(), header.Slice(0, n), argument.AsSpan()), operation!);
    }

    /// <summary>Adds an <see cref="int"/> argument.</summary>
    public QueryKey With(int? argument) => argument is { } v ? Number('i', v) : Append('n');

    /// <summary>Adds a <see cref="long"/> argument.</summary>
    public QueryKey With(long? argument) => argument is { } v ? Number('l', v) : Append('n');

    /// <summary>Adds a <see cref="bool"/> argument.</summary>
    public QueryKey With(bool? argument) => argument is { } v ? Append(v ? 't' : 'f') : Append('n');

    /// <summary>Adds a <see cref="Guid"/> argument.</summary>
    public QueryKey With(Guid? argument)
    {
        if (argument is not { } v)
        {
            return Append('n');
        }

        Span<char> text = stackalloc char[33];
        text[0] = 'g';
        v.TryFormat(text.Slice(1), out _, "N");
        return new QueryKey(Concat(Value.AsSpan(), text), operation!);
    }

    /// <summary>Adds a <see cref="DateTime"/> argument (its ticks: the kind is not part of the key).</summary>
    public QueryKey With(DateTime? argument) => argument is { } v ? Number('d', v.Ticks) : Append('n');

    /// <summary>Adds a <see cref="TimeSpan"/> argument.</summary>
    public QueryKey With(TimeSpan? argument) => argument is { } v ? Number('p', v.Ticks) : Append('n');

    /// <summary>Adds a <see cref="decimal"/> argument; equal values give equal keys (<c>1.0m</c> and <c>1.00m</c>).</summary>
    public QueryKey With(decimal? argument)
    {
        if (argument is not { } v)
        {
            return Append('n');
        }

        // Dividing by 1 with 28 decimals drops trailing zeros, so the bits are canonical; no culture-dependent formatting.
        var bits = decimal.GetBits(v / 1.0000000000000000000000000000m);
        Span<char> text = stackalloc char[48];
        text[0] = 'm';
        var n = 1;
        for (var i = 0; i < 4; i++)
        {
            n += Digits((uint)bits[i], text.Slice(n));
            text[n++] = i == 3 ? ';' : '.';
        }

        return new QueryKey(Concat(Value.AsSpan(), text.Slice(0, n)), operation!);
    }

    /// <summary>Whether this is a key made with <see cref="Create"/> (not <c>default</c>).</summary>
    public bool IsValid => value is not null;

    /// <summary>The operation ID the key was created with; empty for <c>default</c>.</summary>
    public string Operation => operation ?? string.Empty;

    private string Value => value ?? throw new InvalidOperationException("Use QueryKey.Create to make a query key.");

    /// <inheritdoc/>
    public bool Equals(QueryKey other) => string.Equals(value, other.value);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is QueryKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => value is null ? 0 : value.GetHashCode();

    /// <summary>The encoded key, as written into server-rendered pages; empty for <c>default</c>.</summary>
    public override string ToString() => value ?? string.Empty;

    /// <summary>Whether two keys are equal (ordinal).</summary>
    public static bool operator ==(QueryKey left, QueryKey right) => left.Equals(right);

    /// <summary>Whether two keys differ.</summary>
    public static bool operator !=(QueryKey left, QueryKey right) => !left.Equals(right);

    private QueryKey Append(char c)
    {
        Span<char> one = stackalloc char[1];
        one[0] = c;
        return new QueryKey(Concat(Value.AsSpan(), one), operation!);
    }

    private QueryKey Number(char type, long number)
    {
        Span<char> text = stackalloc char[24];
        text[0] = type;
        var n = 1;
        ulong magnitude;
        if (number < 0)
        {
            text[n++] = '-';
            magnitude = (ulong)(-(number + 1)) + 1;
        }
        else
        {
            magnitude = (ulong)number;
        }

        n += Digits(magnitude, text.Slice(n));
        text[n++] = ';';
        return new QueryKey(Concat(Value.AsSpan(), text.Slice(0, n)), operation!);
    }

    // <length>:<text>, as the key writes a string.
    internal static string LengthPrefixed(string text)
    {
        Span<char> header = stackalloc char[16];
        var n = Digits((ulong)text.Length, header);
        header[n++] = ':';
        return Concat(header.Slice(0, n), text.AsSpan());
    }

#if NETSTANDARD2_1
    // Compile-time only: apps run the net10.0 or net10.0-netwasm build, which concatenates spans without copies.
    private static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b) => a.ToString() + b.ToString();

    private static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<char> c) => a.ToString() + b.ToString() + c.ToString();
#else
    private static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b) => string.Concat(a, b);

    private static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<char> c) => string.Concat(a, b, c);
#endif

    // Decimal digits without culture data (number formatting would pull it into the Wasm module).
    private static int Digits(ulong number, Span<char> into)
    {
        var count = 1;
        for (var rest = number / 10; rest != 0; rest /= 10)
        {
            count++;
        }

        for (var i = count - 1; i >= 0; i--)
        {
            into[i] = (char)('0' + (int)(number % 10));
            number /= 10;
        }

        return count;
    }
}
