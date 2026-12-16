#if !NETWASM
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.Server;

/// <summary>
/// A synchronization context that runs what is posted to it one at a time, on the loop of <see cref="Start{T}"/>: the
/// continuations of a render's awaits (resources completing) then never run in parallel, as in a browser. The render's
/// <see cref="RenderState"/> is bound to the thread while its code runs, whichever thread that is, and only then.
/// </summary>
/// <remarks>
/// The loop runs until the render's result is ready and every load it started has finished (see
/// <c>ServerRendering.InFlight</c>), so nothing of the render runs after <see cref="SerialRun{T}.Completion"/>. Then the
/// context is closed: what is posted later (an await the render did not track) runs one at a time on the thread pool,
/// bound to a throwaway state, so it can finish its cleanup but cannot reach this render's signals, another render or
/// the standalone state.
/// </remarks>
internal sealed class SerialContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> queue = new();
    private readonly RenderState state;
    private TaskCompletionSource<bool>? signal;
    private bool closed;
    private bool lateRunning;

    private SerialContext(RenderState state) => this.state = state;

    /// <summary>Runs <paramref name="body"/> and its continuations on <paramref name="state"/> until the render is done.</summary>
    public static SerialRun<T> Start<T>(RenderState state, Func<Task<T>> body)
    {
        var context = new SerialContext(state);
        var previous = Current;
        SetSynchronizationContext(context);
        var previousState = RenderState.Enter(state);
        var previousFlow = RenderState.Flow(state.Token);
        Task<T> task;
        try
        {
            task = body();
        }
        catch (Exception ex)
        {
            task = Task.FromException<T>(ex);
        }
        finally
        {
            RenderState.Flow(previousFlow);
            RenderState.Exit(previousState);
            SetSynchronizationContext(previous);
        }

        // A render that finished synchronously with nothing pending needs no loop (the common case for static pages).
        if (task.IsCompleted && state.Server.InFlight == 0)
        {
            lock (context.queue)
            {
                if (context.queue.Count == 0)
                {
                    context.closed = true;
                    return new SerialRun<T>(task, Task.CompletedTask);
                }
            }
        }

        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new SerialRun<T>(result.Task, context.Loop(task, result));
    }

    /// <summary>Runs a render to its end (see <see cref="Start{T}"/>) and returns its result.</summary>
    public static async Task<T> Run<T>(RenderState state, Func<Task<T>> body)
    {
        var run = Start(state, body);
        await run.Completion.ConfigureAwait(false);
        return await run.Result.ConfigureAwait(false);
    }

    private async Task Loop<T>(Task<T> task, TaskCompletionSource<T> result)
    {
        try
        {
            while (true)
            {
                Drain();
                if (task.IsCompleted && !result.Task.IsCompleted)
                {
                    Publish(task, result);
                }

                Task wait;
                lock (queue)
                {
                    if (queue.Count > 0)
                    {
                        continue;
                    }

                    // Drain() ran the last continuation of every load on this thread, so InFlight is current here.
                    if (task.IsCompleted && state.Server.InFlight == 0)
                    {
                        closed = true;
                        break;
                    }

                    signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = signal.Task;
                }

                if (task.IsCompleted)
                {
                    await wait.ConfigureAwait(false);
                }
                else
                {
                    await Task.WhenAny(wait, task).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            // A posted callback threw (an async void method): the render's result is that error, unless it was ready.
            result.TrySetException(ex);
            Close();
            throw;
        }
    }

    private static void Publish<T>(Task<T> task, TaskCompletionSource<T> result)
    {
        if (task.IsCanceled)
        {
            result.TrySetCanceled();
        }
        else if (task.IsFaulted)
        {
            result.TrySetException(task.Exception!.InnerExceptions);
        }
        else
        {
            result.TrySetResult(task.Result);
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        TaskCompletionSource<bool>? s;
        var runLate = false;
        lock (queue)
        {
            queue.Enqueue((d, state));
            s = signal;
            signal = null;
            if (closed && !lateRunning)
            {
                lateRunning = runLate = true;
            }
        }

        s?.TrySetResult(true);
        if (runLate)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static c => c.RunLate(), this, preferLocal: false);
        }
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("A server render does not support synchronous Send.");

    public override SynchronizationContext CreateCopy() => this;

    private void Close()
    {
        bool runLate;
        lock (queue)
        {
            closed = true;
            runLate = queue.Count > 0 && !lateRunning;
            lateRunning |= runLate;
        }

        if (runLate)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static c => c.RunLate(), this, preferLocal: false);
        }
    }

    private void Drain()
    {
        var previous = Current;
        SetSynchronizationContext(this);
        var previousState = RenderState.Enter(state);
        try
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (queue)
                {
                    if (queue.Count == 0)
                    {
                        return;
                    }

                    item = queue.Dequeue();
                }

                item.Callback(item.State);
            }
        }
        finally
        {
            RenderState.Exit(previousState);
            SetSynchronizationContext(previous);
        }
    }

    // What is posted after the context closed: one at a time, on a state of its own that no render or pool uses.
    private void RunLate()
    {
        var previous = Current;
        SetSynchronizationContext(this);
        var previousState = RenderState.Enter(new RenderState());
        try
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (queue)
                {
                    if (queue.Count == 0)
                    {
                        lateRunning = false;
                        return;
                    }

                    item = queue.Dequeue();
                }

                try
                {
                    item.Callback(item.State);
                }
                catch
                {
                    // Observed and dropped: nothing waits for the render any more, and its result was already reported.
                }
            }
        }
        finally
        {
            RenderState.Exit(previousState);
            SetSynchronizationContext(previous);
        }
    }
}

/// <summary>A render on a <see cref="SerialContext"/>: its result, and the end of everything it started.</summary>
internal readonly struct SerialRun<T>(Task<T> result, Task completion)
{
    /// <summary>The render's result (or its exception), as soon as it is ready.</summary>
    public Task<T> Result { get; } = result;

    /// <summary>
    /// Completes when the result is ready and every load the render started has finished, after which none of the
    /// render's code runs on its state. Faults when a callback posted to the render throws, and (from
    /// <c>ServerRenderer.StartIsolated</c>) when its unmount throws.
    /// </summary>
    public Task Completion { get; } = completion;
}
#endif
