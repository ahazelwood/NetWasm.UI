using System;
using System.Collections.Generic;
using System.Text;

namespace NetWasm.UI.Routing;

/// <summary>
/// The values of one query key: none, one or several (<c>?tag=a&amp;tag=b</c>). Modelled on ASP.NET Core's
/// <c>StringValues</c>: read <see cref="Count"/> and the indexer, or convert to a string, which joins several
/// values with commas.
/// </summary>
public readonly struct QueryValues
{
    /// <summary>No values: what <see cref="RouteQuery"/>'s indexer returns for a missing key.</summary>
    public static readonly QueryValues Empty = default;

    private readonly string? one;
    private readonly string[]? many;

    public QueryValues(string value)
    {
        one = value;
        many = null;
    }

    public QueryValues(string[] values)
    {
        one = null;
        many = values;
    }

    public int Count => many is not null ? many.Length : one is not null ? 1 : 0;

    public string this[int index]
    {
        get
        {
            if (many is not null)
            {
                return many[index];
            }

            if (one is not null && index == 0)
            {
                return one;
            }

            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    /// <summary>Null when there are no values, the value when there is one, and the values joined with commas otherwise.</summary>
    public static implicit operator string?(QueryValues values) =>
        values.many is not null ? string.Join(",", values.many) : values.one;

    /// <summary>Empty when there are no values, the value when there is one, and the values joined with commas otherwise.</summary>
    public override string ToString() => ((string?)this) ?? string.Empty;

    public string[] ToArray() => many is not null ? (string[])many.Clone() : one is not null ? new[] { one } : Array.Empty<string>();

    public Enumerator GetEnumerator() => new(this);

    /// <summary>The values plus <paramref name="value"/>; only called for a key already seen, so never on an empty one.</summary>
    internal QueryValues Add(string value)
    {
        var all = new string[Count + 1];
        for (var i = 0; i < Count; i++)
        {
            all[i] = this[i];
        }

        all[Count] = value;
        return new QueryValues(all);
    }

    /// <summary>Enumerates the values with <c>foreach</c>.</summary>
    public struct Enumerator
    {
        private readonly QueryValues values;
        private int index;

        internal Enumerator(QueryValues values)
        {
            this.values = values;
            index = -1;
        }

        public string Current => values[index];

        public bool MoveNext() => ++index < values.Count;
    }
}

/// <summary>
/// A parsed query string, modelled on ASP.NET Core's <c>IQueryCollection</c>: keys ignore case, the indexer
/// returns <see cref="QueryValues.Empty"/> for a missing key, and a key given more than once keeps every value
/// in order. <c>+</c> is a space, and names and values are percent-decoded. A key without <c>=</c> has the value "".
/// </summary>
public sealed class RouteQuery
{
    /// <summary>A query with no keys.</summary>
    public static readonly RouteQuery Empty = new(Array.Empty<string>(), Array.Empty<QueryValues>(), 0);

    // Queries are short: arrays searched in order are smaller in the Wasm module than a dictionary.
    private readonly string[] keys;
    private readonly QueryValues[] values;
    private readonly int count;

    private RouteQuery(string[] keys, QueryValues[] values, int count)
    {
        this.keys = keys;
        this.values = values;
        this.count = count;
    }

    /// <summary>The values for <paramref name="key"/>, or <see cref="QueryValues.Empty"/> when it is missing.</summary>
    public QueryValues this[string key] => TryGetValue(key, out var found) ? found : QueryValues.Empty;

    /// <summary>The number of distinct keys.</summary>
    public int Count => count;

    /// <summary>The keys, in the order they first appear.</summary>
    public IEnumerable<string> Keys
    {
        get
        {
            var copy = new string[count];
            Array.Copy(keys, copy, count);
            return copy;
        }
    }

    public bool ContainsKey(string key) => IndexOf(key) >= 0;

    public bool TryGetValue(string key, out QueryValues values)
    {
        var i = IndexOf(key);
        values = i >= 0 ? this.values[i] : QueryValues.Empty;
        return i >= 0;
    }

    public Enumerator GetEnumerator() => new(this);

    /// <summary>Parses a query string, with or without the leading <c>?</c>.</summary>
    public static RouteQuery Parse(string query)
    {
        var start = query.Length > 0 && query[0] == '?' ? 1 : 0;
        if (start >= query.Length)
        {
            return Empty;
        }

        var keys = new string[4];
        var values = new QueryValues[4];
        var count = 0;
        while (start <= query.Length)
        {
            var end = query.IndexOf('&', start);
            if (end < 0)
            {
                end = query.Length;
            }

            if (end > start)
            {
                var eq = query.IndexOf('=', start, end - start);
                var name = Decode(query, start, (eq < 0 ? end : eq) - start);
                var value = eq < 0 ? string.Empty : Decode(query, eq + 1, end - eq - 1);
                var i = 0;
                while (i < count && !string.Equals(keys[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                }

                if (i < count)
                {
                    values[i] = values[i].Add(value);
                }
                else
                {
                    if (count == keys.Length)
                    {
                        Array.Resize(ref keys, count * 2);
                        Array.Resize(ref values, count * 2);
                    }

                    keys[count] = name;
                    values[count] = new QueryValues(value);
                    count++;
                }
            }

            start = end + 1;
        }

        return count == 0 ? Empty : new RouteQuery(keys, values, count);
    }

    private int IndexOf(string key)
    {
        for (var i = 0; i < count; i++)
        {
            if (string.Equals(keys[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string Decode(string query, int start, int length) =>
        Url.Decode(query.Substring(start, length).Replace('+', ' '));

    /// <summary>Enumerates the keys and their values with <c>foreach</c>.</summary>
    public struct Enumerator
    {
        private readonly RouteQuery query;
        private int index;

        internal Enumerator(RouteQuery query)
        {
            this.query = query;
            index = -1;
        }

        public KeyValuePair<string, QueryValues> Current => new(query.keys[index], query.values[index]);

        public bool MoveNext() => ++index < query.count;
    }
}

/// <summary>Reads and builds the query part of app paths.</summary>
internal static class QueryString
{
    /// <summary>The query of <paramref name="path"/> without <c>?</c> and the hash, or empty.</summary>
    public static string Of(string path)
    {
        var h = path.IndexOf('#');
        var end = h < 0 ? path.Length : h;
        var q = path.IndexOf('?', 0, end);
        return q < 0 ? string.Empty : path.Substring(q + 1, end - q - 1);
    }

    /// <summary>Adds the pairs with a value to <paramref name="path"/>'s query, before any <c>#fragment</c>.</summary>
    public static string Append(string path, (string Name, string? Value)[] query)
    {
        var hash = path.IndexOf('#');
        var head = hash < 0 ? path : path.Substring(0, hash);
        var sb = new StringBuilder(head);
        var separator = head.IndexOf('?') < 0 ? '?' : (head.EndsWith("?", StringComparison.Ordinal) || head.EndsWith("&", StringComparison.Ordinal) ? '\0' : '&');
        foreach (var (name, value) in query)
        {
            if (value is null)
            {
                continue;
            }

            if (separator != '\0')
            {
                sb.Append(separator);
            }

            sb.Append(Url.Encode(name)).Append('=').Append(Url.Encode(value));
            separator = '&';
        }

        if (hash >= 0)
        {
            sb.Append(path, hash, path.Length - hash);
        }

        return sb.ToString();
    }
}
