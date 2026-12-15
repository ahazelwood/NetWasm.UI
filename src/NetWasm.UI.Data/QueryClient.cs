using System;
using System.Collections.Generic;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Data;

/// <summary>
/// Holds the active query entries: readers of the same key from the same source share one entry, its load and its
/// result. An entry lives while it has readers; the last one leaving cancels its load and drops it (there is no cache
/// of inactive results).
/// </summary>
/// <remarks>
/// <para>In the browser, one per app: <c>builder.AddQueries()</c>. A server render gets its own client automatically;
/// one you pass in a render's services must be created for that render, never shared as a singleton (results would
/// leak between requests): using a client in a second server render throws.</para>
/// <para>Single-threaded, like the rest of the reactive runtime.</para>
/// </remarks>
public sealed class QueryClient : IDisposable
{
    private static readonly RenderLocal<object> RenderToken = new(static () => new object());

    private Partition? partitions;
    private object? render;
    private bool disposed;

    /// <summary>
    /// Receives diagnostics, such as a server value that could not be read during hydration (which then loads again).
    /// Messages name the operation, never arguments or values. <c>null</c> (the default) writes them to the console's
    /// error output.
    /// </summary>
    public Action<string>? OnDiagnostic { get; set; }

    /// <summary>Drops every entry: running loads are cancelled and each active reader loads its query once again.</summary>
    /// <exception cref="ObjectDisposedException">The client is disposed.</exception>
    public void Clear()
    {
        ThrowIfDisposed();
        var entries = Take();
        if (entries.Count != 0)
        {
            Scheduler.Batch(() =>
            {
                foreach (var entry in entries)
                {
                    entry.Reset(rejoin: true);
                }
            });
        }
    }

    /// <summary>Drops every entry and cancels running loads; readers become <see cref="ResourceState.Unresolved"/> and new readers throw.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        var entries = Take();
        if (entries.Count != 0)
        {
            Scheduler.Batch(() =>
            {
                foreach (var entry in entries)
                {
                    entry.Reset(rejoin: false);
                }
            });
        }
    }

    internal void Join<T>(Query<T> reader, QueryRequest<T> request)
    {
        ThrowIfDisposed();
        if (HydrationData.IsServerRendering)
        {
            BindToRender();
        }

        var partition = partitions;
        while (partition is not null && !ReferenceEquals(partition.Source, request.Source))
        {
            partition = partition.Next;
        }

        if (partition is null)
        {
            partition = new Partition(request.Source) { Next = partitions };
            partitions = partition;
        }

        var key = request.Key.ToString();
        QueryEntry<T> entry;
        if (partition.Entries.TryGetValue(key, out var existing))
        {
            entry = existing as QueryEntry<T> ?? throw new InvalidOperationException(
                "The query '" + request.Key.Operation + "' is read with two different value types; give each its own operation ID.");
        }
        else
        {
            entry = new QueryEntry<T>(this, partition, key, request);
            partition.Entries.Add(key, entry);
        }

        reader.Entry = entry;
        entry.Attach(reader);
    }

    internal void Remove(Partition partition, string key)
    {
        partition.Entries.Remove(key);
        if (partition.Entries.Count != 0)
        {
            return;
        }

        if (partitions == partition)
        {
            partitions = partition.Next;
            return;
        }

        for (var p = partitions; p is not null; p = p.Next)
        {
            if (p.Next == partition)
            {
                p.Next = partition.Next;
                return;
            }
        }
    }

    internal void Diagnostic(string message)
    {
        if (OnDiagnostic is { } handler)
        {
            handler(message);
        }
        else
        {
            Console.Error.WriteLine(message);
        }
    }

    private List<QueryEntryBase> Take()
    {
        var entries = new List<QueryEntryBase>();
        for (var p = partitions; p is not null; p = p.Next)
        {
            entries.AddRange(p.Entries.Values);
        }

        partitions = null;
        return entries;
    }

    private void BindToRender()
    {
        var token = RenderToken.Value;
        if (render is null)
        {
            render = token;
        }
        else if (render != token)
        {
            throw new InvalidOperationException(
                "This QueryClient was already used by another server render. A server render creates its own client: don't register QueryClient as a singleton on the server.");
        }
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(QueryClient));
        }
    }

    // The entries read from one source (a service instance, compared by reference).
    internal sealed class Partition(object? source)
    {
        public readonly object? Source = source;
        public readonly Dictionary<string, QueryEntryBase> Entries = new();
        public Partition? Next;
    }
}
