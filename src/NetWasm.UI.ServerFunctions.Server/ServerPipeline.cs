using System;
using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Reads the arguments of a server function request: path segments, query-string values and the body. Used by generated
/// endpoints; each reader throws <see cref="ServerFunctionError.InvalidArgument"/> (400) for a malformed value.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ServerRequest
{
    private readonly IServerExchange exchange;
    private readonly ReadOnlyMemory<byte> body;
    private readonly bool messagePackBody;

    internal ServerRequest(ServerCallContext call, IServerExchange exchange, ServerServiceRegistration registration, ReadOnlyMemory<byte> body, bool messagePackBody)
    {
        Call = call;
        this.exchange = exchange;
        Registration = registration;
        this.body = body;
        this.messagePackBody = messagePackBody;
    }

    /// <summary>The call.</summary>
    public ServerCallContext Call { get; }

    /// <summary>The operation.</summary>
    public ServerOperation Operation => Call.Operation;

    /// <summary>The contract's registration.</summary>
    public ServerServiceRegistration Registration { get; }

    /// <summary>The text of the parameter at <paramref name="index"/>: its path segment or query-string value; <c>null</c> when absent.</summary>
    /// <param name="index">The parameter's index in <see cref="ServerOperation.Parameters"/>.</param>
    public string? Raw(int index)
    {
        var parameter = Operation.Parameters[index];
        return parameter.InPath ? exchange.GetPathValue(parameter.Name) : Raw(parameter.Name);
    }

    /// <summary>The query-string value named <paramref name="key"/> (a flattened DTO member); <c>null</c> when absent.</summary>
    /// <param name="key">The key.</param>
    public string? Raw(string key)
    {
        var value = exchange.GetQueryValue(key, out var repeated);
        return repeated ? throw Invalid(key, "is given more than once") : value;
    }

    /// <summary>Reads the body: the arguments of a command, in the format of its <c>Content-Type</c>.</summary>
    /// <param name="json">The JSON codec of the arguments.</param>
    /// <param name="messagePack">The MessagePack codec of the arguments.</param>
    public T Body<T>(ServerCodec<T> json, ServerCodec<T> messagePack)
    {
        var codec = messagePackBody ? messagePack : json;
        if (body.IsEmpty)
        {
            throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"'{Operation.Id}' needs a {codec.Format} body.");
        }

        try
        {
            return codec.Deserialize(body.Span) ?? throw new FormatException();
        }
        catch (FormatException)
        {
            throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"The body of '{Operation.Id}' is not valid {codec.Format} arguments.");
        }
    }

    /// <summary>The error for the missing argument <paramref name="name"/>.</summary>
    /// <param name="name">The parameter or member.</param>
    public ServerFunctionException Required(string name) => Invalid(name, "is required");

    /// <summary>Reads a whole number.</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public int? Int32(string? raw, string name) =>
        raw is null ? null : int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid(name, "must be a whole number");

    /// <summary>Reads a whole number.</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public long? Int64(string? raw, string name) =>
        raw is null ? null : long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid(name, "must be a whole number");

    /// <summary>Reads <c>true</c> or <c>false</c>.</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public bool? Boolean(string? raw, string name) => raw switch
    {
        null => null,
        "true" => true,
        "false" => false,
        _ => throw Invalid(name, "must be true or false"),
    };

    /// <summary>Reads a <see cref="System.Guid"/> (<c>D</c> format).</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public Guid? Guid(string? raw, string name) =>
        raw is null ? null : System.Guid.TryParseExact(raw, "D", out var value) ? value : throw Invalid(name, "must be a GUID");

    /// <summary>Reads an enum value, sent as its number.</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public long? Enum(string? raw, string name) => Int64(raw, name);

    /// <summary>Reads a <see cref="System.DateTime"/> (round-trip <c>O</c> format).</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public DateTime? DateTime(string? raw, string name) =>
        raw is null ? null : System.DateTime.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : throw Invalid(name, "must be a date and time");

    /// <summary>Reads a <see cref="System.DateOnly"/> (<c>yyyy-MM-dd</c>).</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public DateOnly? DateOnly(string? raw, string name) =>
        raw is null ? null : System.DateOnly.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : throw Invalid(name, "must be a date");

    /// <summary>Reads a <see cref="System.TimeOnly"/> (round-trip <c>O</c> format).</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public TimeOnly? TimeOnly(string? raw, string name) =>
        raw is null ? null : System.TimeOnly.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : throw Invalid(name, "must be a time");

    /// <summary>Reads a <see cref="System.TimeSpan"/> (constant <c>c</c> format).</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public TimeSpan? TimeSpan(string? raw, string name) =>
        raw is null ? null : System.TimeSpan.TryParseExact(raw, "c", CultureInfo.InvariantCulture, out var value) ? value : throw Invalid(name, "must be a duration");

    /// <summary>Reads a decimal number.</summary>
    /// <param name="raw">The text, or <c>null</c> when absent.</param>
    /// <param name="name">The parameter or member, for the error.</param>
    public decimal? Decimal(string? raw, string name) =>
        raw is null ? null : decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid(name, "must be a number");

    private static ServerFunctionException Invalid(string name, string problem) =>
        new(ServerFunctionError.InvalidArgument, $"'{name}' {problem}.");
}

/// <summary>One HTTP request to a server function, as a host adapter presents it to the shared pipeline.</summary>
internal interface IServerExchange
{
    ServerCallOrigin Origin { get; }

    CancellationToken Aborted { get; }

    bool HasStarted { get; }

    IBufferWriter<byte> Body { get; }

    string? GetPathValue(string name);

    string? GetQueryValue(string name, out bool repeated);

    // Reads the whole request body; null when it is longer than limit bytes.
    ValueTask<ReadOnlyMemory<byte>?> ReadBodyAsync(long limit);

    void SetHeader(string name, string value);

    // Sets the status and content type (none for an empty response); the body follows in Body. Discards a body written before.
    void Start(int status, string? contentType);

    // Sends what Body holds so far, for a streaming query; the response has started after the first flush.
    ValueTask FlushAsync();

    ValueTask CompleteAsync();
}

/// <summary>What the shared pipeline needs from a host: logging and policy authorization.</summary>
internal interface IServerHost
{
    // Names the host in messages: "AddServerService" or "ServerFunctionHost.Add".
    string RegisterMethod { get; }

    // Throws when the host cannot honor the options (a named policy without ASP.NET Core).
    void Validate(Type contract, ServerServiceOptions options);

    ValueTask<bool> AuthorizeAsync(ServerCallContext call, string? policy);

    void LogFailure(ServerCallOrigin origin, ServerOperation operation, Exception exception);

    // The store that dedupes idempotent commands, or null for none.
    IServerIdempotencyStore? GetIdempotencyStore(ServerCallOrigin origin);
}

/// <summary>An operation's HTTP endpoint: what the host adapter maps or matches.</summary>
internal abstract class ServerEndpoint(ServerServiceRegistration registration, ServerOperation operation)
{
    public ServerServiceRegistration Registration { get; } = registration;

    public ServerOperation Operation { get; } = operation;

    public abstract Task HandleAsync(IServerExchange exchange);
}

internal sealed class ServerEndpoint<TResult>(
    ServerServiceRegistration registration,
    ServerOperation<TResult> operation,
    ServerCodec<TResult>? json,
    ServerCodec<TResult>? messagePack,
    Func<object, ServerRequest, Task<TResult>> invoke) : ServerEndpoint(registration, operation)
{
    // Null for a ServerVoid result, answered with 204.
    public ServerCodec<TResult>? Json { get; } = json;

    public ServerCodec<TResult>? MessagePack { get; } = messagePack;

    // "private, max-age=60" for a query with [Query(HttpCache = …)]: sent with an ETag, and If-None-Match gets 304.
    // Null sends no-store.
    public string? CacheControl { get; init; }

    public override async Task HandleAsync(IServerExchange exchange)
    {
        var response = exchange;
        IServerIdempotencyStore? store = null;
        ServerIdempotencyKey scope = default;
        var token = string.Empty;
        var registration = Registration;
        var operation = Operation;
        var cacheControl = CacheControl;
        var accept = exchange.Origin.GetRequestHeader("Accept");
        var messagePack = Json is null ? ServerHttp.AcceptsMessagePack(accept) : MessagePack is not null && ServerHttp.AcceptsMessagePack(accept);
        exchange.SetHeader(ServerOperation.SignatureHeader, operation.Signature);
        exchange.SetHeader("Vary", "Accept");
        if (cacheControl is null)
        {
            exchange.SetHeader("Cache-Control", "no-store");
        }

        try
        {
            // Clients without the header (curl, a hand-written HttpClient) are served queries; a different contract is refused.
            var requested = exchange.Origin.GetRequestHeader(ServerOperation.SignatureHeader);
            if (!string.IsNullOrEmpty(requested) && !string.Equals(requested, operation.Signature, StringComparison.Ordinal))
            {
                throw new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The client has a different version of '{operation.Id}'. Reload the page.");
            }

            var body = ReadOnlyMemory<byte>.Empty;
            var messagePackBody = false;
            if (!operation.IsQuery)
            {
                // CSRF: a page on another site can send a form or text POST without asking, but not a custom header or a
                // JSON or MessagePack body; those need a CORS preflight the app does not answer.
                if (string.IsNullOrEmpty(requested))
                {
                    throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"'{operation.Id}' is a command: send the {ServerOperation.SignatureHeader} header.");
                }

                if (operation.HasBody)
                {
                    var type = exchange.Origin.GetRequestHeader("Content-Type");
                    if (ServerHttp.IsMessagePack(type))
                    {
                        messagePackBody = true;
                    }
                    else if (!ServerHttp.IsJson(type))
                    {
                        throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"The body of '{operation.Id}' must be application/json or application/vnd.msgpack.", 415);
                    }

                    body = await exchange.ReadBodyAsync(registration.MaxRequestBodySize).ConfigureAwait(false)
                        ?? throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"The body of '{operation.Id}' is larger than {registration.MaxRequestBodySize} bytes.", 413);
                }
            }

            var call = new ServerCallContext(exchange.Origin, operation, exchange.Aborted, isHttp: true);
            await registration.AuthorizeAsync(call).ConfigureAwait(false);
            if (!operation.IsQuery && operation.Idempotent
                && exchange.Origin.GetRequestHeader(ServerOperation.IdempotencyKeyHeader) is { Length: > 0 } key
                && registration.Registry.Host.GetIdempotencyStore(exchange.Origin) is { } idempotency)
            {
                // After authorization, so an unauthorized caller learns nothing about keys; scoped by user and operation.
                if (!ServerIdempotency.IsValidKey(key))
                {
                    throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"The {ServerOperation.IdempotencyKeyHeader} header of '{operation.Id}' must be 1 to 128 printable ASCII characters.");
                }

                var claimed = new ServerIdempotencyKey(ServerIdempotency.UserOf(call.User), operation.Id, key);
                var fingerprint = ServerIdempotency.Fingerprint(exchange, operation, body.Span);
                var claim = await idempotency.TryBeginAsync(claimed, fingerprint, exchange.Aborted).ConfigureAwait(false);
                if (claim.Entry is { } entry)
                {
                    if (entry.Fingerprint != fingerprint)
                    {
                        throw new ServerFunctionException(ServerFunctionError.InvalidArgument, $"The idempotency key of '{operation.Id}' was already used for a request with other arguments.");
                    }

                    if (entry.Response is not { } stored)
                    {
                        throw new ServerFunctionException(ServerFunctionError.InProgress, $"'{operation.Id}' is still running for this idempotency key.") { RetryAfter = TimeSpan.FromSeconds(1) };
                    }

                    exchange.SetHeader(ServerIdempotency.ReplayHeader, "true");
                    exchange.Start(stored.StatusCode, stored.ContentType);
                    exchange.Body.Write(stored.Body.Span);
                    await exchange.CompleteAsync().ConfigureAwait(false);
                    return;
                }

                // The response is recorded, stored, and only then sent: a repeat that arrives meanwhile gets InProgress.
                token = claim.Token ?? throw new InvalidOperationException("The idempotency store returned neither a claim nor an entry.");
                store = idempotency;
                scope = claimed;
                exchange = new RecordingExchange(exchange, fingerprint);
            }

            var guard = registration.CreateGuard(registration, exchange.Origin);
            var result = await invoke(guard, new ServerRequest(call, exchange, registration, body, messagePackBody)).ConfigureAwait(false);
            if (Json is null)
            {
                exchange.Start(204, null);
            }
            else if (cacheControl is not null)
            {
                await WriteCachedAsync(exchange, result, messagePack, cacheControl).ConfigureAwait(false);
                return;
            }
            else if (messagePack)
            {
                exchange.Start(200, ServerHttp.MessagePackType);
                MessagePack!.Serialize(exchange.Body, result);
            }
            else
            {
                exchange.Start(200, ServerHttp.JsonType);
                Json.Serialize(exchange.Body, result);
            }

            await exchange.CompleteAsync().ConfigureAwait(false);
        }
        catch (ServerFunctionException e) when (!exchange.HasStarted)
        {
            if (cacheControl is not null)
            {
                exchange.SetHeader("Cache-Control", "no-store");
            }

            if (e.RetryAfter is { } retryAfter && e.Error is ServerFunctionError.Unavailable or ServerFunctionError.InProgress)
            {
                exchange.SetHeader("Retry-After", ((long)Math.Ceiling(Math.Max(0, retryAfter.TotalSeconds))).ToString(CultureInfo.InvariantCulture));
            }

            await ServerHttp.WriteErrorAsync(exchange, e.Error, e.Message, messagePack, e.StatusCode).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (exchange.Aborted.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!exchange.HasStarted)
        {
            registration.Registry.Host.LogFailure(exchange.Origin, operation, e);
            if (cacheControl is not null)
            {
                exchange.SetHeader("Cache-Control", "no-store");
            }

            await ServerHttp.WriteErrorAsync(exchange, ServerFunctionError.Failed, ServerHttp.FailedMessage, messagePack).ConfigureAwait(false);
        }
        finally
        {
            if (store is not null && exchange is RecordingExchange recorded)
            {
                await recorded.EndAsync(store, scope, token, response, registration.Registry.Host, operation).ConfigureAwait(false);
            }
        }
    }

    // Encodes the result once to tag it: a request that already has this body (If-None-Match) gets 304 without it.
    private async Task WriteCachedAsync(IServerExchange exchange, TResult result, bool messagePack, string cacheControl)
    {
        var buffer = new ArrayBufferWriter<byte>();
        if (messagePack)
        {
            MessagePack!.Serialize(buffer, result);
        }
        else
        {
            Json!.Serialize(buffer, result);
        }

        var tag = ServerHttpCache.ETag(buffer.WrittenSpan);
        exchange.SetHeader("Cache-Control", cacheControl);
        exchange.SetHeader("ETag", tag);
        if (ServerHttpCache.Matches(exchange.Origin.GetRequestHeader("If-None-Match"), tag))
        {
            exchange.Start(304, null);
        }
        else
        {
            exchange.Start(200, messagePack ? ServerHttp.MessagePackType : ServerHttp.JsonType);
            exchange.Body.Write(buffer.WrittenSpan);
        }

        await exchange.CompleteAsync().ConfigureAwait(false);
    }
}

/// <summary>HTTP caching of queries: Cache-Control values, strong ETags and If-None-Match.</summary>
internal static class ServerHttpCache
{
    // The Cache-Control of a query, or null for no-store.
    public static string? CacheControl(HttpCacheMode mode, int maxAge) => mode switch
    {
        HttpCacheMode.Private => "private, max-age=" + maxAge.ToString(CultureInfo.InvariantCulture),
        HttpCacheMode.Public => "public, max-age=" + maxAge.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    // A strong ETag: 128 bits of a fast hash of the encoded body, in quotes. Not cryptographic (the body comes from the
    // server, and SHA-256 is not available to every host); it only has to tell two bodies of one URL apart.
    public static string ETag(ReadOnlySpan<byte> body)
    {
        ulong a = 0x9E3779B97F4A7C15UL ^ (ulong)body.Length, b = 0xC2B2AE3D27D4EB4FUL + (ulong)body.Length;
        var i = 0;
        for (; i + 8 <= body.Length; i += 8)
        {
            var word = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(i));
            a = Rotate((a ^ word) * 0x87C37B91114253D5UL, 31);
            b = Rotate((b + word) * 0x4CF5AD432745937FUL, 29) ^ a;
        }

        ulong tail = 0;
        for (var shift = 0; i < body.Length; i++, shift += 8)
        {
            tail |= (ulong)body[i] << shift;
        }

        a = Final(a ^ (tail * 0x87C37B91114253D5UL));
        b = Final(b + (tail * 0x4CF5AD432745937FUL) + a);
        Span<char> text = stackalloc char[34];
        text[0] = '"';
        Hex(a, text.Slice(1));
        Hex(b, text.Slice(17));
        text[33] = '"';
        return new string(text);
    }

    // If-None-Match: '*' or a comma-separated list of entity tags, compared weakly (a W/ prefix still matches).
    public static bool Matches(string? header, string tag)
    {
        if (string.IsNullOrEmpty(header))
        {
            return false;
        }

        var rest = header.AsSpan();
        var opaque = tag.AsSpan();
        while (rest.Length > 0)
        {
            while (rest.Length > 0 && (rest[0] == ' ' || rest[0] == '\t' || rest[0] == ','))
            {
                rest = rest.Slice(1);
            }

            if (rest.Length == 0)
            {
                break;
            }

            if (rest[0] == '*')
            {
                return true;
            }

            if (rest.Length > 2 && rest[0] == 'W' && rest[1] == '/')
            {
                rest = rest.Slice(2);
            }

            var end = rest.Length > 0 && rest[0] == '"' ? rest.Slice(1).IndexOf('"') + 2 : rest.IndexOf(',');
            if (end <= 0)
            {
                end = rest.Length;
            }

            if (rest.Slice(0, end).SequenceEqual(opaque))
            {
                return true;
            }

            rest = rest.Slice(end);
        }

        return false;
    }

    private static ulong Rotate(ulong value, int bits) => (value << bits) | (value >> (64 - bits));

    private static ulong Final(ulong h)
    {
        h ^= h >> 33;
        h *= 0xFF51AFD7ED558CCDUL;
        h ^= h >> 33;
        h *= 0xC4CEB9FE1A85EC53UL;
        return h ^ (h >> 33);
    }

    private static void Hex(ulong value, Span<char> into)
    {
        for (var i = 15; i >= 0; i--)
        {
            into[i] = "0123456789abcdef"[(int)(value & 0xF)];
            value >>= 4;
        }
    }
}

// Buffers the response of a claimed idempotent command, so it can be stored before it is sent.
internal sealed class RecordingExchange(IServerExchange inner, long fingerprint) : IServerExchange
{
    private readonly ArrayBufferWriter<byte> body = new();
    private int status;
    private string? contentType;
    private bool completed;

    public ServerCallOrigin Origin => inner.Origin;

    public CancellationToken Aborted => inner.Aborted;

    public bool HasStarted => false;

    public IBufferWriter<byte> Body => body;

    public long Fingerprint => fingerprint;

    public string? GetPathValue(string name) => inner.GetPathValue(name);

    public string? GetQueryValue(string name, out bool repeated) => inner.GetQueryValue(name, out repeated);

    public ValueTask<ReadOnlyMemory<byte>?> ReadBodyAsync(long limit) => inner.ReadBodyAsync(limit);

    public void SetHeader(string name, string value) => inner.SetHeader(name, value);

    public void Start(int status, string? contentType)
    {
        this.status = status;
        this.contentType = contentType;
        body.Clear();
    }

    // Only commands are recorded, and they do not stream.
    public ValueTask FlushAsync() => default;

    public ValueTask CompleteAsync()
    {
        completed = true;
        return default;
    }

    // Stores a response below 500 or releases the key (a server error or an aborted request may run again), then sends it.
    public async ValueTask EndAsync(IServerIdempotencyStore store, ServerIdempotencyKey key, string token, IServerExchange response, IServerHost host, ServerOperation operation)
    {
        var keep = completed && status < 500;
        try
        {
            if (keep)
            {
                await store.CompleteAsync(key, token, new ServerStoredResponse(status, contentType, body.WrittenMemory.ToArray()), CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await store.ReleaseAsync(key, token, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            host.LogFailure(inner.Origin, operation, e);
        }

        if (completed)
        {
            response.Start(status, contentType);
            response.Body.Write(body.WrittenSpan);
            await response.CompleteAsync().ConfigureAwait(false);
        }
    }
}

internal static class ServerIdempotency
{
    public const string ReplayHeader = "NwUi-Idempotent-Replay";

    public static bool IsValidKey(string key)
    {
        if (key.Length > 128)
        {
            return false;
        }

        foreach (var c in key)
        {
            if (c is < '!' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    // The name identifier claim, else the name of an authenticated user, else empty: anonymous callers share a scope, and
    // only the key (random, 128 bits from the browser) tells them apart.
    public static string UserOf(ClaimsPrincipal user)
    {
        if (user.FindFirst(ClaimTypes.NameIdentifier)?.Value is { Length: > 0 } id)
        {
            return id;
        }

        return user.Identity is { IsAuthenticated: true, Name: { } name } ? name : "";
    }

    // FNV-1a over the path and query arguments and the body: a repeat with other arguments is a client bug, not a retry.
    public static long Fingerprint(IServerExchange exchange, ServerOperation operation, ReadOnlySpan<byte> body)
    {
        var hash = 14695981039346656037UL;
        var parameters = operation.Parameters;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.InBody)
            {
                continue;
            }

            var value = parameter.InPath ? exchange.GetPathValue(parameter.Name) : exchange.GetQueryValue(parameter.Name, out _);
            hash = Mix(hash, (uint)i);
            if (value is null)
            {
                hash = Mix(hash, 0xFFFF_FFFF);
                continue;
            }

            foreach (var c in value)
            {
                hash = Mix(hash, c);
            }
        }

        hash = Mix(hash, 0xFFFF_FFFE);
        foreach (var b in body)
        {
            hash = (hash ^ b) * 1099511628211UL;
        }

        return (long)hash;
    }

    private static ulong Mix(ulong hash, uint value)
    {
        for (var i = 0; i < 4; i++)
        {
            hash = (hash ^ (byte)value) * 1099511628211UL;
            value >>= 8;
        }

        return hash;
    }
}

internal static class ServerHttp
{
    public const string FailedMessage = "The server could not complete the request.";
    public const string JsonType = "application/json; charset=utf-8";
    public const string MessagePackType = "application/vnd.msgpack";
    public const string NdjsonType = "application/x-ndjson; charset=utf-8";

    // MessagePack only when the client names it; anything else (*/*, application/json, nothing) gets JSON.
    public static bool AcceptsMessagePack(string? accept) =>
        accept is not null && (ContainsAscii(accept, "application/vnd.msgpack") || ContainsAscii(accept, "application/x-msgpack"));

    public static int Status(ServerFunctionError error) => error switch
    {
        ServerFunctionError.InvalidArgument => 400,
        ServerFunctionError.Unauthenticated => 401,
        ServerFunctionError.Forbidden => 403,
        ServerFunctionError.NotFound => 404,
        ServerFunctionError.ContractMismatch => 409,
        ServerFunctionError.Conflict => 409,
        ServerFunctionError.InProgress => 409,
        ServerFunctionError.Unavailable => 503,
        _ => 500,
    };

    public static ValueTask WriteErrorAsync(IServerExchange exchange, ServerFunctionError error, string message, bool messagePack, int? statusCode = null)
    {
        // An argument error may say why more precisely (413 too large, 415 wrong content type); other kinds keep their status.
        var status = error == ServerFunctionError.InvalidArgument && statusCode is 413 or 415 ? statusCode.Value : Status(error);
        message = SafeMessage(error, message);
        if (messagePack)
        {
            exchange.Start(status, MessagePackType);
            var writer = new MessagePackWriter(exchange.Body);
            writer.WriteMapHeader(2);
            writer.Write("error");
            writer.Write(error.ToString());
            writer.Write("message");
            writer.Write(message);
        }
        else
        {
            exchange.Start(status, JsonType);
            using (var writer = new Utf8JsonWriter(exchange.Body))
            {
                writer.WriteStartObject();
                writer.WriteString("error"u8, error.ToString());
                writer.WriteString("message"u8, message);
                writer.WriteEndObject();
            }
        }

        return exchange.CompleteAsync();
    }

    // Fixed messages where the text could reveal internals or policy details.
    public static string SafeMessage(ServerFunctionError error, string message) => error switch
    {
        ServerFunctionError.Failed or ServerFunctionError.InvalidResponse => FailedMessage,
        ServerFunctionError.Unauthenticated => "Sign in to continue.",
        ServerFunctionError.Forbidden => "Access denied.",
        _ => message,
    };

    public static bool IsJson(string? contentType) => MediaTypeIs(contentType, "application/json");

    public static bool IsMessagePack(string? contentType) =>
        MediaTypeIs(contentType, "application/vnd.msgpack") || MediaTypeIs(contentType, "application/x-msgpack");

    public static string MethodName(ServerMethod method) => method switch
    {
        ServerMethod.Get => "GET",
        ServerMethod.Put => "PUT",
        ServerMethod.Patch => "PATCH",
        ServerMethod.Delete => "DELETE",
        _ => "POST",
    };

    // The media type before any parameters ("application/json; charset=utf-8"), compared without ASCII case.
    private static bool MediaTypeIs(string? contentType, string mediaType)
    {
        if (contentType is null)
        {
            return false;
        }

        var type = contentType.AsSpan();
        var semicolon = type.IndexOf(';');
        return EqualsAscii((semicolon < 0 ? type : type.Slice(0, semicolon)).Trim(' '), mediaType);
    }

    // Case-insensitive for ASCII letters only: no culture or Unicode tables in the Wasm.
    public static bool ContainsAscii(string text, string value)
    {
        for (var i = 0; i + value.Length <= text.Length; i++)
        {
            var j = 0;
            while (j < value.Length && EqualsAscii(text[i + j], value[j]))
            {
                j++;
            }

            if (j == value.Length)
            {
                return true;
            }
        }

        return false;
    }

    public static bool EqualsAscii(char a, char b) => a == b || ((a | 0x20) == (b | 0x20) && (a | 0x20) is >= 'a' and <= 'z');

    public static bool EqualsAscii(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (!EqualsAscii(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static string LowerAscii(string value)
    {
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= 'A' and <= 'Z')
            {
                chars[i] = (char)(chars[i] | 0x20);
            }
        }

        return new string(chars);
    }
}
