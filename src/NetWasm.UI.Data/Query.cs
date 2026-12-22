using System;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Data;

/// <summary>
/// Creates shared queries: readers of the same <see cref="QueryKey"/> (from the same source) share one load and its
/// result, and a server render hands results to the hydrating browser so it does not load them again.
/// <code>
/// // Program.cs (browser): builder.AddQueries();
/// var forecast = Query.Create(() => new QueryRequest&lt;Forecast[]&gt;(
///     QueryKey.Create("weather.forecast").With(city.Value), ct => api.GetForecastAsync(city.Value, ct)) { Source = api });
/// </code>
/// With NwUi.ServerFunctions the contract generates helpers: <c>api.GetForecastQuery(city)</c> and, to follow signals,
/// <c>Query.Create(() =&gt; api.GetForecastRequest(city.Value))</c>.
/// </summary>
/// <remarks>
/// The <see cref="QueryClient"/> comes from the app's services (<c>builder.AddQueries()</c> in the browser). A server
/// render without one gets its own client for that render, so nothing is shared between requests.
/// </remarks>
public static class Query
{
    private static readonly RenderLocal<QueryClient> RenderClient = new(static () => new QueryClient());

    /// <summary>Reads <paramref name="request"/>. Created while a component builds, the reader is disposed with it.</summary>
    /// <exception cref="ArgumentException"><paramref name="request"/> is <c>default</c>.</exception>
    /// <exception cref="InvalidOperationException">No <see cref="QueryClient"/> (call <c>builder.AddQueries()</c>).</exception>
    public static Query<T> Create<T>(QueryRequest<T> request)
    {
        if (!request.Key.IsValid)
        {
            throw new ArgumentException("The query request is empty (default).", nameof(request));
        }

        return new(Client(), request);
    }

    /// <summary>
    /// Reads the request <paramref name="request"/> returns, again whenever the signals it reads change (only when the
    /// key or source changes does the reader switch entries). While it returns <c>default</c> nothing is read and the state
    /// is <see cref="ResourceState.Unresolved"/>. Created while a component builds, the reader is disposed with it.
    /// </summary>
    /// <exception cref="InvalidOperationException">No <see cref="QueryClient"/> (call <c>builder.AddQueries()</c>).</exception>
    public static Query<T> Create<T>(Func<QueryRequest<T>> request)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        return new(Client(), request);
    }

    private static QueryClient Client()
    {
        if (Html.TryInject<QueryClient>(out var client))
        {
            return client;
        }

        if (HydrationData.IsServerRendering)
        {
            return RenderClient.Value;
        }

        throw new InvalidOperationException(
            "Queries need a QueryClient: call builder.AddQueries() (NwUi.Data) where the browser app is built, or pass one in the app's services.");
    }
}

/// <summary>
/// A reader of a shared query (see <see cref="Query"/>): <see cref="State"/>, <see cref="Value"/>,
/// <see cref="Loading"/> and <see cref="Error"/> are tracked reads, as on <see cref="Resource{T}"/>. Loads count toward
/// the nearest <see cref="Suspense"/> and toward what a server render waits for. Disposing the reader (with its
/// component) leaves the entry; the last reader leaving cancels its load and drops it.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public sealed class Query<T> : IReadOnlySignal<T?>, IDisposable
{
    private readonly QueryClient client;
    private readonly Signal<int> version = new(0);
    private readonly Effect? effect;
    private QueryRequest<T> next;
    private bool disposed;

    internal readonly LoadTracker Tracker;
    internal QueryRequest<T> Request;
    internal QueryEntry<T>? Entry;
    internal Query<T>? Previous;
    internal Query<T>? Next;

    internal Query(QueryClient client, QueryRequest<T> request)
    {
        this.client = client;
        Tracker = LoadTracker.ForComponent(this);
        Switch(request);
    }

    internal Query(QueryClient client, Func<QueryRequest<T>> request)
    {
        this.client = client;
        Tracker = LoadTracker.ForComponent(this);
        Action apply = Apply;
        effect = new Effect(() =>
        {
            next = request();
            Scheduler.Untracked(apply);
        });
    }

    /// <summary>The value (tracked). Throws <see cref="ResourceException"/> when <see cref="State"/> is <see cref="ResourceState.Errored"/>, so a failed load reaches the nearest <see cref="ErrorBoundary"/>.</summary>
    public T? Value
    {
        get
        {
            _ = version.Value;
            return Read();
        }
    }

    /// <summary>The most recent successful value (tracked). Never throws.</summary>
    public T? Latest
    {
        get
        {
            _ = version.Value;
            return Entry is { } entry ? entry.Latest : default;
        }
    }

    /// <summary>Where the shared entry is in its load cycle (tracked); <see cref="ResourceState.Unresolved"/> while nothing is read.</summary>
    public ResourceState State
    {
        get
        {
            _ = version.Value;
            return Entry is { } entry ? entry.State : ResourceState.Unresolved;
        }
    }

    /// <summary>True while a load is running (first load or reload).</summary>
    public bool Loading
    {
        get
        {
            _ = version.Value;
            return Entry is { } entry && (entry.State == ResourceState.Pending || entry.State == ResourceState.Refreshing);
        }
    }

    /// <summary>The error from the last load, or null.</summary>
    public Exception? Error
    {
        get
        {
            _ = version.Value;
            return Entry?.Error;
        }
    }

    /// <summary>The value, without registering a dependency.</summary>
    public T? Peek() => Read();

    /// <summary>
    /// Loads the entry again for every reader. While a load runs it is shared instead of starting another one.
    /// </summary>
    public void Refetch() => Entry?.Refetch();

    /// <summary>Leaves the shared entry; the last reader leaving cancels its load and drops it.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        effect?.Dispose();
        var entry = Entry;
        Entry = null;
        entry?.Detach(this);
    }

    /// <summary>The current value, formatted with the invariant culture (tracked); empty while not loaded.</summary>
    public override string ToString() => TemplateRuntime.Str(Value) ?? string.Empty;

    // The first reader's load or a settle touches the readers.
    internal void Touch() => version.Touch();

    // Joins the entry again after QueryClient.Clear.
    internal void Rejoin()
    {
        Entry = null;
        if (!disposed)
        {
            client.Join(this, Request);
        }

        version.Touch();
    }

    private T? Read()
    {
        var entry = Entry;
        if (entry is null)
        {
            return default;
        }

        if (entry.State == ResourceState.Errored)
        {
            throw new ResourceException(entry.Error!);
        }

        return entry.Latest;
    }

    private void Apply()
    {
        var request = next;
        next = default;
        if (!disposed)
        {
            Switch(request);
        }
    }

    private void Switch(QueryRequest<T> r)
    {
        var entry = Entry;
        if (r.Key.IsValid)
        {
            if (entry is not null && entry.Matches(r.Key, r.Source))
            {
                return;
            }

            Entry = null;
            entry?.Detach(this);
            Request = r;
            client.Join(this, r);
        }
        else
        {
            if (entry is null)
            {
                return;
            }

            Entry = null;
            entry.Detach(this);
            Request = default;
        }

        version.Touch();
    }
}
