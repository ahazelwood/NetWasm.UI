#if !NETWASM
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.Server;

/// <summary>
/// A synchronization context that runs what is posted to it one at a time, on the loop of <see cref="Run{T}"/>: the
/// continuations of a render's awaits (resources completing) then never run in parallel, as in a browser. The render's
/// <see cref="RenderState"/> is bound to the thread while its code runs, whichever thread that is, and only then.
/// </summary>
internal sealed class SerialContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> queue = new();
    private readonly RenderState state;
    private TaskCompletionSource<bool>? signal;

    private SerialContext(RenderState state) => this.state = state;

    public static async Task<T> Run<T>(RenderState state, Func<Task<T>> body)
    {
        var context = new SerialContext(state);
        var previous = Current;
        SetSynchronizationContext(context);
        var previousState = RenderState.Enter(state);
        Task<T> task;
        try
        {
            task = body();
        }
        finally
        {
            RenderState.Exit(previousState);
            SetSynchronizationContext(previous);
        }

        while (true)
        {
            context.Drain();
            Task wait;
            lock (context.queue)
            {
                if (context.queue.Count > 0)
                {
                    continue;
                }

                if (task.IsCompleted)
                {
                    break;
                }

                context.signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = context.signal.Task;
            }

            await Task.WhenAny(wait, task).ConfigureAwait(false);
        }

        return await task.ConfigureAwait(false);
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        TaskCompletionSource<bool>? s;
        lock (queue)
        {
            queue.Enqueue((d, state));
            s = signal;
            signal = null;
        }

        s?.TrySetResult(true);
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("A server render does not support synchronous Send.");

    public override SynchronizationContext CreateCopy() => this;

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
}
#endif
