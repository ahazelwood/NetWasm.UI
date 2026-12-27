using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// A server contract registered with <c>AddServerService</c> or <see cref="ServerFunctionHost"/>: its operations, who may
/// call them and its filters. The generated guard and endpoints use it to authorize, filter, report failures and write
/// responses. Not for direct use: its members may change in any version.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ServerServiceRegistration
{
    private readonly ServerFunctionRegistry registry;
    private readonly JsonSerializerContext? jsonContext;
    private readonly Func<ServerCallContext, bool>? authorize;
    private readonly IServerFunctionFilter[] contractFilters;
    private readonly Dictionary<ServerOperation, ServerEndpoint> endpoints = [];
    private ServerFunctionDelegate? pipeline;

    internal ServerServiceRegistration(
        ServerFunctionRegistry registry,
        Type contract,
        ServerServiceOptions options,
        ServerOperation[] operations,
        Func<ServerServiceRegistration, ServerCallOrigin, object> createGuard,
        Action<NetWasm.UI.Services, Func<object>>? addService)
    {
        this.registry = registry;
        Contract = contract;
        AllowsAnonymous = options.Anonymous;
        Policy = options.Policy;
        authorize = options.AuthorizeCallback;
        Format = options.Format;
        jsonContext = options.JsonContext;
        contractFilters = options.Filters?.ToArray() ?? [];
        MaxRequestBodySize = options.MaxRequestBodySize;
        Operations = operations;
        CreateGuard = createGuard;
        AddService = addService;
    }

    /// <summary>The <see cref="IServerContract"/> interface.</summary>
    public Type Contract { get; }

    /// <summary>The contract's operations.</summary>
    public IReadOnlyList<ServerOperation> Operations { get; }

    /// <summary>Whether anyone may call the contract (<see cref="ServerServiceOptions.AllowAnonymous"/>).</summary>
    public bool AllowsAnonymous { get; }

    /// <summary>The authorization policy callers must satisfy, or <c>null</c> for the default policy, an <see cref="ServerServiceOptions.Authorize"/> callback or <see cref="AllowsAnonymous"/>.</summary>
    public string? Policy { get; }

    /// <summary>The format of transfer state (<see cref="ServerServiceOptions.UseMessagePack"/>); responses use the format each request asks for.</summary>
    public ServerFormat Format { get; }

    /// <summary>The largest request body a command accepts (<see cref="ServerServiceOptions.MaxRequestBodySize"/>).</summary>
    public long MaxRequestBodySize { get; }

    /// <summary>Whether calls run through server filters (<see cref="IServerFunctionFilter"/>). Used by the generated guard.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool HasFilters => Pipeline is not null;

    internal Func<ServerServiceRegistration, ServerCallOrigin, object> CreateGuard { get; }

    internal Action<NetWasm.UI.Services, Func<object>>? AddService { get; }

    internal IEnumerable<ServerEndpoint> Endpoints => endpoints.Values;

    // Global filters first (outermost), then the contract's. Built on the first call, which freezes the global filters.
    private ServerFunctionDelegate? Pipeline
    {
        get
        {
            if (Volatile.Read(ref pipeline) is { } built)
            {
                return built == Unfiltered ? null : built;
            }

            var filters = registry.FreezeFilters();
            ServerFunctionDelegate next = static context => context.Body!.RunAsync(context);
            var count = 0;
            for (var i = contractFilters.Length - 1; i >= 0; i--, count++)
            {
                next = Wrap(contractFilters[i], next);
            }

            for (var i = filters.Length - 1; i >= 0; i--, count++)
            {
                next = Wrap(filters[i], next);
            }

            Volatile.Write(ref pipeline, count == 0 ? Unfiltered : next);
            return count == 0 ? null : next;
        }
    }

    private static readonly ServerFunctionDelegate Unfiltered = static _ => default;

    /// <summary>
    /// Records <paramref name="operation"/>: the codecs of its result and how its HTTP endpoint calls the guard. Called by the
    /// code the generator writes for <c>AddServerService</c> and <see cref="ServerFunctionHost"/>; with
    /// <see cref="ServerServiceOptions.UseJson(JsonSerializerContext)"/> the context replaces <paramref name="json"/>.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="json">The generated JSON codec, or <c>null</c> when a JSON context replaces it.</param>
    /// <param name="messagePack">The generated MessagePack codec, or <c>null</c> when the result is not supported by generated codecs.</param>
    /// <param name="invoke">Reads the arguments from the request and calls the guard (the first argument) without authorizing again.</param>
    /// <exception cref="InvalidOperationException">There is no JSON codec, or the JSON context does not declare the result type.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerServiceRegistration AddOperation<TResult>(ServerOperation<TResult> operation, ServerCodec<TResult>? json, ServerCodec<TResult>? messagePack, Func<object, ServerRequest, Task<TResult>> invoke)
        => AddOperation(operation, json, messagePack, HttpCacheMode.None, 0, invoke);

    /// <summary>
    /// Records <paramref name="operation"/>, a query that HTTP caches may keep (<see cref="QueryAttribute.HttpCache"/>): its
    /// responses carry <c>Cache-Control</c> and an <c>ETag</c>, and a request whose <c>If-None-Match</c> holds that ETag gets
    /// <c>304 Not Modified</c>. Called by the code the generator writes.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="json">The generated JSON codec, or <c>null</c> when a JSON context replaces it.</param>
    /// <param name="messagePack">The generated MessagePack codec, or <c>null</c> when the result is not supported by generated codecs.</param>
    /// <param name="httpCache">Who may keep the response.</param>
    /// <param name="maxAge">The <c>max-age</c>, in seconds.</param>
    /// <param name="invoke">Reads the arguments from the request and calls the guard (the first argument) without authorizing again.</param>
    /// <exception cref="InvalidOperationException">
    /// There is no JSON codec; <paramref name="httpCache"/> is set on a command; or it is <see cref="HttpCacheMode.Public"/>
    /// and the contract does not allow anonymous callers.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerServiceRegistration AddOperation<TResult>(ServerOperation<TResult> operation, ServerCodec<TResult>? json, ServerCodec<TResult>? messagePack, HttpCacheMode httpCache, int maxAge, Func<object, ServerRequest, Task<TResult>> invoke)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(invoke);
        ArgumentOutOfRangeException.ThrowIfNegative(maxAge);
        if (httpCache != HttpCacheMode.None && (!operation.IsQuery || operation.IsStream || typeof(TResult) == typeof(ServerVoid)))
        {
            throw new InvalidOperationException($"'{operation.Id}' in {Contract.Name} can't set HttpCache: only a query that returns Task<T> can be cached.");
        }

        if (httpCache == HttpCacheMode.Public && !AllowsAnonymous)
        {
            // NWUI212 reports this at build time when the options are a lambda the generator can read.
            throw new InvalidOperationException(
                $"NWUI212: '{operation.Id}' in {Contract.Name} sets HttpCache = HttpCacheMode.Public, but the contract requires signed-in callers: a shared cache would serve one user's response to others. Use HttpCacheMode.Private, or options.AllowAnonymous() if the data is the same for everyone.");
        }

        var cacheControl = ServerHttpCache.CacheControl(httpCache, maxAge);
        if (typeof(TResult) == typeof(ServerVoid))
        {
            // Answered with 204 and no body: no codecs.
            endpoints[operation] = new ServerEndpoint<TResult>(this, operation, null, null, invoke);
            return this;
        }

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

        endpoints[operation] = new ServerEndpoint<TResult>(this, operation, json, messagePack, invoke) { CacheControl = cacheControl };
        return this;
    }

    /// <summary>
    /// Records <paramref name="operation"/>, a streaming query: the codecs of its items and how its HTTP endpoint calls the
    /// guard. The endpoint writes each item as a frame and sends it as it comes. Called by the code the generator writes for
    /// <c>AddServerService</c> and <see cref="ServerFunctionHost"/>; with <see cref="ServerServiceOptions.UseJson(JsonSerializerContext)"/>
    /// the context replaces <paramref name="json"/>.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="json">The generated JSON codec of an item, or <c>null</c> when a JSON context replaces it.</param>
    /// <param name="messagePack">The generated MessagePack codec of an item, or <c>null</c> when the item is not supported by generated codecs.</param>
    /// <param name="invoke">Reads the arguments from the request and calls the guard (the first argument) without authorizing again.</param>
    /// <exception cref="InvalidOperationException">There is no JSON codec, or the JSON context does not declare the item type.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerServiceRegistration AddStreamOperation<TItem>(
        ServerOperation<IAsyncEnumerable<TItem>> operation,
        ServerCodec<TItem>? json,
        ServerCodec<TItem>? messagePack,
        Func<object, ServerRequest, Task<IAsyncEnumerable<TItem>>> invoke)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(invoke);
        json = jsonContext is null ? json : ServerCodec.Json<TItem>(jsonContext);
        if (json is null)
        {
            throw new InvalidOperationException(
                $"{Contract.Name} needs a JSON context for '{operation.Id}': its item type is not supported by generated codecs. Call options.UseJson(context).");
        }

        if (Format == ServerFormat.MessagePack && messagePack is null)
        {
            throw new InvalidOperationException($"The items of '{operation.Id}' in {Contract.Name} are not supported by generated MessagePack codecs.");
        }

        endpoints[operation] = new ServerStreamEndpoint<TItem>(this, operation, json, messagePack, invoke);
        return this;
    }

    /// <summary>
    /// The items of <paramref name="source"/>, a streaming query's result, read with <paramref name="call"/>'s cancellation
    /// token; an exception other than a <see cref="ServerFunctionException"/> or the caller's cancellation is logged and
    /// replaced by <see cref="ServerFunctionError.Failed"/>, as for other operations. Used by the generated guard.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public async IAsyncEnumerable<TItem> GuardStream<TItem>(ServerCallContext call, IAsyncEnumerable<TItem> source)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(source);
        var cancellationToken = call.CancellationToken;
        var items = source.GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                // yield cannot be inside a try with a catch, so only the move is guarded.
                try
                {
                    if (!await items.MoveNextAsync().ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (Exception e) when (Hides(e, cancellationToken))
                {
                    throw Fail(call, e);
                }

                yield return items.Current;
            }
        }
        finally
        {
            await items.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The codec of <paramref name="operation"/>'s transfer state, in <see cref="Format"/>. Used by the generated guard.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerCodec<TResult>? TransferCodec<TResult>(ServerOperation<TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!endpoints.TryGetValue(operation, out var found))
        {
            return null;
        }

        // A streaming query has no transfer state: its endpoint is not a ServerEndpoint<TResult>.
        return found is not ServerEndpoint<TResult> endpoint ? null : Format == ServerFormat.MessagePack ? endpoint.MessagePack : endpoint.Json;
    }

    /// <summary>Starts an in-process call of <paramref name="operation"/>. Used by the generated guard.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerCallContext Begin(ServerCallOrigin origin, ServerOperation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(operation);
        return new ServerCallContext(origin, operation, cancellationToken, isHttp: false);
    }

    /// <summary>
    /// Checks that the caller may make <paramref name="call"/>. Called by the generated guard before it validates the
    /// arguments or calls the implementation.
    /// </summary>
    /// <exception cref="ServerFunctionException"><see cref="ServerFunctionError.Unauthenticated"/> or <see cref="ServerFunctionError.Forbidden"/>.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask AuthorizeAsync(ServerCallContext call)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (AllowsAnonymous)
        {
            return default;
        }

        if (authorize is not null)
        {
            bool allowed;
            try
            {
                allowed = authorize(call);
            }
            catch (Exception e) when (Hides(e, call.CancellationToken))
            {
                throw Fail(call, e);
            }

            if (!allowed)
            {
                throw Denied(call);
            }

            return default;
        }

        var check = registry.Host.AuthorizeAsync(call, Policy);
        if (!check.IsCompletedSuccessfully)
        {
            return AwaitAuthorization(check, call);
        }

        if (!check.Result)
        {
            throw Denied(call);
        }

        return default;
    }

    /// <summary>Runs the server filters around <paramref name="body"/>, the call of the implementation. Used by the generated guard.</summary>
    /// <exception cref="InvalidOperationException">No filter called <c>next</c> or set <see cref="ServerCallContext.Result"/>.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public async Task<TResult> FilterAsync<TResult>(ServerCallContext call, Func<Task<TResult>> body)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(body);
        if (Pipeline is not { } pipeline)
        {
            return await body().ConfigureAwait(false);
        }

        call.Body = new ServerCallBody<TResult>(body);
        await pipeline(call).ConfigureAwait(false);
        if (!call.HasResult)
        {
            throw new InvalidOperationException($"No server filter of '{call.Operation.Id}' called next or set the result.");
        }

        return (TResult)call.Result!;
    }

    /// <summary>Whether the guard replaces <paramref name="exception"/> with <see cref="ServerFunctionError.Failed"/>: anything but a <see cref="ServerFunctionException"/> or the caller's cancellation.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool Hides(Exception exception, CancellationToken cancellationToken) =>
        exception is not ServerFunctionException && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested);

    /// <summary>Logs <paramref name="exception"/> and returns the <see cref="ServerFunctionError.Failed"/> error the caller sees instead.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerFunctionException Fail(ServerCallContext call, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(call);
        registry.Host.LogFailure(call.Origin, call.Operation, exception);
        return new ServerFunctionException(ServerFunctionError.Failed, ServerHttp.FailedMessage);
    }

    internal ServerFunctionRegistry Registry => registry;

    internal bool HasAuthorizeCallback => authorize is not null;

    private static ServerFunctionDelegate Wrap(IServerFunctionFilter filter, ServerFunctionDelegate next) => context => filter.InvokeAsync(context, next);

    private static ServerFunctionException Denied(ServerCallContext call) => call.User.Identity?.IsAuthenticated == true
        ? new ServerFunctionException(ServerFunctionError.Forbidden, "Access denied.")
        : new ServerFunctionException(ServerFunctionError.Unauthenticated, "Sign in to continue.");

    private static async ValueTask AwaitAuthorization(ValueTask<bool> check, ServerCallContext call)
    {
        if (!await check.ConfigureAwait(false))
        {
            throw Denied(call);
        }
    }
}
