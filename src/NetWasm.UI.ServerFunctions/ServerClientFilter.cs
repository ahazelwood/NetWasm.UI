using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Runs around each call a browser proxy sends: sees the operation, can add headers, retry, short-circuit with a result
/// (a mock or a cache) or observe the result or the exception. Added with
/// <see cref="ServerClientOptions.AddFilter"/>; the built-in one is <see cref="ServerRetryFilter"/>.
/// </summary>
/// <remarks>
/// Filters run in the order they are added, each around the next; the last one calls the server. A filter calls
/// <paramref name="next"/> zero or more times: not at all to answer itself (set <see cref="ServerRequestContext.Result"/>),
/// more than once to retry. Failures are <see cref="ServerFunctionException"/>s.
/// </remarks>
public interface IServerClientFilter
{
    /// <summary>Handles the call in <paramref name="context"/>, usually by awaiting <paramref name="next"/>.</summary>
    /// <param name="context">The call.</param>
    /// <param name="next">The rest of the pipeline: the following filters and then the server.</param>
    Task SendAsync(ServerRequestContext context, ServerClientDelegate next);
}

/// <summary>The rest of the client pipeline, passed to <see cref="IServerClientFilter.SendAsync"/>.</summary>
/// <param name="context">The call.</param>
public delegate Task ServerClientDelegate(ServerRequestContext context);

/// <summary>One call through the client filters: what is sent, and the result once it is known.</summary>
public sealed class ServerRequestContext
{
    private List<KeyValuePair<string, string>>? headers;
    private Dictionary<string, object?>? items;
    private object? result;

    internal ServerRequestContext(
        ServerOperation operation,
        ServerCodec codec,
        string path,
        byte[]? body,
        string? bodyType,
        bool resultNullable,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        Operation = operation;
        Codec = codec;
        Path = path;
        Body = body;
        BodyType = bodyType;
        ResultNullable = resultNullable;
        IdempotencyKey = idempotencyKey;
        CancellationToken = cancellationToken;
    }

    /// <summary>The operation being called: its ID, method, whether it is a query, idempotent, and its retries.</summary>
    public ServerOperation Operation { get; }

    /// <summary>The request path relative to the client's base URI, with the arguments filled in.</summary>
    public string Path { get; }

    /// <summary>
    /// The key sent in <see cref="ServerOperation.IdempotencyKeyHeader"/>: new for each call of an
    /// <see cref="ServerOperation.Idempotent"/> command and the same for all its retries, so the server runs it once;
    /// <c>null</c> for queries and other commands.
    /// </summary>
    public string? IdempotencyKey { get; }

    /// <summary>The caller's cancellation token.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Which try this is: 0 for the first, set by <see cref="ServerRetryFilter"/> before each retry.</summary>
    public int Attempt { get; set; }

    /// <summary>
    /// The result, once <c>next</c> returned or a filter set it (<c>null</c> for a command without one). Setting it
    /// before calling <c>next</c> answers the call without the server; it must be of the operation's result type (the
    /// caller gets an <see cref="InvalidCastException"/> otherwise).
    /// </summary>
    public object? Result
    {
        get => result;
        set
        {
            result = value;
            HasResult = true;
        }
    }

    /// <summary>Whether <see cref="Result"/> is set.</summary>
    public bool HasResult { get; private set; }

    /// <summary>
    /// Whether the server has sent the first item of a <see cref="ServerOperation.IsStream">streaming query</see>. From then
    /// on the items go to the caller as they arrive, so the call is never sent again: <see cref="ServerRetryFilter"/> retries
    /// a stream only before this is set. Always <c>false</c> for other operations.
    /// </summary>
    public bool StreamStarted { get; internal set; }

    /// <summary>State shared by the filters of this call.</summary>
    public IDictionary<string, object?> Items => items ??= new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Sends <paramref name="name"/> with every following try of this call, replacing an earlier value.</summary>
    /// <param name="name">The header name.</param>
    /// <param name="value">The value.</param>
    public void SetHeader(string name, string value)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        headers ??= new List<KeyValuePair<string, string>>(2);
        for (var i = 0; i < headers.Count; i++)
        {
            if (string.Equals(headers[i].Key, name, StringComparison.Ordinal))
            {
                headers[i] = new(name, value ?? throw new ArgumentNullException(nameof(value)));
                return;
            }
        }

        headers.Add(new(name, value ?? throw new ArgumentNullException(nameof(value))));
    }

    internal List<KeyValuePair<string, string>>? Headers => headers;

    // What the server call needs, written once: the arguments are serialized before the first try.
    internal ServerCodec Codec { get; }

    internal byte[]? Body { get; }

    internal string? BodyType { get; }

    internal bool ResultNullable { get; }

    // The reader of a streaming query: the terminal starts it on each try and sets it as the Result.
    internal ServerStreamReader? Stream { get; init; }

    internal TResult ResultAs<TResult>() => !HasResult
        ? throw new InvalidOperationException($"A client filter of '{Operation.Id}' returned without calling next or setting Result.")
        : result is null ? default! : (TResult)result;
}

/// <summary>
/// The built-in client filter that sends a failed call again, on by default: a query or an
/// <see cref="ServerOperation.Idempotent"/> command that fails with <see cref="ServerFunctionError.Unavailable"/>
/// (network error, timeout, 502, 503, 504) or <see cref="ServerFunctionError.InProgress"/> is retried up to
/// <see cref="MaxRetries"/> times, with exponential backoff and jitter. Other errors, cancellation and non-idempotent
/// commands are never retried, nor is a streaming query once its first item has arrived (<see cref="ServerRequestContext.StreamStarted"/>).
/// </summary>
/// <remarks>
/// Retry <c>n</c> (1-based) waits a random time between half and all of <c>min(MaxDelay, BaseDelay × 2^(n-1))</c>:
/// 100–200 ms, then 200–400 ms with the defaults. A <c>Retry-After</c> header (<see cref="ServerFunctionException.RetryAfter"/>)
/// replaces that wait; one longer than <see cref="MaxRetryAfter"/> ends the retries. <see cref="ServerOperation.Retries"/>
/// (<c>[Query(Retries = n)]</c>) overrides <see cref="MaxRetries"/> per operation.
/// </remarks>
public sealed class ServerRetryFilter : IServerClientFilter
{
    private ulong state;

    /// <summary>Creates a filter with the default policy.</summary>
    public ServerRetryFilter()
    {
        state = (ulong)Environment.TickCount64 * 0x9E3779B97F4A7C15UL | 1;
    }

    /// <summary>The filter registrations use unless they choose another (<see cref="ServerClientOptions.UseRetries"/>).</summary>
    public static ServerRetryFilter Default { get; } = new();

    /// <summary>How many times a call is sent again when its operation does not say (<see cref="ServerOperation.Retries"/>): 2.</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>The longest wait of the first retry; it doubles for each next one: 200 ms.</summary>
    public TimeSpan BaseDelay { get; init; } = new(200 * TimeSpan.TicksPerMillisecond);

    /// <summary>The longest wait between two tries without <c>Retry-After</c>: 2 s.</summary>
    public TimeSpan MaxDelay { get; init; } = new(2 * TimeSpan.TicksPerSecond);

    /// <summary>The longest <c>Retry-After</c> the filter waits for; with a longer one the error reaches the caller: 10 s.</summary>
    public TimeSpan MaxRetryAfter { get; init; } = new(10 * TimeSpan.TicksPerSecond);

    // Test seams: the wait in milliseconds (Task.Delay when null) and the random number.
    internal Func<int, CancellationToken, Task>? Delay { get; set; }

    internal Func<ulong>? Random { get; set; }

    /// <inheritdoc/>
    public async Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
    {
        while (true)
        {
            try
            {
                await next(context).ConfigureAwait(false);
                return;
            }
            catch (ServerFunctionException e) when (!context.StreamStarted && ShouldRetry(context.Operation, e, context.Attempt, out var delay))
            {
                await (Delay?.Invoke(delay, context.CancellationToken) ?? Task.Delay(delay, context.CancellationToken)).ConfigureAwait(false);
                context.Attempt++;
            }
        }
    }

    // Whether try `attempt` (0-based) of `operation`, which failed with `exception`, is sent again, and after how many
    // milliseconds. Integer math: no floating point or TimeSpan conversions in the Wasm.
    internal bool ShouldRetry(ServerOperation operation, ServerFunctionException exception, int attempt, out int delay)
    {
        delay = 0;
        if (!operation.Idempotent
            || attempt >= (operation.Retries ?? MaxRetries)
            || exception.Error is not (ServerFunctionError.Unavailable or ServerFunctionError.InProgress))
        {
            return false;
        }

        if (exception.RetryAfter is { } after)
        {
            delay = Milliseconds(after.Ticks);
            return after <= MaxRetryAfter;
        }

        var cap = BaseDelay.Ticks << Math.Min(attempt, 30);
        if (cap <= 0 || cap > MaxDelay.Ticks)
        {
            cap = MaxDelay.Ticks;
        }

        // A random wait in [cap - cap / 2, cap]: the top 32 random bits scale the half.
        var ms = Milliseconds(cap);
        var half = (ulong)(ms / 2);
        delay = ms - (int)half + (int)(((NextRandom() >> 32) * (half + 1)) >> 32);
        return true;
    }

    private static int Milliseconds(long ticks)
    {
        var ms = ticks / TimeSpan.TicksPerMillisecond;
        return ms < 0 ? 0 : ms > int.MaxValue ? int.MaxValue : (int)ms;
    }

    // xorshift64*: System.Random would add its tables to the Wasm, and jitter needs no quality.
    private ulong NextRandom()
    {
        if (Random is { } random)
        {
            return random();
        }

        var x = state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        state = x;
        return x * 0x2545F4914F6CDD1DUL;
    }
}
