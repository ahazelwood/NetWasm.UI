using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.Data;

/// <summary>
/// One query to read: its <see cref="Key"/>, how to fetch the value, the service it reads from and, optionally, how a
/// server render transfers the result to the browser. Generated Server Functions helpers create these; by hand:
/// <code>
/// var items = Query.Create(() => new QueryRequest&lt;Item[]&gt;(
///     QueryKey.Create("catalog.items").With(category.Value), ct => api.GetItemsAsync(category.Value, ct)) { Source = api });
/// </code>
/// Change one setting of a generated request with <c>with</c>: <c>api.ListRequest(filter) with { Transfer = null }</c>.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public readonly struct QueryRequest<T>
{
    /// <summary>Creates a request.</summary>
    /// <param name="key">What is read; readers with equal keys and the same <see cref="Source"/> share one load.</param>
    /// <param name="fetch">Loads the value. Only the first reader's fetch runs; it must not read signals (it runs untracked).</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <c>default</c>.</exception>
    public QueryRequest(QueryKey key, Func<CancellationToken, Task<T>> fetch)
    {
        if (!key.IsValid)
        {
            throw new ArgumentException("Use QueryKey.Create to make a query key.", nameof(key));
        }

        Key = key;
        Fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
        source = null;
        Transfer = null;
    }

    // The Source, or a QueryCacheBox holding the Source and the Cache. One field: a fifth one would grow every copy of
    // the struct in every app, caching or not. Only the Cache setter creates a box.
    private readonly object? source;

    /// <summary>What is read.</summary>
    public QueryKey Key { get; }

    /// <summary>Loads the value.</summary>
    public Func<CancellationToken, Task<T>> Fetch { get; }

    /// <summary>
    /// The service instance the value comes from (compared by reference): the same key from two different services, such
    /// as two tenants' clients, gives two entries. <c>null</c> (the default) for data that does not depend on one.
    /// </summary>
    public object? Source
    {
        get => QueryCacheBox.SourceOf(source);
        init => source = QueryCacheBox.WithSource(source, value);
    }

    /// <summary>How a server render hands the result to the hydrating browser; <c>null</c> (the default) to load it again there.</summary>
    public QueryTransfer<T>? Transfer { get; init; }

    /// <summary>
    /// How long the value is served without a request and kept once nobody reads it; <c>null</c> (the default) for no
    /// cache: the entry lives while it has readers. Readers sharing an entry use the shortest
    /// <see cref="QueryCache.StaleTime"/> and the longest <see cref="QueryCache.CacheTime"/> among them. Override a
    /// generated request's setting with <c>with</c>: <c>api.ListRequest(filter) with { Cache = null }</c>.
    /// </summary>
    public QueryCache? Cache
    {
        get => QueryCacheBox.CacheOf(source);
        init => source = QueryCacheBox.WithCache(source, value);
    }
}

// Non-generic, so each QueryRequest<T> shares one copy.
internal sealed class QueryCacheBox(object? source, QueryCache cache)
{
    private readonly object? source = source;
    private readonly QueryCache cache = cache;

    internal static object? SourceOf(object? field) => field is QueryCacheBox box ? box.source : field;

    internal static QueryCache? CacheOf(object? field) => (field as QueryCacheBox)?.cache;

    // Only a box can make a box: an app that never sets Cache never creates one.
    internal static object? WithSource(object? field, object? source) => field is QueryCacheBox box ? box.With(source) : source;

    internal static object? WithCache(object? field, QueryCache? cache) => cache is null ? SourceOf(field) : new QueryCacheBox(SourceOf(field), cache);

    private QueryCacheBox With(object? source) => new(source, cache);
}

/// <summary>
/// How a server render writes a query result into the page and how the hydrating browser reads it back, under a
/// version that changes with the value's shape. A value written under another version (an older deployment's page) is
/// ignored and loaded again. Create one per operation and keep it in a static field.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public sealed class QueryTransfer<T>
{
    private readonly string prefix;

    /// <summary>Creates a transfer codec.</summary>
    /// <param name="version">Changes when the serialized shape changes (Server Functions use the operation signature).</param>
    /// <param name="serialize">Writes a value (trimming- and AOT-safe, such as a source-generated JSON context).</param>
    /// <param name="deserialize">Reads a value written by <paramref name="serialize"/>.</param>
    public QueryTransfer(string version, Func<T, string> serialize, Func<string, T> deserialize)
    {
        if (version is null)
        {
            throw new ArgumentNullException(nameof(version));
        }

        Serialize = serialize ?? throw new ArgumentNullException(nameof(serialize));
        Deserialize = deserialize ?? throw new ArgumentNullException(nameof(deserialize));
        Version = version;
        prefix = QueryKey.LengthPrefixed(version);
    }

    /// <summary>The version written with each value.</summary>
    public string Version { get; }

    /// <summary>Writes a value.</summary>
    public Func<T, string> Serialize { get; }

    /// <summary>Reads a value.</summary>
    public Func<string, T> Deserialize { get; }

    // Recorded as prefix + payload, prefix = <version length>:<version>.
    internal string Write(T value) => string.Concat(prefix, Serialize(value));

    internal bool TryRead(string recorded, out string payload)
    {
        if (recorded.Length >= prefix.Length && string.CompareOrdinal(recorded, 0, prefix, 0, prefix.Length) == 0)
        {
            payload = recorded.Substring(prefix.Length);
            return true;
        }

        payload = string.Empty;
        return false;
    }
}
