using System;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Data;

internal abstract class QueryEntryBase
{
    // Releases the entry (cancelling its load) and detaches its readers; with rejoin, they join the client again.
    internal abstract void Reset(bool rejoin);

    // Loads again for the active readers, cancelling a load that may have started before the data changed.
    internal abstract void Invalidate();

    internal abstract QueryKey Key { get; }

    // For QueryCacheState only. Cancels a running load, keeping the previous value; true when one was running.
    internal abstract bool StopLoad();

    // For QueryCacheState only: drops a kept entry whose CacheTime ended, unless a reader came back or it was cleared.
    internal abstract void Drop();
}

// One shared query: its load, its result and the readers that read it.
internal sealed class QueryEntry<T> : QueryEntryBase
{
    private readonly QueryClient client;
    private readonly QueryClient.Partition partition;
    private readonly string key;
    private readonly QueryKey queryKey;
    private readonly Func<CancellationToken, Task<T>> fetch;
    private readonly QueryTransfer<T>? transfer;
    private readonly Action run;
    private readonly Action settle;
    private readonly Action begin;
    private CancellationTokenSource? cts;
    private Task<T>? started;
    private Query<T>? readers;
    private QueryEntryCache? cache;
    private int count;
    private int generation;
    private bool seeded;
    private bool loading;
    private bool recorded;
    private bool released;

    internal QueryEntry(QueryClient client, QueryClient.Partition partition, string key, QueryRequest<T> request)
    {
        this.client = client;
        this.partition = partition;
        this.key = key;
        queryKey = request.Key;
        fetch = request.Fetch;
        transfer = request.Transfer;
        run = Run;
        settle = Settle;
        begin = BeginReaders;
        State = ResourceState.Pending;
        if (transfer is not null && HydrationData.TryTake(key, out var recorded))
        {
            Seed(recorded);
        }
    }

    internal T? Latest { get; private set; }

    internal Exception? Error { get; private set; }

    internal ResourceState State { get; private set; }

    internal override QueryKey Key => queryKey;

    internal bool Matches(QueryKey other, object? source) => ReferenceEquals(partition.Source, source) && other.ToString() == key;

    internal void Attach(Query<T> reader)
    {
        reader.Previous = null;
        reader.Next = readers;
        if (readers is not null)
        {
            readers.Previous = reader;
        }

        readers = reader;
        count++;
        var policy = reader.Request.Cache;
        if (policy is not null)
        {
            // A QueryCache exists, so its constructor has set Create.
            cache ??= QueryEntryCache.Create!(count > 1, State == ResourceState.Ready);
        }

        if (cache is not null && cache.Join(policy))
        {
            // Back to a kept, stale entry: the kept value stays visible while one shared load runs.
            Start();
        }
        else if (loading)
        {
            reader.Tracker.Begin();
        }
        else if (generation == 0 && !seeded)
        {
            Start();
        }
    }

    internal void Detach(Query<T> reader)
    {
        if (released)
        {
            return;
        }

        Unlink(reader);
        reader.Tracker.End();
        if (--count == 0)
        {
            if (cache is not null && cache.Keep(this))
            {
                return;
            }

            client.Remove(partition, key);
            Release();
        }
    }

    internal void Refetch()
    {
        if (!released && !loading)
        {
            Start();
        }
    }

    internal override void Invalidate()
    {
        if (released)
        {
            return;
        }

        if (count == 0)
        {
            // Kept without readers: the next reader loads it again.
            cache!.Stale = true;
            return;
        }

        Start();
    }

    internal override void Reset(bool rejoin)
    {
        Release();
        var reader = readers;
        readers = null;
        count = 0;
        while (reader is not null)
        {
            var next = reader.Next;
            reader.Previous = null;
            reader.Next = null;
            reader.Tracker.End();
            if (rejoin)
            {
                reader.Rejoin();
            }
            else
            {
                reader.Entry = null;
                reader.Touch();
            }

            reader = next;
        }
    }

    private void Seed(string recorded)
    {
        try
        {
            if (transfer!.TryRead(recorded, out var payload))
            {
                Latest = transfer.Deserialize(payload);
                State = ResourceState.Ready;
                seeded = true;
                return;
            }

            client.Diagnostic("NwUi.Data: the server's result for query '" + queryKey.Operation + "' has another version; loading it again.");
        }
        catch (Exception)
        {
            client.Diagnostic("NwUi.Data: the server's result for query '" + queryKey.Operation + "' could not be read; loading it again.");
        }
    }

    private void Start()
    {
        var id = ++generation;
        var wasLoading = loading;
        cts?.Cancel();
        cts = new CancellationTokenSource();
        Scheduler.Untracked(run);
        var task = started!;
        started = null;
        if (task.IsCompleted)
        {
            Complete(id, task);
            return;
        }

        loading = true;
        State = State == ResourceState.Ready || State == ResourceState.Refreshing ? ResourceState.Refreshing : ResourceState.Pending;
        if (!wasLoading)
        {
            // A restarted load keeps the readers' pending count from the load it replaces.
            Scheduler.Batch(begin);
        }

        // Keeps a server render (and its request) waiting until the task has ended, even when the readers are gone.
        LoadTracker? load = null;
        if (HydrationData.IsServerRendering)
        {
            load = new LoadTracker();
            load.Begin();
        }

        _ = Await(id, task, load);
    }

    private void Run()
    {
        try
        {
            started = fetch(cts!.Token) ?? throw new InvalidOperationException("A query fetch returned a null task.");
        }
        catch (Exception ex)
        {
            started = Task.FromException<T>(ex);
        }
    }

    private async Task Await(int id, Task<T> task, LoadTracker? load)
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
            load?.End();
        }
    }

    private void Complete(int id, Task<T> task)
    {
        if (released || id != generation)
        {
            return;
        }

        cts = null;
        loading = false;
        if (task.Status == TaskStatus.RanToCompletion)
        {
            Latest = task.Result;
            Error = null;
            State = ResourceState.Ready;
            if (transfer is not null && !recorded && HydrationData.IsServerRendering)
            {
                recorded = true;
                Record(Latest);
            }
        }
        else
        {
            Error = task.Exception?.InnerException ?? new OperationCanceledException();
            State = ResourceState.Errored;
        }

        cache?.Settled(State == ResourceState.Ready);
        Scheduler.Batch(settle);
    }

    private void Record(T value)
    {
        string text;
        try
        {
            text = transfer!.Write(value);
        }
        catch (Exception)
        {
            client.Diagnostic("NwUi.Data: the result of query '" + queryKey.Operation + "' could not be written into the page; the browser loads it again.");
            return;
        }

        HydrationData.Record(key, text);
    }

    private void BeginReaders()
    {
        for (var reader = readers; reader is not null; reader = reader.Next)
        {
            reader.Tracker.Begin();
            reader.Touch();
        }
    }

    private void Settle()
    {
        for (var reader = readers; reader is not null; reader = reader.Next)
        {
            reader.Touch();
            reader.Tracker.End();
        }
    }

    private void Release()
    {
        released = true;
        generation++;
        loading = false;
        var source = cts;
        cts = null;
        source?.Cancel();
    }

    internal override bool StopLoad()
    {
        if (!loading)
        {
            return false;
        }

        generation++;
        loading = false;
        var source = cts;
        cts = null;
        source?.Cancel();
        if (State == ResourceState.Refreshing)
        {
            State = ResourceState.Ready;
        }

        return true;
    }

    internal override void Drop()
    {
        if (!released && count == 0)
        {
            client.Remove(partition, key);
            Release();
        }
    }

    private void Unlink(Query<T> reader)
    {
        if (reader.Previous is { } previous)
        {
            previous.Next = reader.Next;
        }
        else
        {
            readers = reader.Next;
        }

        if (reader.Next is { } next)
        {
            next.Previous = reader.Previous;
        }

        reader.Previous = null;
        reader.Next = null;
    }
}
