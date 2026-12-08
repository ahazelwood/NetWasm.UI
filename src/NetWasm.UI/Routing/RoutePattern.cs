using System;
using System.Collections.Generic;
using System.Globalization;

namespace NetWasm.UI.Routing;

/// <summary>Parameters captured by a <see cref="RoutePattern"/> match, plus the raw query string.</summary>
public sealed class RouteParams
{
    public static readonly RouteParams Empty = new(Array.Empty<string>(), Array.Empty<string>(), string.Empty);

    private readonly string[] names;
    private readonly string[] values;

    internal RouteParams(string[] names, string[] values, string query)
    {
        this.names = names;
        this.values = values;
        Query = query;
    }

    public int Count => names.Length;

    /// <summary>
    /// Raw query string without the leading <c>?</c>, or empty, as it was when the route matched. A change of
    /// the query alone keeps the page, so this doesn't follow it; read <see cref="Router.Query"/> to react.
    /// </summary>
    public string Query { get; }

    /// <summary>The decoded value for <paramref name="name"/>, or null when the pattern has no such parameter.</summary>
    public string? this[string name]
    {
        get
        {
            for (var i = 0; i < names.Length; i++)
            {
                if (names[i] == name)
                {
                    return values[i];
                }
            }

            return null;
        }
    }

    public string Get(string name) => this[name] ?? throw new KeyNotFoundException($"Route has no parameter '{name}'.");

    public int GetInt(string name, int fallback = 0) =>
        int.TryParse(this[name], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    /// <summary>
    /// True when both captured the same parameter values; used to avoid rebuilding a page for an identical match.
    /// The query isn't compared: a change of the query alone keeps the page.
    /// </summary>
    public bool SameAs(RouteParams other)
    {
        if (other.Count != Count)
        {
            return false;
        }

        for (var i = 0; i < names.Length; i++)
        {
            if (names[i] != other.names[i] || values[i] != other.values[i])
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// A path pattern such as <c>/todos/{id}</c> or <c>/files/{*path}</c>. Segments are literal
/// (case-insensitive), <c>{name}</c> (one segment) or <c>{*name}</c> (the rest of the path, last only).
/// A trailing <c>/*</c> (<c>/settings/*</c>) makes a prefix pattern for nested <see cref="Routes"/>: it matches
/// the prefix and leaves the rest of the path to the nested routes without capturing it.
/// Matching ignores query and hash and a trailing slash.
/// </summary>
public sealed class RoutePattern
{
    private readonly string[] segments;
    private readonly string?[] paramNames;   // null for literal segments
    private readonly bool catchAll;
    private readonly bool prefix;
    private readonly int paramCount;

    public RoutePattern(string pattern)
    {
        Pattern = pattern;
        var all = Split(StripQuery(pattern));
        if (all.Length > 0 && all[all.Length - 1] == "*")
        {
            prefix = true;
            Array.Resize(ref all, all.Length - 1);
        }

        segments = all;
        paramNames = new string?[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            var s = segments[i];
            if (s.Length >= 2 && s[0] == '{' && s[s.Length - 1] == '}')
            {
                var name = s.Substring(1, s.Length - 2);
                if (name.StartsWith("*", StringComparison.Ordinal))
                {
                    if (i != segments.Length - 1 || prefix)
                    {
                        throw new ArgumentException($"Catch-all must be the last segment: '{pattern}'.", nameof(pattern));
                    }

                    catchAll = true;
                    name = name.Substring(1);
                }

                paramNames[i] = name;
                paramCount++;
            }
        }
    }

    public string Pattern { get; }

    /// <summary>True for a prefix pattern ending in <c>/*</c>.</summary>
    public bool IsPrefix => prefix;

    public bool TryMatch(string path, out RouteParams result) => TryMatch(path, out result, out _);

    /// <summary>
    /// Like <see cref="TryMatch(string, out RouteParams)"/>; for a prefix pattern <paramref name="rest"/> is the
    /// unmatched remainder (<c>/profile?tab=1</c>, or <c>/</c>), otherwise empty.
    /// </summary>
    public bool TryMatch(string path, out RouteParams result, out string rest)
    {
        rest = string.Empty;
        var query = QueryOf(path);
        var parts = Split(StripQuery(path));

        var tooShort = parts.Length < (catchAll ? segments.Length - 1 : segments.Length);
        if (tooShort || (!catchAll && !prefix && parts.Length != segments.Length))
        {
            result = RouteParams.Empty;
            return false;
        }

        var names = paramCount == 0 ? Array.Empty<string>() : new string[paramCount];
        var values = paramCount == 0 ? Array.Empty<string>() : new string[paramCount];
        var p = 0;

        for (var i = 0; i < segments.Length; i++)
        {
            var name = paramNames[i];
            if (name is null)
            {
                if (!string.Equals(segments[i], parts[i], StringComparison.OrdinalIgnoreCase))
                {
                    result = RouteParams.Empty;
                    return false;
                }

                continue;
            }

            names[p] = name;
            if (catchAll && i == segments.Length - 1)
            {
                values[p] = JoinFrom(parts, i);
            }
            else
            {
                values[p] = Url.Decode(parts[i]);
            }

            p++;
        }

        if (prefix)
        {
            var sb = new System.Text.StringBuilder();
            for (var i = segments.Length; i < parts.Length; i++)
            {
                sb.Append('/').Append(parts[i]);
            }

            if (sb.Length == 0)
            {
                sb.Append('/');
            }

            if (query.Length > 0)
            {
                sb.Append('?').Append(query);
            }

            rest = sb.ToString();
        }

        // A prefix route keeps its page while the nested part (including the query) changes.
        result = new RouteParams(names, values, prefix ? string.Empty : query);
        return true;
    }

    /// <summary>
    /// Appends this pattern's path to <paramref name="sb"/> with each parameter taken from <paramref name="values"/>
    /// and encoded (a catch-all keeps its slashes). A prefix pattern's <c>/*</c> is left out. Marks the values used.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A value is missing, empty, or a <c>.</c> or <c>..</c> segment. Browsers resolve dot segments, even encoded
    /// ones (<c>%2E%2E</c>), so such a value would lead to another path than the route's.
    /// </exception>
    internal void AppendPath(System.Text.StringBuilder sb, (string Name, string Value)[] values, bool[] used, string routeName)
    {
        for (var i = 0; i < segments.Length; i++)
        {
            var name = paramNames[i];
            if (name is null)
            {
                sb.Append('/').Append(segments[i]);
                continue;
            }

            var found = -1;
            for (var v = 0; v < values.Length; v++)
            {
                if (values[v].Name == name)
                {
                    found = v;
                    break;
                }
            }

            if (found < 0)
            {
                throw new ArgumentException($"Route '{routeName}' needs a value for '{name}'.", nameof(values));
            }

            used[found] = true;
            var value = values[found].Value ?? string.Empty;
            if (catchAll && i == segments.Length - 1)
            {
                var start = 0;
                for (var c = 0; c <= value.Length; c++)
                {
                    if (c == value.Length || value[c] == '/')
                    {
                        if (c > start)
                        {
                            AppendSegment(sb, value.Substring(start, c - start), routeName, name);
                        }

                        start = c + 1;
                    }
                }
            }
            else
            {
                AppendSegment(sb, value, routeName, name);
            }
        }
    }

    private static void AppendSegment(System.Text.StringBuilder sb, string segment, string routeName, string name)
    {
        if (segment.Length == 0 || segment == "." || segment == "..")
        {
            throw new ArgumentException($"Route '{routeName}': '{segment}' isn't a valid value for '{name}'.", "values");
        }

        sb.Append('/').Append(Url.Encode(segment));
    }

    private static string StripQuery(string path)
    {
        var end = path.Length;
        var q = path.IndexOf('?');
        var h = path.IndexOf('#');
        if (q >= 0 && q < end) end = q;
        if (h >= 0 && h < end) end = h;
        return path.Substring(0, end);
    }

    private static string QueryOf(string path)
    {
        // The query ends at the first '#'; a '?' after it belongs to the fragment.
        var h = path.IndexOf('#');
        var end = h < 0 ? path.Length : h;
        var q = path.IndexOf('?', 0, end);
        return q < 0 ? string.Empty : path.Substring(q + 1, end - q - 1);
    }

    private static string[] Split(string path)
    {
        var list = new List<string>();
        var start = 0;
        for (var i = 0; i <= path.Length; i++)
        {
            if (i == path.Length || path[i] == '/')
            {
                if (i > start)
                {
                    list.Add(path.Substring(start, i - start));
                }

                start = i + 1;
            }
        }

        return list.ToArray();
    }

    private static string JoinFrom(string[] parts, int from)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = from; i < parts.Length; i++)
        {
            if (i > from)
            {
                sb.Append('/');
            }

            sb.Append(Url.Decode(parts[i]));
        }

        return sb.ToString();
    }
}
