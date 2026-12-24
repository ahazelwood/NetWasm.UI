using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.Reactive;

/// <summary>Where a <see cref="Resource{T}"/> is in its load cycle.</summary>
public enum ResourceState
{
    /// <summary>Nothing requested yet (a keyed resource whose source is null).</summary>
    Unresolved,

    /// <summary>The first load is running; there is no value yet.</summary>
    Pending,

    /// <summary>The last load succeeded (or <see cref="Resource{T}.Mutate"/> set a value).</summary>
    Ready,

    /// <summary>A reload is running; <see cref="Resource{T}.Latest"/> still holds the previous value.</summary>
    Refreshing,

    /// <summary>The last load failed; see <see cref="Resource{T}.Error"/>.</summary>
    Errored,
}

/// <summary>Factory methods for <see cref="Resource{T}"/>.</summary>
public static class Resource
{
    /// <summary>A resource that loads once (and again on <see cref="Resource{T}.Refetch"/>).</summary>
    public static Resource<T> Create<T>(Func<CancellationToken, Task<T>> fetcher) => new(() => fetcher);

    /// <summary>
    /// A resource whose value is carried from a server render to the browser under <paramref name="key"/>, so a
    /// hydrating page does not load it again. During a server render (NwUi.Server) the loaded value is written into
    /// the page with <paramref name="serialize"/>; in the browser the first load reads it back with
    /// <paramref name="deserialize"/> instead of calling <paramref name="fetcher"/>. <see cref="Resource{T}.Refetch"/>
    /// and later loads call <paramref name="fetcher"/>. Without server state it is a plain
    /// <see cref="Create{T}(Func{CancellationToken, Task{T}})"/>.
    /// <code>
    /// var users = Resource.Create("users", ct => api.GetUsersAsync(ct),
    ///     v => JsonSerializer.Serialize(v, ApiJson.Default.UserArray),
    ///     s => JsonSerializer.Deserialize(s, ApiJson.Default.UserArray)!);
    /// </code>
    /// The value is visible in the page source: never transfer secrets.
    /// </summary>
    /// <param name="key">Unique among the keyed resources of one page.</param>
    /// <param name="fetcher">Loads the value.</param>
    /// <param name="serialize">Turns the value into a string (JSON, typically with a source-generated context).</param>
    /// <param name="deserialize">The inverse of <paramref name="serialize"/>.</param>
    public static Resource<T> Create<T>(string key, Func<CancellationToken, Task<T>> fetcher, Func<T, string> serialize, Func<string, T> deserialize)
    {
        if (key is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        if (serialize is null)
        {
            throw new ArgumentNullException(nameof(serialize));
        }

        if (deserialize is null)
        {
            throw new ArgumentNullException(nameof(deserialize));
        }

        return new(() => fetcher, key, serialize, deserialize);
    }

    /// <summary>
    /// A resource that reloads whenever <paramref name="source"/> changes (it is read reactively).
    /// While the source is <c>null</c> nothing is loaded and the state is <see cref="ResourceState.Unresolved"/>.
    /// A load still running when the source changes is cancelled and its result ignored.
    /// </summary>
    public static Resource<T> Create<TSource, T>(Func<TSource?> source, Func<TSource, CancellationToken, Task<T>> fetcher) =>
        new(() =>
        {
            var key = source();
            if (key is null)
            {
                return null;
            }

            return ct => fetcher(key, ct);
        });

    /// <summary>
    /// <see cref="Create{TSource, T}(Func{TSource}, Func{TSource, CancellationToken, Task{T}})"/> for a
    /// value-type key: return <c>null</c> from <paramref name="source"/> to load nothing.
    /// </summary>
    public static Resource<T> Create<TSource, T>(Func<TSource?> source, Func<TSource, CancellationToken, Task<T>> fetcher)
        where TSource : struct =>
        new(() =>
        {
            var key = source();
            if (key is not { } value)
            {
                return null;
            }

            return ct => fetcher(value, ct);
        });
}

/// <summary>
/// Async data as reactive state: loads with a <see cref="Task{T}"/> and exposes <see cref="State"/>,
/// <see cref="Value"/>, <see cref="Loading"/> and <see cref="Error"/> as tracked reads, so bindings
/// update when the load finishes. Created while building, it is disposed (and any running load is
/// cancelled) with its owner scope, and it registers its loads with the nearest <see cref="Suspense"/>.
/// <code>
/// var user = Resource.Create(() => userId.Value, (id, ct) => api.GetUserAsync(id, ct));
/// // Text(() => user.Loading ? "Loading…" : user.Value!.Name)
/// </code>
/// </summary>
public sealed class Resource<T> : IReadOnlySignal<T?>, IDisposable
{
    private readonly Signal<int> version = new(0);
    private readonly Effect tracker;
    private readonly SuspenseRegistry? suspense;
    private Func<CancellationToken, Task<T>>? fetcher;
    private CancellationTokenSource? cts;
    private int loadId;
    private bool counted;
    private bool disposed;
    private T? latest;
    private Exception? error;
    private ResourceState state;
    private readonly string? transferKey;
    private readonly Func<T, string>? serialize;
    private bool transferred;

    internal Resource(Func<Func<CancellationToken, Task<T>>?> request, string? transferKey = null, Func<T, string>? serialize = null, Func<string, T>? deserialize = null)
    {
        if (transferKey is not null && deserialize is not null && TransferState.TryTake(transferKey, out var text))
        {
            try
            {
                latest = deserialize(text);
                transferred = true;
            }
            catch (Exception)
            {
                // Unreadable server state: load it as if there were none.
                latest = default;
            }
        }

        this.transferKey = transferKey;
        this.serialize = serialize;

        if (Scope.Current is { } scope)
        {
            if (scope.TryGetContext(SuspenseRegistry.Key, out var registry))
            {
                suspense = (SuspenseRegistry?)registry;
            }

            scope.Register(this);
        }

        tracker = new Effect(() =>
        {
            var next = request();
            Tracker.Untracked(() => Start(next));
        });
    }

    /// <summary>The loaded value (tracked). Throws the load error when <see cref="State"/> is <see cref="ResourceState.Errored"/>, so a failed load reaches the nearest <see cref="ErrorBoundary"/>.</summary>
    public T? Value
    {
        get
        {
            _ = version.Value;
            if (state == ResourceState.Errored)
            {
                throw new ResourceException(error!);
            }

            return latest;
        }
    }

    /// <summary>The most recent successful value (tracked). Never throws.</summary>
    public T? Latest
    {
        get
        {
            _ = version.Value;
            return latest;
        }
    }

    public ResourceState State
    {
        get
        {
            _ = version.Value;
            return state;
        }
    }

    /// <summary>True while a load is running (first load or reload).</summary>
    public bool Loading
    {
        get
        {
            _ = version.Value;
            return state == ResourceState.Pending || state == ResourceState.Refreshing;
        }
    }

    /// <summary>The error from the last load, or null.</summary>
    public Exception? Error
    {
        get
        {
            _ = version.Value;
            return error;
        }
    }

    /// <summary>Runs the fetcher again with the current source.</summary>
    public void Refetch()
    {
        if (!disposed)
        {
            Start(fetcher);
        }
    }

    /// <summary>Sets the value locally (optimistic update) and cancels any running load.</summary>
    public void Mutate(T value)
    {
        if (disposed)
        {
            return;
        }

        Cancel();
        latest = value;
        error = null;
        Settle(ResourceState.Ready);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        // Each also when the one before throws (a cleanup of the source, or code the token calls): the load must be
        // cancelled, and a Suspense must not wait for it for good.
        try
        {
            tracker.Dispose();
        }
        finally
        {
            try
            {
                Cancel();
            }
            finally
            {
                Uncount();
            }
        }
    }

    private void Start(Func<CancellationToken, Task<T>>? next)
    {
        fetcher = next;
        if (transferred)
        {
            // The first load: the value came with the server-rendered page.
            transferred = false;
            if (next is not null)
            {
                state = ResourceState.Ready;
                return;
            }
        }

        Cancel();
        if (next is null)
        {
            latest = default;
            error = null;
            Settle(ResourceState.Unresolved);
            return;
        }

        var id = ++loadId;
        cts = new CancellationTokenSource();
        Task<T> task;
        try
        {
            task = next(cts.Token);
        }
        catch (Exception ex)
        {
            task = Task.FromException<T>(ex);
        }

        if (task.IsCompleted)
        {
            Complete(id, task);
            return;
        }

        if (!counted)
        {
            counted = true;
            suspense?.Add();
        }

        state = state == ResourceState.Ready || state == ResourceState.Refreshing ? ResourceState.Refreshing : ResourceState.Pending;
        version.Touch();
        _ = Await(id, task, ServerRendering.LoadStarted());
    }

    private async Task Await(int id, Task<T> task, int render)
    {
        try
        {
            await task;
        }
        catch (Exception)
        {
            // Observed below through the task itself.
        }

        try
        {
            Complete(id, task);
        }
        finally
        {
            ServerRendering.LoadFinished(render);
        }
    }

    private void Complete(int id, Task<T> task)
    {
        if (disposed || id != loadId)
        {
            return;
        }

        cts = null;
        if (task.Status == TaskStatus.RanToCompletion)
        {
            latest = task.Result;
            error = null;
            if (transferKey is not null && TransferState.Recording)
            {
                TransferState.Record(transferKey, serialize!(latest));
            }

            Settle(ResourceState.Ready);
            return;
        }

        error = task.Exception?.InnerException ?? new OperationCanceledException();
        Settle(ResourceState.Errored);
    }

    private void Settle(ResourceState next)
    {
        state = next;
        Scheduler.Batch(() =>
        {
            version.Touch();
            Uncount();
        });
    }

    private void Cancel()
    {
        loadId++;
        var source = cts;
        cts = null;
        source?.Cancel();
    }

    private void Uncount()
    {
        if (counted)
        {
            counted = false;
            suspense?.Done();
        }
    }

    /// <summary>The current value, formatted with the invariant culture (tracked); empty while not loaded.</summary>
    public override string ToString() => TemplateRuntime.Str(Value) ?? string.Empty;
}

/// <summary>Thrown when reading <see cref="Resource{T}.Value"/> after the load failed.</summary>
public sealed class ResourceException : Exception
{
    public ResourceException(Exception inner)
        : base(inner.Message, inner)
    {
    }
}

/// <summary>Counts the loads pending under a <see cref="Suspense"/>.</summary>
internal sealed class SuspenseRegistry
{
    internal static readonly object Key = new();

    private readonly Signal<int> pending = new(0);

    public int Pending => pending.Value;

    public void Add() => pending.Value++;

    public void Done() => pending.Value--;
}
