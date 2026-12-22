using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

// The body of a streaming response on ServerFunctionHost: the endpoint writes chunks as it flushes and the host (the wasi:http
// bindings copy the response content to the outgoing body) reads them as they come. The writer waits while more than
// Limit bytes are unread. Disposing it (the host stopped reading) cancels the call.
internal sealed class HostStreamBody(CancellationTokenSource abort) : Stream
{
    private const int Limit = 64 * 1024;

    private readonly object gate = new();
    private readonly Queue<byte[]> chunks = new();
    private ReadOnlyMemory<byte> current;
    private int unread;
    private bool completed;
    private bool failed;
    private bool disposed;
    private TaskCompletionSource? readable;
    private TaskCompletionSource? writable;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public ValueTask WriteAsync(byte[] chunk, CancellationToken cancellationToken)
    {
        TaskCompletionSource? wake;
        Task? wait = null;
        lock (gate)
        {
            if (disposed)
            {
                throw new OperationCanceledException(abort.Token);
            }

            chunks.Enqueue(chunk);
            unread += chunk.Length;
            wake = readable;
            readable = null;
            if (unread > Limit)
            {
                wait = (writable ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
        }

        wake?.TrySetResult();
        return wait is null ? default : new ValueTask(wait.WaitAsync(cancellationToken));
    }

    // The endpoint wrote the end: the reader gets the rest, then the end of the stream.
    public void Complete() => End(fail: false);

    // The endpoint stopped without the end frame: the reader gets the rest, then an error, so the client sees a cut-off stream.
    public void Fail() => End(fail: true);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task wait;
            lock (gate)
            {
                if (current.IsEmpty && chunks.Count > 0)
                {
                    current = chunks.Dequeue();
                }

                if (!current.IsEmpty || buffer.IsEmpty)
                {
                    var count = Math.Min(buffer.Length, current.Length);
                    current.Span.Slice(0, count).CopyTo(buffer.Span);
                    current = current.Slice(count);
                    unread -= count;
                    if (unread <= Limit / 2 && writable is { } wake)
                    {
                        writable = null;
                        wake.TrySetResult();
                    }

                    return count;
                }

                if (completed)
                {
                    return failed ? throw new IOException("The server function stopped before the end of its stream.") : 0;
                }

                wait = (readable ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        TaskCompletionSource? wake;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            chunks.Clear();
            current = default;
            wake = writable;
            writable = null;
        }

        // Canceled before the writer wakes, so it sees an aborted call.
        if (!completed || failed)
        {
            try
            {
                abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        wake?.TrySetResult();
        base.Dispose(disposing);
    }

    private void End(bool fail)
    {
        TaskCompletionSource? wake;
        lock (gate)
        {
            if (completed)
            {
                return;
            }

            completed = true;
            failed = fail;
            wake = readable;
            readable = null;
        }

        wake?.TrySetResult();
    }
}
