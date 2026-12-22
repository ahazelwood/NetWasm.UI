using System;
using System.Buffers;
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

    public override async Task HandleAsync(IServerExchange exchange)
    {
        var registration = Registration;
        var operation = Operation;
        var accept = exchange.Origin.GetRequestHeader("Accept");
        var messagePack = Json is null ? ServerHttp.AcceptsMessagePack(accept) : MessagePack is not null && ServerHttp.AcceptsMessagePack(accept);
        exchange.SetHeader(ServerOperation.SignatureHeader, operation.Signature);
        exchange.SetHeader("Vary", "Accept");
        if (!registration.AllowsAnonymous || !operation.IsQuery)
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
            var guard = registration.CreateGuard(registration, exchange.Origin);
            var result = await invoke(guard, new ServerRequest(call, exchange, registration, body, messagePackBody)).ConfigureAwait(false);
            if (Json is null)
            {
                exchange.Start(204, null);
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
            await ServerHttp.WriteErrorAsync(exchange, e.Error, e.Message, messagePack, e.StatusCode).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (exchange.Aborted.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!exchange.HasStarted)
        {
            registration.Registry.Host.LogFailure(exchange.Origin, operation, e);
            await ServerHttp.WriteErrorAsync(exchange, ServerFunctionError.Failed, ServerHttp.FailedMessage, messagePack).ConfigureAwait(false);
        }
    }
}

internal static class ServerHttp
{
    public const string FailedMessage = "The server could not complete the request.";
    public const string JsonType = "application/json; charset=utf-8";
    public const string MessagePackType = "application/vnd.msgpack";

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
        ServerFunctionError.Unavailable => 503,
        _ => 500,
    };

    public static ValueTask WriteErrorAsync(IServerExchange exchange, ServerFunctionError error, string message, bool messagePack, int? statusCode = null)
    {
        // An argument error may say why more precisely (413 too large, 415 wrong content type); other kinds keep their status.
        var status = error == ServerFunctionError.InvalidArgument && statusCode is 413 or 415 ? statusCode.Value : Status(error);
        // Fixed messages where the text could reveal internals or policy details.
        message = error switch
        {
            ServerFunctionError.Failed or ServerFunctionError.InvalidResponse => FailedMessage,
            ServerFunctionError.Unauthenticated => "Sign in to continue.",
            ServerFunctionError.Forbidden => "Access denied.",
            _ => message,
        };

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
