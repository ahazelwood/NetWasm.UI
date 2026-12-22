using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Who may call a server contract registered with <c>AddServerService</c> (choose exactly one) and, optionally, the format
/// of its transfer state.
/// </summary>
public sealed class ServerServiceOptions
{
    internal ServerServiceOptions()
    {
    }

    internal bool IsConfigured { get; private set; }

    internal bool Anonymous { get; private set; }

    internal string? Policy { get; private set; }

    internal bool FormatSet { get; private set; }

    internal ServerFormat Format { get; private set; }

    internal JsonSerializerContext? JsonContext { get; private set; }

    /// <summary>
    /// Server-rendered pages carry results (transfer state) in JSON, written by generated codecs. This is the default; the
    /// endpoints answer each request in the format it asks for (JSON or MessagePack) either way.
    /// </summary>
    public ServerServiceOptions UseJson() => SetFormat(ServerFormat.Json, null);

    /// <summary>
    /// JSON responses and transfer state are written with <paramref name="context"/>, which must declare
    /// (<c>[JsonSerializable]</c>) every result type, instead of generated codecs. Use it with
    /// <c>AddServerClient&lt;T&gt;(o =&gt; o.UseJson(context))</c> in the browser.
    /// </summary>
    /// <param name="context">The source-generated JSON context.</param>
    public ServerServiceOptions UseJson(JsonSerializerContext context) =>
        SetFormat(ServerFormat.Json, context ?? throw new ArgumentNullException(nameof(context)));

    /// <summary>
    /// Server-rendered pages carry results (transfer state) in MessagePack, base64-encoded: use it with
    /// <c>AddServerClient&lt;T&gt;(o =&gt; o.UseMessagePack())</c>, or the browser refetches what the page carries.
    /// </summary>
    public ServerServiceOptions UseMessagePack() => SetFormat(ServerFormat.MessagePack, null);

    /// <summary>Anyone may call the contract, signed in or not.</summary>
    public ServerServiceOptions AllowAnonymous() => Set(anonymous: true, policy: null);

    /// <summary>Callers must satisfy the default authorization policy (by default, be signed in).</summary>
    public ServerServiceOptions RequireAuthorization() => Set(anonymous: false, policy: null);

    /// <summary>Callers must satisfy the authorization policy named <paramref name="policy"/>.</summary>
    public ServerServiceOptions RequireAuthorization(string policy)
    {
        if (string.IsNullOrEmpty(policy))
        {
            throw new ArgumentException("Name the authorization policy.", nameof(policy));
        }

        return Set(anonymous: false, policy);
    }

    private ServerServiceOptions SetFormat(ServerFormat format, JsonSerializerContext? context)
    {
        if (FormatSet)
        {
            throw new InvalidOperationException("The format of the server contract is already set: call one of UseJson() and UseMessagePack().");
        }

        FormatSet = true;
        Format = format;
        JsonContext = context;
        return this;
    }

    private ServerServiceOptions Set(bool anonymous, string? policy)
    {
        if (IsConfigured)
        {
            throw new InvalidOperationException("Access to the server contract is already set: call one of AllowAnonymous() and RequireAuthorization().");
        }

        IsConfigured = true;
        Anonymous = anonymous;
        Policy = policy;
        return this;
    }
}

/// <summary>Called by the code the NwUi.ServerFunctions source generator writes for <c>AddServerService</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ServerServices
{
    /// <summary>Records the registration of <paramref name="contract"/> and the services its guard needs.</summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="configure"/> did not choose who may call the contract, or the contract, one of its IDs or one of its
    /// routes is already registered.
    /// </exception>
    public static ServerServiceRegistration Register(IServiceCollection services, Type contract, Action<ServerServiceOptions> configure, ServerOperation[] operations, Action<IEndpointRouteBuilder, ServerServiceRegistration> map)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(map);

        var options = new ServerServiceOptions();
        configure(options);
        if (!options.IsConfigured)
        {
            throw new InvalidOperationException(
                $"Choose who may call {contract.Name}: options.AllowAnonymous(), options.RequireAuthorization() or options.RequireAuthorization(\"policy\").");
        }

        var registry = services.FirstOrDefault(static d => d.ServiceType == typeof(ServerFunctionRegistry))?.ImplementationInstance as ServerFunctionRegistry;
        if (registry is null)
        {
            registry = new ServerFunctionRegistry();
            services.AddSingleton(registry);
        }

        var registration = new ServerServiceRegistration(contract, options, operations, map);
        registry.Add(registration);
        services.AddHttpContextAccessor();
        if (!options.Anonymous)
        {
            services.AddAuthorizationCore();
        }

        return registration;
    }
}

/// <summary>
/// A server contract registered with <c>AddServerService</c>: its operations and who may call them. The generated guard
/// and endpoints use it to authorize, report failures and write responses.
/// </summary>
public sealed class ServerServiceRegistration
{
    private readonly Action<IEndpointRouteBuilder, ServerServiceRegistration> map;
    private readonly JsonSerializerContext? jsonContext;
    private readonly Dictionary<ServerOperation, object> codecs = [];

    internal ServerServiceRegistration(Type contract, ServerServiceOptions options, ServerOperation[] operations, Action<IEndpointRouteBuilder, ServerServiceRegistration> map)
    {
        Contract = contract;
        AllowsAnonymous = options.Anonymous;
        Policy = options.Policy;
        Format = options.Format;
        jsonContext = options.JsonContext;
        Operations = operations;
        this.map = map;
    }

    /// <summary>The <see cref="IServerContract"/> interface.</summary>
    public Type Contract { get; }

    /// <summary>The contract's operations.</summary>
    public IReadOnlyList<ServerOperation> Operations { get; }

    /// <summary>Whether anyone may call the contract (<see cref="ServerServiceOptions.AllowAnonymous"/>).</summary>
    public bool AllowsAnonymous { get; }

    /// <summary>The authorization policy callers must satisfy, or <c>null</c> for the default policy (or <see cref="AllowsAnonymous"/>).</summary>
    public string? Policy { get; }

    /// <summary>The format of transfer state (<see cref="ServerServiceOptions.UseMessagePack"/>); responses use the format each request asks for.</summary>
    public ServerFormat Format { get; }

    /// <summary>
    /// Records the codecs of <paramref name="operation"/>'s result. Called by the code the generator writes for
    /// <c>AddServerService</c>; with <see cref="ServerServiceOptions.UseJson(JsonSerializerContext)"/> the context replaces
    /// <paramref name="json"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no JSON codec, or the JSON context does not declare the result type.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerServiceRegistration AddCodecs<TResult>(ServerOperation<TResult> operation, ServerCodec<TResult>? json, ServerCodec<TResult>? messagePack)
    {
        ArgumentNullException.ThrowIfNull(operation);
        json = jsonContext is null ? json : ServerCodec.Json<TResult>(jsonContext);
        if (json is null)
        {
            throw new InvalidOperationException(
                $"{Contract.Name} needs a JSON context for '{operation.Id}': its result is not supported by generated codecs. Call options.UseJson(context).");
        }

        if (Format == ServerFormat.MessagePack && messagePack is null)
        {
            throw new InvalidOperationException($"The result of '{operation.Id}' in {Contract.Name} is not supported by generated MessagePack codecs.");
        }

        codecs[operation] = new Codecs<TResult>(json, messagePack);
        return this;
    }

    /// <summary>The codec of <paramref name="operation"/>'s transfer state, in <see cref="Format"/>. Used by the generated guard.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerCodec<TResult>? TransferCodec<TResult>(ServerOperation<TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!codecs.TryGetValue(operation, out var found))
        {
            return null;
        }

        var pair = (Codecs<TResult>)found;
        return Format == ServerFormat.MessagePack ? pair.MessagePack : pair.Json;
    }

    /// <summary>
    /// Checks that the current request's user may call <paramref name="operation"/>. Called by the generated guard before
    /// it validates the arguments or calls the implementation.
    /// </summary>
    /// <exception cref="ServerFunctionException"><see cref="ServerFunctionError.Unauthenticated"/> or <see cref="ServerFunctionError.Forbidden"/>.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Task AuthorizeAsync(IServiceProvider services, ServerOperation operation)
    {
        if (AllowsAnonymous)
        {
            return Task.CompletedTask;
        }

        var user = services.GetService<IHttpContextAccessor>()?.HttpContext?.User;
        return AuthorizeAsync(services, user);
    }

    /// <summary>Whether the guard replaces <paramref name="exception"/> with <see cref="ServerFunctionError.Failed"/>: anything but a <see cref="ServerFunctionException"/> or the caller's cancellation.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool Hides(Exception exception, CancellationToken cancellationToken) =>
        exception is not ServerFunctionException && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested);

    /// <summary>Logs <paramref name="exception"/> and returns the <see cref="ServerFunctionError.Failed"/> error the caller sees instead.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerFunctionException Fail(IServiceProvider services, ServerOperation operation, Exception exception)
    {
        Log.Failed(services, operation, exception);
        return new ServerFunctionException(ServerFunctionError.Failed, FailedMessage);
    }

    /// <summary>Maps <paramref name="operation"/>'s GET endpoint. Called by generated code from <c>MapServerFunctions</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public IEndpointConventionBuilder MapGet<TResult>(IEndpointRouteBuilder endpoints, ServerOperation<TResult> operation, Func<HttpContext, ServerRequest, Task<TResult>> invoke)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(invoke);
        if (!codecs.TryGetValue(operation, out var found))
        {
            throw new InvalidOperationException($"'{operation.Id}' has no codecs: rebuild the app so the source generator registers them.");
        }

        var pair = (Codecs<TResult>)found;
        return endpoints.MapGet(operation.Route, (RequestDelegate)(context => HandleAsync(context, operation, pair, invoke)))
            .WithDisplayName("Server function " + operation.Id);
    }

    internal void Map(IEndpointRouteBuilder endpoints) => map(endpoints, this);

    internal const string FailedMessage = "The server could not complete the request.";

    private async Task AuthorizeAsync(IServiceProvider services, ClaimsPrincipal? user)
    {
        user ??= new ClaimsPrincipal(new ClaimsIdentity());
        var authorization = services.GetRequiredService<IAuthorizationService>();
        AuthorizationResult result;
        if (Policy is null)
        {
            var policy = await services.GetRequiredService<IAuthorizationPolicyProvider>().GetDefaultPolicyAsync().ConfigureAwait(false);
            result = await authorization.AuthorizeAsync(user, resource: null, policy).ConfigureAwait(false);
        }
        else
        {
            result = await authorization.AuthorizeAsync(user, resource: null, Policy).ConfigureAwait(false);
        }

        if (!result.Succeeded)
        {
            throw user.Identity?.IsAuthenticated == true
                ? new ServerFunctionException(ServerFunctionError.Forbidden, "Access denied.")
                : new ServerFunctionException(ServerFunctionError.Unauthenticated, "Sign in to continue.");
        }
    }

    private async Task HandleAsync<TResult>(HttpContext context, ServerOperation<TResult> operation, Codecs<TResult> pair, Func<HttpContext, ServerRequest, Task<TResult>> invoke)
    {
        var response = context.Response;
        var messagePack = pair.MessagePack is not null && AcceptsMessagePack(context.Request.Headers.Accept);
        response.Headers[ServerOperation.SignatureHeader] = operation.Signature;
        response.Headers.Vary = "Accept";
        if (!AllowsAnonymous)
        {
            response.Headers.CacheControl = "no-store";
        }

        try
        {
            // Clients without the header (curl, a hand-written HttpClient) are served; a different contract is refused.
            var requested = context.Request.Headers[ServerOperation.SignatureHeader];
            if (!StringValues.IsNullOrEmpty(requested) && !string.Equals(requested.ToString(), operation.Signature, StringComparison.Ordinal))
            {
                throw new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The client has a different version of '{operation.Id}'. Reload the page.");
            }

            if (!AllowsAnonymous)
            {
                await AuthorizeAsync(context.RequestServices, context.User).ConfigureAwait(false);
            }

            var result = await invoke(context, new ServerRequest(context, operation, this)).ConfigureAwait(false);
            response.StatusCode = StatusCodes.Status200OK;
            if (messagePack)
            {
                response.ContentType = MessagePackType;
                pair.MessagePack!.Serialize(response.BodyWriter, result);
            }
            else
            {
                response.ContentType = JsonType;
                pair.Json.Serialize(response.BodyWriter, result);
            }

            await response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);
        }
        catch (ServerFunctionException e) when (!response.HasStarted)
        {
            await WriteErrorAsync(context, e.Error, e.Message, messagePack).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!response.HasStarted)
        {
            Log.Failed(context.RequestServices, operation, e);
            await WriteErrorAsync(context, ServerFunctionError.Failed, FailedMessage, messagePack).ConfigureAwait(false);
        }
    }

    private const string JsonType = "application/json; charset=utf-8";
    private const string MessagePackType = "application/vnd.msgpack";

    // MessagePack only when the client names it; anything else (*/*, application/json, nothing) gets JSON.
    private static bool AcceptsMessagePack(StringValues accept)
    {
        foreach (var value in accept)
        {
            if (value is not null
                && (value.Contains("application/vnd.msgpack", StringComparison.OrdinalIgnoreCase) || value.Contains("application/x-msgpack", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task WriteErrorAsync(HttpContext context, ServerFunctionError error, string message, bool messagePack)
    {
        var response = context.Response;
        response.StatusCode = error switch
        {
            ServerFunctionError.InvalidArgument => StatusCodes.Status400BadRequest,
            ServerFunctionError.Unauthenticated => StatusCodes.Status401Unauthorized,
            ServerFunctionError.Forbidden => StatusCodes.Status403Forbidden,
            ServerFunctionError.NotFound => StatusCodes.Status404NotFound,
            ServerFunctionError.ContractMismatch => StatusCodes.Status409Conflict,
            ServerFunctionError.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        };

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
            response.ContentType = MessagePackType;
            WriteMessagePackError(response.BodyWriter, error, message);
            await response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            return;
        }

        response.ContentType = JsonType;
        await using var writer = new Utf8JsonWriter(response.Body);
        writer.WriteStartObject();
        writer.WriteString("error"u8, error.ToString());
        writer.WriteString("message"u8, message);
        writer.WriteEndObject();
        await writer.FlushAsync(context.RequestAborted).ConfigureAwait(false);
    }

    private static void WriteMessagePackError(System.Buffers.IBufferWriter<byte> output, ServerFunctionError error, string message)
    {
        var writer = new MessagePackWriter(output);
        writer.WriteMapHeader(2);
        writer.Write("error");
        writer.Write(error.ToString());
        writer.Write("message");
        writer.Write(message);
    }

    private sealed class Codecs<TResult>(ServerCodec<TResult> json, ServerCodec<TResult>? messagePack)
    {
        public ServerCodec<TResult> Json { get; } = json;

        public ServerCodec<TResult>? MessagePack { get; } = messagePack;
    }
}

/// <summary>Reads the arguments of a server function request. Used by generated endpoints.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ServerRequest
{
    internal ServerRequest(HttpContext context, ServerOperation operation, ServerServiceRegistration registration)
    {
        Context = context;
        Operation = operation;
        Registration = registration;
    }

    /// <summary>The request.</summary>
    public HttpContext Context { get; }

    /// <summary>The operation.</summary>
    public ServerOperation Operation { get; }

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
            return Context.Request.RouteValues.TryGetValue(parameter.Name, out var value) ? value as string : null;
        }

        var values = Context.Request.Query[parameter.Name];
        return values.Count switch
        {
            0 => null,
            1 => values[0],
            _ => throw Invalid(index, "is given more than once"),
        };
    }

    private ServerFunctionException Invalid(int index, string problem) =>
        new(ServerFunctionError.InvalidArgument, $"'{Operation.Parameters[index].Name}' {problem}.");
}

internal sealed class ServerFunctionRegistry
{
    private readonly List<ServerServiceRegistration> registrations = [];
    private readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> routes = new(StringComparer.Ordinal);

    public IReadOnlyList<ServerServiceRegistration> Registrations => registrations;

    public bool Mapped { get; set; }

    public void Add(ServerServiceRegistration registration)
    {
        var name = registration.Contract.FullName ?? registration.Contract.Name;
        if (registrations.Any(r => r.Contract == registration.Contract))
        {
            throw new InvalidOperationException($"{name} is already registered with AddServerService; a contract has one implementation.");
        }

        var added = new List<(string Id, string Route)>();
        foreach (var operation in registration.Operations)
        {
            var route = Normalize(operation.Route);
            if (ids.TryGetValue(operation.Id, out var other) || added.Any(a => a.Id == operation.Id))
            {
                throw new InvalidOperationException($"The operation ID '{operation.Id}' of {name} is also used by {other ?? name}.");
            }

            if (routes.TryGetValue(route, out other) || added.Any(a => a.Route == route))
            {
                throw new InvalidOperationException($"The route '{operation.Route}' of {name} is also used by {other ?? name}.");
            }

            added.Add((operation.Id, route));
        }

        foreach (var (id, route) in added)
        {
            ids[id] = name;
            routes[route] = name;
        }

        registrations.Add(registration);
    }

    // Literal segments match case-insensitively in ASP.NET Core routing; parameters match anything.
    private static string Normalize(string route) => string.Join('/', route.Split('/').Select(static s => s.StartsWith('{') ? "{}" : s.ToLowerInvariant()));
}

internal static partial class Log
{
    public static void Failed(IServiceProvider services, ServerOperation operation, Exception exception)
    {
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("NetWasm.UI.ServerFunctions");
        if (logger is not null)
        {
            Failed(logger, operation.Id, exception);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Server function {Operation} failed.")]
    private static partial void Failed(ILogger logger, string operation, Exception exception);
}
