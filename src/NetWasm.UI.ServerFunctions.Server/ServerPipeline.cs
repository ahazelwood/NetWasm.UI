using System;
using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>Reads the arguments of a server function request. Used by generated endpoints.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ServerRequest
{
    private readonly IServerExchange exchange;

    internal ServerRequest(ServerCallContext call, IServerExchange exchange, ServerServiceRegistration registration)
    {
        Call = call;
        this.exchange = exchange;
        Registration = registration;
    }

    /// <summary>The call.</summary>
    public ServerCallContext Call { get; }

    /// <summary>The operation.</summary>
    public ServerOperation Operation => Call.Operation;

    /// <summary>The contract's registration.</summary>
    public ServerServiceRegistration Registration { get; }

    /// <summary>Reads the <see cref="int"/> argument at <paramref name="index"/>.</summary>
    public int Int32(int index) => NullableInt32(index) ?? throw Invalid(index, "is required");

    /// <summary>Reads the <see cref="Nullable{Int32}"/> argument at <paramref name="index"/>.</summary>
    public int? NullableInt32(int index)
    {
        var raw = Raw(index);
        if (raw is null)
        {
            return null;
        }

        return int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid(index, "must be a whole number");
    }

    /// <summary>Reads the <see cref="long"/> argument at <paramref name="index"/>.</summary>
    public long Int64(int index) => NullableInt64(index) ?? throw Invalid(index, "is required");

    /// <summary>Reads the <see cref="Nullable{Int64}"/> argument at <paramref name="index"/>.</summary>
    public long? NullableInt64(int index)
    {
        var raw = Raw(index);
        if (raw is null)
        {
            return null;
        }

        return long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid(index, "must be a whole number");
    }

    /// <summary>Reads the <see cref="bool"/> argument at <paramref name="index"/>.</summary>
    public bool Boolean(int index) => NullableBoolean(index) ?? throw Invalid(index, "is required");

    /// <summary>Reads the <see cref="Nullable{Boolean}"/> argument at <paramref name="index"/>.</summary>
    public bool? NullableBoolean(int index) => Raw(index) switch
    {
        null => null,
        "true" => true,
        "false" => false,
        _ => throw Invalid(index, "must be true or false"),
    };

    /// <summary>Reads the <see cref="string"/> argument at <paramref name="index"/>; <c>null</c> when it is absent.</summary>
    public string? String(int index) => Raw(index);

    private string? Raw(int index)
    {
        var parameter = Operation.Parameters[index];
        if (parameter.InPath)
        {
            return exchange.GetPathValue(parameter.Name);
        }

        var value = exchange.GetQueryValue(parameter.Name, out var repeated);
        return repeated ? throw Invalid(index, "is given more than once") : value;
    }

    private ServerFunctionException Invalid(int index, string problem) =>
        new(ServerFunctionError.InvalidArgument, $"'{Operation.Parameters[index].Name}' {problem}.");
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

    void SetHeader(string name, string value);

    // Sets the status and content type; the body follows in Body. Discards a body written before.
    void Start(int status, string contentType);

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
    ServerCodec<TResult> json,
    ServerCodec<TResult>? messagePack,
    Func<object, ServerRequest, Task<TResult>> invoke) : ServerEndpoint(registration, operation)
{
    public ServerCodec<TResult> Json { get; } = json;

    public ServerCodec<TResult>? MessagePack { get; } = messagePack;

    public override async Task HandleAsync(IServerExchange exchange)
    {
        var registration = Registration;
        var operation = Operation;
        var messagePack = MessagePack is not null && ServerHttp.AcceptsMessagePack(exchange.Origin.GetRequestHeader("Accept"));
        exchange.SetHeader(ServerOperation.SignatureHeader, operation.Signature);
        exchange.SetHeader("Vary", "Accept");
        if (!registration.AllowsAnonymous)
        {
            exchange.SetHeader("Cache-Control", "no-store");
        }

        try
        {
            // Clients without the header (curl, a hand-written HttpClient) are served; a different contract is refused.
            var requested = exchange.Origin.GetRequestHeader(ServerOperation.SignatureHeader);
            if (!string.IsNullOrEmpty(requested) && !string.Equals(requested, operation.Signature, StringComparison.Ordinal))
            {
                throw new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The client has a different version of '{operation.Id}'. Reload the page.");
            }

            var call = new ServerCallContext(exchange.Origin, operation, exchange.Aborted, isHttp: true);
            await registration.AuthorizeAsync(call).ConfigureAwait(false);
            var guard = registration.CreateGuard(registration, exchange.Origin);
            var result = await invoke(guard, new ServerRequest(call, exchange, registration)).ConfigureAwait(false);
            if (messagePack)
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
            await ServerHttp.WriteErrorAsync(exchange, e.Error, e.Message, messagePack).ConfigureAwait(false);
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
        ServerFunctionError.Unavailable => 503,
        _ => 500,
    };

    public static ValueTask WriteErrorAsync(IServerExchange exchange, ServerFunctionError error, string message, bool messagePack)
    {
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
            exchange.Start(Status(error), MessagePackType);
            var writer = new MessagePackWriter(exchange.Body);
            writer.WriteMapHeader(2);
            writer.Write("error");
            writer.Write(error.ToString());
            writer.Write("message");
            writer.Write(message);
        }
        else
        {
            exchange.Start(Status(error), JsonType);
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
