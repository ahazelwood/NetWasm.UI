using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.Browser;

namespace NetWasm.UI.ServerFunctions;

/// <summary>Registers Server Functions proxies in a browser app.</summary>
public static class ServerClientExtensions
{
    /// <summary>
    /// Registers <typeparamref name="T"/>, an <see cref="IServerContract"/> interface, as an app singleton that calls the
    /// server over HTTP with JSON. The NwUi.ServerFunctions source generator rewrites each call at compile time into a typed
    /// proxy and the codecs of its results; there is no reflection.
    /// </summary>
    /// <remarks>
    /// Requests go to the operation's route under <see cref="NetWasmAppServices.BaseUri"/>. In the browser they are sent
    /// with the browser's fetch (NetWasm.Browser's <c>Fetch.Default</c>), so the app has no <see cref="HttpClient"/>; on .NET with an
    /// <see cref="HttpClient"/> registered in the app services, if any (its <see cref="HttpClient.BaseAddress"/>, when set,
    /// replaces the base URI), or else one the app creates on first use and disposes when it stops. An
    /// <see cref="IFetchClient"/> registered in the app services, or an <see cref="HttpClient"/> passed to
    /// <see cref="UseServerHttpClient"/>, replaces either.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static NetWasmAppServices AddServerClient<T>(this NetWasmAppServices services)
        where T : class, IServerContract => throw NotRewritten();

    /// <summary>
    /// Sends the app's server function calls with <paramref name="http"/> instead of the browser's fetch, for apps that
    /// need its message handlers. Its <see cref="HttpClient.BaseAddress"/>, when set, replaces
    /// <see cref="NetWasmAppServices.BaseUri"/>. This puts <see cref="HttpClient"/> in the Wasm, which fetch keeps out
    /// (around 200 KB); a filter (<see cref="ServerClientOptions.AddFilter"/>) can add headers or retry without it.
    /// </summary>
    /// <param name="services">The app services.</param>
    /// <param name="http">The HTTP client; the caller owns it.</param>
    public static NetWasmAppServices UseServerHttpClient(this NetWasmAppServices services, HttpClient http)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (http is null)
        {
            throw new ArgumentNullException(nameof(http));
        }

        return services.Add(new ServerTransport(new HttpClientFetch(http), http.BaseAddress?.AbsoluteUri));
    }

    /// <summary>
    /// Registers <typeparamref name="T"/>, an <see cref="IServerContract"/> interface, as an app singleton that calls the
    /// server over HTTP in the format <paramref name="configure"/> chooses:
    /// <c>AddServerClient&lt;IWeatherApi&gt;(o =&gt; o.UseMessagePack())</c>.
    /// </summary>
    /// <remarks>
    /// The generator reads <paramref name="configure"/> at compile time to write only the codecs of the chosen format, so it
    /// must be a lambda that calls <see cref="ServerClientOptions.UseJson()"/>,
    /// <see cref="ServerClientOptions.UseJson(JsonSerializerContext)"/> or <see cref="ServerClientOptions.UseMessagePack"/>
    /// on its parameter, if any, unconditionally, and does not pass the parameter to other methods (error NWUI208
    /// otherwise). Filters (<see cref="ServerClientOptions.AddFilter"/>, <see cref="ServerClientOptions.UseRetries"/>) are
    /// read at run time and may come from anywhere.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static NetWasmAppServices AddServerClient<T>(this NetWasmAppServices services, Action<ServerClientOptions> configure)
        where T : class, IServerContract => throw NotRewritten();

    private static InvalidOperationException NotRewritten() => new(
        "AddServerClient<T>() is rewritten at compile time by the NwUi.ServerFunctions source generator, which did not run for this call. " +
        "Reference the NwUi.ServerFunctions package and include NetWasm.UI.Generated in InterceptorsNamespaces.");
}

/// <summary>How a browser app talks to a server contract: chosen in <c>AddServerClient&lt;T&gt;(o =&gt; …)</c>.</summary>
public sealed class ServerClientOptions
{
    private bool set;
    private IServerClientFilter[] filters = { };
    private int retryIndex = -1;

    internal ServerClientOptions()
    {
    }

    /// <summary>The wire format; <see cref="ServerFormat.Json"/> unless <see cref="UseMessagePack"/> is called.</summary>
    public ServerFormat Format { get; private set; }

    /// <summary>The JSON context of <see cref="UseJson(JsonSerializerContext)"/>, or <c>null</c> for generated JSON codecs.</summary>
    public JsonSerializerContext? JsonContext { get; private set; }

    /// <summary>
    /// The client filters of the contract, in the order they run: the retry filter (<see cref="ServerRetryFilter.Default"/>
    /// when the contract has a query or an idempotent command that may be retried, unless <see cref="UseRetries"/>
    /// changes it) and then those of <see cref="AddFilter"/>.
    /// </summary>
    public IReadOnlyList<IServerClientFilter> Filters => filters;

    /// <summary>JSON, with codecs the source generator writes for the results (the default).</summary>
    public ServerClientOptions UseJson() => Set(ServerFormat.Json, null);

    /// <summary>
    /// JSON, serialized with <paramref name="context"/>, which must declare (<c>[JsonSerializable]</c>) every result type.
    /// For results the generated codecs do not support, such as polymorphic types or custom converters; the server must
    /// write the same JSON (<c>options.UseJson(context)</c> there too).
    /// </summary>
    /// <param name="context">The source-generated JSON context.</param>
    public ServerClientOptions UseJson(JsonSerializerContext context) =>
        Set(ServerFormat.Json, context ?? throw new ArgumentNullException(nameof(context)));

    /// <summary>
    /// MessagePack, with codecs the source generator writes for the results: smaller responses and faster reads than JSON.
    /// The server answers in MessagePack when asked; server-rendered transfer state uses the server's own format.
    /// </summary>
    public ServerClientOptions UseMessagePack() => Set(ServerFormat.MessagePack, null);

    /// <summary>
    /// Adds <paramref name="filter"/>, which runs around every call of the contract, inside the filters added before it
    /// (and the retry filter), so it sees each try: <c>o.AddFilter(new AuthHeaderFilter())</c>.
    /// </summary>
    /// <param name="filter">The filter; one instance serves every call, concurrently on a server.</param>
    public ServerClientOptions AddFilter(IServerClientFilter filter)
    {
        if (filter is null)
        {
            throw new ArgumentNullException(nameof(filter));
        }

        var grown = new IServerClientFilter[filters.Length + 1];
        filters.CopyTo(grown, 0);
        grown[filters.Length] = filter;
        filters = grown;
        return this;
    }

    /// <summary>
    /// Replaces the retry filter, which runs first: <c>o.UseRetries(new ServerRetryFilter { MaxRetries = 4 })</c>, or
    /// <c>o.UseRetries(null)</c> for no retries (then a filter of <see cref="AddFilter"/> can retry its own way).
    /// </summary>
    /// <param name="retries">The retry filter, or <c>null</c> for none.</param>
    public ServerClientOptions UseRetries(ServerRetryFilter? retries)
    {
        if (retryIndex < 0)
        {
            if (retries is not null)
            {
                var grown = new IServerClientFilter[filters.Length + 1];
                grown[0] = retries;
                filters.CopyTo(grown, 1);
                filters = grown;
                retryIndex = 0;
            }
        }
        else if (retries is not null)
        {
            filters[retryIndex] = retries;
        }
        else
        {
            var shrunk = new IServerClientFilter[filters.Length - 1];
            Array.Copy(filters, 1, shrunk, 0, shrunk.Length);
            filters = shrunk;
            retryIndex = -1;
        }

        return this;
    }

    /// <summary>
    /// Runs <paramref name="configure"/> and checks it chose what the generator read at compile time. Called by the code
    /// the generator writes for <see cref="ServerClientExtensions.AddServerClient{T}(NetWasmAppServices, Action{ServerClientOptions})"/>,
    /// which passes <see cref="ServerRetryFilter.Default"/> as <paramref name="retries"/> only for a contract with
    /// something to retry, so the filter is not in the Wasm of apps that never retry.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ServerClientOptions Create(Action<ServerClientOptions>? configure, ServerFormat format, bool jsonContext, ServerRetryFilter? retries)
    {
        var options = new ServerClientOptions();
        if (retries is not null)
        {
            options.filters = new IServerClientFilter[] { retries };
            options.retryIndex = 0;
        }

        configure?.Invoke(options);
        if (options.Format != format || (options.JsonContext is not null) != jsonContext)
        {
            throw new InvalidOperationException(
                "The options of AddServerClient chose a different format at run time than the source generator read at compile time. " +
                "Call UseJson(), UseJson(context) or UseMessagePack() unconditionally in the lambda.");
        }

        return options;
    }

    private ServerClientOptions Set(ServerFormat format, JsonSerializerContext? context)
    {
        if (set)
        {
            throw new InvalidOperationException("The format is already set: call one of UseJson() and UseMessagePack().");
        }

        set = true;
        Format = format;
        JsonContext = context;
        return this;
    }
}

/// <summary>
/// Sends server function calls over HTTP and maps the responses: the transport of the generated proxies. The app has one
/// <see cref="IFetchClient"/> (the browser's fetch in the browser, an <see cref="HttpClient"/> on .NET); each contract
/// registered with <see cref="ServerClientExtensions.AddServerClient{T}(NetWasmAppServices)"/> gets a client with its own filters around it.
/// </summary>
public sealed class ServerClient : IDisposable
{
    private static readonly IServerClientFilter[] NoFilters = { };

    private readonly IFetchClient fetch;
    private readonly IDisposable? owned;
    private readonly IServerClientFilter[] filters;

    // The filters as one delegate, or null when there are none.
    private readonly ServerClientDelegate? pipeline;

    /// <summary>
    /// Creates a client that sends requests with <paramref name="fetch"/> (in the browser, NetWasm.Browser's
    /// <c>Fetch.Default</c>) under <paramref name="baseUri"/>, with the default retries (<see cref="ServerRetryFilter.Default"/>).
    /// </summary>
    /// <param name="fetch">The fetch client.</param>
    /// <param name="baseUri">The URL the routes are relative to; a trailing slash is added when missing.</param>
    public ServerClient(IFetchClient fetch, string baseUri)
        : this(fetch, baseUri, new IServerClientFilter[] { ServerRetryFilter.Default })
    {
    }

    /// <summary>
    /// Creates a client that sends requests with <paramref name="fetch"/> under <paramref name="baseUri"/>, through
    /// <paramref name="filters"/> (in order; none for no retries).
    /// </summary>
    /// <param name="fetch">The fetch client.</param>
    /// <param name="baseUri">The URL the routes are relative to; a trailing slash is added when missing.</param>
    /// <param name="filters">The filters every call runs through.</param>
    public ServerClient(IFetchClient fetch, string baseUri, IReadOnlyList<IServerClientFilter> filters)
        : this(fetch ?? throw new ArgumentNullException(nameof(fetch)), Slash(baseUri ?? throw new ArgumentNullException(nameof(baseUri))), null, Copy(filters))
    {
    }

    /// <summary>
    /// Creates a client that sends requests with <paramref name="http"/>, which the caller owns, under <paramref name="baseUri"/>,
    /// with the default retries (<see cref="ServerRetryFilter.Default"/>).
    /// </summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="baseUri">The absolute URL the routes are relative to; a trailing slash is added when missing.</param>
    public ServerClient(HttpClient http, string baseUri)
        : this(http, baseUri, new IServerClientFilter[] { ServerRetryFilter.Default })
    {
    }

    /// <summary>
    /// Creates a client that sends requests with <paramref name="http"/>, which the caller owns, under <paramref name="baseUri"/>,
    /// through <paramref name="filters"/> (in order; none for no retries).
    /// </summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="baseUri">The absolute URL the routes are relative to; a trailing slash is added when missing.</param>
    /// <param name="filters">The filters every call runs through.</param>
    public ServerClient(HttpClient http, string baseUri, IReadOnlyList<IServerClientFilter> filters)
        : this(new HttpClientFetch(http ?? throw new ArgumentNullException(nameof(http))), Slash(baseUri ?? throw new ArgumentNullException(nameof(baseUri))), null, Copy(filters))
    {
    }

    private ServerClient(IFetchClient fetch, string baseUri, IDisposable? owned, IServerClientFilter[] filters)
    {
        this.fetch = fetch;
        this.owned = owned;
        BaseUri = baseUri;
        this.filters = filters;
        if (filters.Length == 0)
        {
            return;
        }

        ServerClientDelegate next = SendToServerAsync;
        for (var i = filters.Length - 1; i >= 0; i--)
        {
            var filter = filters[i];
            var inner = next;
            next = context => filter.SendAsync(context, inner);
        }

        pipeline = next;
    }

    /// <summary>The absolute URL the routes are relative to, with a trailing slash.</summary>
    public string BaseUri { get; }

    /// <summary>The filters every call runs through, in order.</summary>
    public IReadOnlyList<IServerClientFilter> Filters => filters;

    /// <summary>
    /// Registers the generated proxy of <typeparamref name="T"/>, created by <paramref name="create"/> with the app's
    /// <see cref="ServerClient"/>. Called by the code the generator writes for <see cref="ServerClientExtensions.AddServerClient{T}(NetWasmAppServices)"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWasmAppServices Register<T>(NetWasmAppServices services, Func<ServerClient, T> create) =>
        Register(services, create, new IServerClientFilter[] { ServerRetryFilter.Default }, null);

    /// <summary>
    /// Registers the generated proxy of <typeparamref name="T"/>, created by <paramref name="create"/> with a client that
    /// runs <paramref name="filters"/> (the generator passes those of <see cref="ServerClientOptions.Filters"/>, or the
    /// default retries when the contract has something to retry), inside the one <paramref name="filter"/> returns in the
    /// app scope on first use (the generator passes one that refetches invalidated queries when the app uses NwUi.Data).
    /// Called by the code the generator writes for <see cref="ServerClientExtensions.AddServerClient{T}(NetWasmAppServices)"/> and
    /// <see cref="ServerClientExtensions.AddServerClient{T}(NetWasmAppServices, Action{ServerClientOptions})"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWasmAppServices Register<T>(NetWasmAppServices services, Func<ServerClient, T> create, IReadOnlyList<IServerClientFilter> filters, Func<IServerClientFilter?>? filter)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (create is null)
        {
            throw new ArgumentNullException(nameof(create));
        }

        var list = filters as IServerClientFilter[] ?? Copy(filters);

        // Every contract registers the same lazy client, which owns the HTTP client; the last registration wins.
        var baseUri = services.BaseUri;
        services.AddSingleton(() => FromApp(baseUri));
        return services.AddSingleton(() => create(Html.Inject<ServerClient>().With(list, filter?.Invoke())));
    }

    /// <summary>
    /// Calls <paramref name="operation"/>, a query, at <paramref name="path"/> (its route with the arguments filled in,
    /// relative to <see cref="BaseUri"/>) and reads the result with <paramref name="codec"/>. Called by generated proxies, not for direct use.
    /// </summary>
    /// <exception cref="ServerFunctionException">The call failed; <see cref="ServerFunctionException.Error"/> says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Task<TResult> GetAsync<TResult>(ServerOperation<TResult> operation, ServerCodec<TResult> codec, string path, CancellationToken cancellationToken)
    {
        if (codec is null)
        {
            throw new ArgumentNullException(nameof(codec));
        }

        return SendAsync<ServerVoid, TResult>(operation, codec, path, null, default, null, cancellationToken);
    }

    /// <summary>
    /// Calls <paramref name="operation"/> at <paramref name="path"/> with its <see cref="ServerOperation.Method"/>, sending
    /// <paramref name="arguments"/> as the body with <paramref name="argumentsCodec"/> (when the operation has one) and
    /// reading the result with <paramref name="codec"/>, which also sets the format of the request and its errors (for
    /// <see cref="ServerVoid"/>, answered with 204, <see cref="JsonVoidCodec"/> or <see cref="MessagePackVoidCodec"/>).
    /// <paramref name="idempotencyKey"/> (from <see cref="NewIdempotencyKey"/> for an idempotent command, otherwise
    /// <c>null</c>) is sent with every try. The call runs through the client's <see cref="Filters"/>. Called by generated proxies, not for direct use.
    /// </summary>
    /// <exception cref="ServerFunctionException">The call failed; <see cref="ServerFunctionException.Error"/> says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Task<TResult> SendAsync<TArguments, TResult>(
        ServerOperation<TResult> operation,
        ServerCodec<TResult> codec,
        string path,
        ServerCodec<TArguments>? argumentsCodec,
        TArguments arguments,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (operation is null)
        {
            throw new ArgumentNullException(nameof(operation));
        }

        if (codec is null)
        {
            throw new ArgumentNullException(nameof(codec));
        }

        if (path is null)
        {
            throw new ArgumentNullException(nameof(path));
        }

        // The arguments are serialized once, before the first try; the rest of the call is not generic, so it is in the
        // Wasm once rather than once per result type.
        var context = new ServerRequestContext(
            operation,
            codec,
            path,
            argumentsCodec?.Serialize(arguments),
            argumentsCodec?.MediaType,
            operation.ResultNullable,
            idempotencyKey,
            cancellationToken);
        return ResultAsync<TResult>(context);
    }

    /// <summary>
    /// Calls <paramref name="operation"/>, a streaming query, at <paramref name="path"/> and reads its items with
    /// <paramref name="codec"/> as they arrive. The call runs through the client's <see cref="Filters"/> until the first
    /// item has arrived (<c>next</c> returns with <see cref="ServerRequestContext.HasResult"/> set), so a retry filter tries
    /// again only before that; the items are then read outside the filters. Stopping the enumeration (or canceling <paramref name="cancellationToken"/>)
    /// aborts the request.
    /// Called by generated proxies, not for direct use.
    /// </summary>
    /// <exception cref="ServerFunctionException">The call failed, before or during the stream; <see cref="ServerFunctionException.Error"/> says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public async IAsyncEnumerable<TItem> StreamAsync<TItem>(
        ServerOperation<IAsyncEnumerable<TItem>> operation,
        ServerCodec<TItem> codec,
        string path,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (operation is null)
        {
            throw new ArgumentNullException(nameof(operation));
        }

        if (codec is null)
        {
            throw new ArgumentNullException(nameof(codec));
        }

        if (path is null)
        {
            throw new ArgumentNullException(nameof(path));
        }

        using var reader = new ServerStreamReader<TItem>(operation, codec);
        var context = new ServerRequestContext(operation, codec, path, null, null, operation.ResultNullable, null, cancellationToken);

        // The filters around a terminal for this call's reader. Built per call, so the client has no stream state.
        ServerClientDelegate next = context => SendStreamAsync(context, reader);
        for (var i = filters.Length - 1; i >= 0; i--)
        {
            var filter = filters[i];
            var inner = next;
            next = context => filter.SendAsync(context, inner);
        }

        await next(context).ConfigureAwait(false);
        await foreach (var item in context.ResultAs<IAsyncEnumerable<TItem>>().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }


    /// <summary>
    /// A new idempotency key: 32 lower-case hex digits of a random GUID. Generated proxies of idempotent commands call it
    /// once per call and pass it to <see cref="SendAsync"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string NewIdempotencyKey()
    {
        // Written by hand: Guid's formatting would add to the Wasm.
        Span<byte> bytes = stackalloc byte[16];
        Guid.NewGuid().TryWriteBytes(bytes);
        Span<char> chars = stackalloc char[32];
        for (var i = 0; i < 16; i++)
        {
            chars[2 * i] = Hex(bytes[i] >> 4);
            chars[2 * i + 1] = Hex(bytes[i] & 0xF);
        }

        return new string(chars);

        static char Hex(int n) => (char)(n < 10 ? '0' + n : 'a' + n - 10);
    }

    /// <summary>Disposes the HTTP client if this client created it.</summary>
    public void Dispose() => owned?.Dispose();

    // A client with the same transport and other filters: `filters`, inside `outer` when there is one.
    internal ServerClient With(IServerClientFilter[] filters, IServerClientFilter? outer)
    {
        if (outer is not null)
        {
            var all = new IServerClientFilter[filters.Length + 1];
            all[0] = outer;
            filters.CopyTo(all, 1);
            filters = all;
        }

        return Same(filters, this.filters) ? this : new ServerClient(fetch, BaseUri, null, filters);
    }

    private static bool Same(IServerClientFilter[] a, IServerClientFilter[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<TResult> ResultAsync<TResult>(ServerRequestContext context)
    {
        if (pipeline is null)
        {
            await SendToServerAsync(context).ConfigureAwait(false);
        }
        else
        {
            await pipeline(context).ConfigureAwait(false);
        }

        return context.ResultAs<TResult>();
    }

    // One try: the request is built again each time, since a sent request cannot be reused.
    private async Task SendToServerAsync(ServerRequestContext context)
    {
        var operation = context.Operation;
        var codec = context.Codec;
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        using var response = await FetchAsync(context, codec.MediaType).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        Check(operation, status, response);
        byte[] body;
        try
        {
            body = await response.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"'{operation.Id}' timed out.");
        }
        catch (FetchException)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"The server could not be reached for '{operation.Id}'.");
        }

        if (status is < 200 or > 299)
        {
            // Only the client's own format is read, so the other format's reader trims away.
            var message = codec.ReadMessage(body, out var error);
            throw Failure(operation, status, message, error, response);
        }

        if (codec.IsVoid)
        {
            context.Result = null;
            return;
        }

        if (!IsFormat(MediaType(response), codec.Format))
        {
            throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is not {codec.Format}.", status);
        }

        object? result;
        try
        {
            result = codec.DeserializeObject(body);
        }
        catch (FormatException)
        {
            throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is malformed.", status);
        }

        if (result is null && !context.ResultNullable)
        {
            throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is empty.", status);
        }

        context.Result = result;
    }

    // One try of a streaming query. The same request as SendToServerAsync, but the response is read as it arrives and handed
    // to the stream's reader, which owns it from then on. Only StreamAsync references it, so it is not in the Wasm of an app
    // without streams, and the shared send path has no stream code.
    private async Task SendStreamAsync(ServerRequestContext context, ServerStreamReader stream)
    {
        var operation = context.Operation;
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        var response = await FetchAsync(context, stream.MediaType).ConfigureAwait(false);
        try
        {
            var status = (int)response.StatusCode;
            Check(operation, status, response);
            if (status is < 200 or > 299)
            {
                // A failure before the first item is a normal error response.
                byte[] body;
                try
                {
                    body = await response.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (FetchException)
                {
                    throw new ServerFunctionException(ServerFunctionError.Unavailable, $"The server could not be reached for '{operation.Id}'.");
                }

                var message = context.Codec.ReadMessage(body, out var error);
                throw Failure(operation, status, message, error, response);
            }
        }
        catch
        {
            response.Dispose();
            throw;
        }

        // The reader disposes the response when the stream ends or fails.
        await stream.StartAsync(context, response).ConfigureAwait(false);
    }

    // Sends the request of one try and returns the response once its headers have arrived; the body is read after.
    private async Task<FetchResponse> FetchAsync(ServerRequestContext context, string accept)
    {
        var operation = context.Operation;
        var cancellationToken = context.CancellationToken;
        var request = new FetchRequest(Method(operation.Method), BaseUri + context.Path);
        var headers = request.Headers;
        headers.Set("Accept", accept);
        headers.Set(ServerOperation.SignatureHeader, operation.Signature);
        if (context.IdempotencyKey is { } key)
        {
            headers.Set(ServerOperation.IdempotencyKeyHeader, key);
        }

        if (context.Headers is { } extra)
        {
            for (var i = 0; i < extra.Count; i++)
            {
                headers.Set(extra[i].Key, extra[i].Value);
            }
        }

        if (context.Body is { } bytes)
        {
            request.Content = FetchContent.Bytes(bytes, context.BodyType ?? "application/octet-stream");
        }

        try
        {
            return await fetch.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"'{operation.Id}' timed out.");
        }
        catch (FetchException)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"The server could not be reached for '{operation.Id}'.");
        }
    }

    // Throws unless a server function endpoint of the same version answered: not a proxy, the auth middleware or another route.
    private static void Check(ServerOperation operation, int status, FetchResponse response)
    {
        var signature = Header(response, ServerOperation.SignatureHeader);
        if (signature is null)
        {
            throw status switch
            {
                404 => new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The server has no operation '{operation.Id}'.", status),
                401 => new ServerFunctionException(ServerFunctionError.Unauthenticated, "Sign in to continue.", status),
                403 => new ServerFunctionException(ServerFunctionError.Forbidden, "Access denied.", status),
                502 or 503 or 504 => new ServerFunctionException(ServerFunctionError.Unavailable, $"The server is unavailable ({status}).", status) { RetryAfter = RetryAfter(response) },
                >= 500 => new ServerFunctionException(ServerFunctionError.Unavailable, $"The server is unavailable ({status}).", status),
                _ => new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is not a server function result ({status}).", status),
            };
        }

        if (!string.Equals(signature, operation.Signature, StringComparison.Ordinal))
        {
            throw new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The server has a different version of '{operation.Id}'. Reload the page.", status);
        }
    }

    // Runs in the app scope, on first use: the transport of UseServerHttpClient or a registered IFetchClient, otherwise the
    // browser's fetch (on .NET, a registered HttpClient or one the app owns).
    private static ServerClient FromApp(string baseUri)
    {
        if (Html.TryInject<ServerTransport>(out var transport) && transport is not null)
        {
            return new ServerClient(transport.Fetch, Slash(transport.BaseUri ?? baseUri), null, NoFilters);
        }

        if (Html.TryInject<IFetchClient>(out var fetch) && fetch is not null)
        {
            return new ServerClient(fetch, Slash(baseUri), null, NoFilters);
        }

#if NETWASM
        return new ServerClient(Fetch.Default, Slash(baseUri), null, NoFilters);
#else
        if (Html.TryInject<HttpClient>(out var http) && http is not null)
        {
            return new ServerClient(new HttpClientFetch(http), Slash(http.BaseAddress?.AbsoluteUri ?? baseUri), null, NoFilters);
        }

        var owned = new HttpClient();
        return new ServerClient(new HttpClientFetch(owned), Slash(baseUri), owned, NoFilters);
#endif
    }

    private static string Slash(string baseUri) =>
        baseUri.Length > 0 && baseUri[baseUri.Length - 1] == '/' ? baseUri : baseUri + "/";

    private static IServerClientFilter[] Copy(IReadOnlyList<IServerClientFilter> filters)
    {
        if (filters is null)
        {
            throw new ArgumentNullException(nameof(filters));
        }

        var copy = new IServerClientFilter[filters.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = filters[i] ?? throw new ArgumentException("A filter is null.", nameof(filters));
        }

        return copy;
    }

    private static string? Header(FetchResponse response, string name) =>
        response.Headers.TryGetValue(name, out var value) ? value : null;

    // The media type of the response's Content-Type, without parameters (";charset=utf-8").
    internal static string? MediaType(FetchResponse response)
    {
        if (Header(response, "Content-Type") is not { } value)
        {
            return null;
        }

        var end = value.IndexOf(';');
        return (end < 0 ? value : value.Substring(0, end)).Trim(' ', '\t');
    }

    // Retry-After in seconds; the HTTP-date form is ignored (parsing dates would add to the Wasm).
    private static TimeSpan? RetryAfter(FetchResponse response)
    {
        if (Header(response, "Retry-After") is not { Length: > 0 and <= 9 } value)
        {
            return null;
        }

        var seconds = 0;
        foreach (var c in value)
        {
            if (c is < '0' or > '9')
            {
                return null;
            }

            seconds = seconds * 10 + (c - '0');
        }

        return new TimeSpan(seconds * TimeSpan.TicksPerSecond);
    }

    private static ServerFunctionException Failure(ServerOperation operation, int status, string? message, string? error, FetchResponse response)
    {
        var kind = status switch
        {
            400 or 413 or 415 => ServerFunctionError.InvalidArgument,
            401 => ServerFunctionError.Unauthenticated,
            403 => ServerFunctionError.Forbidden,
            404 => ServerFunctionError.NotFound,
            409 when error == nameof(ServerFunctionError.Conflict) => ServerFunctionError.Conflict,
            409 when error == nameof(ServerFunctionError.InProgress) => ServerFunctionError.InProgress,
            409 => ServerFunctionError.ContractMismatch,
            502 or 503 or 504 => ServerFunctionError.Unavailable,
            >= 500 => ServerFunctionError.Failed,
            _ => ServerFunctionError.InvalidResponse,
        };
        message ??= $"'{operation.Id}' failed ({status.ToString(CultureInfo.InvariantCulture)}).";
        return kind switch
        {
            ServerFunctionError.Conflict => new ServerConflictException(message, status),
            ServerFunctionError.Unavailable or ServerFunctionError.InProgress => new ServerFunctionException(kind, message, status) { RetryAfter = RetryAfter(response) },
            _ => new ServerFunctionException(kind, message, status),
        };
    }

    private static string Method(ServerMethod method) => method switch
    {
        ServerMethod.Get => "GET",
        ServerMethod.Put => "PUT",
        ServerMethod.Patch => "PATCH",
        ServerMethod.Delete => "DELETE",
        _ => "POST",
    };

    // application/json or application/*+json; application/vnd.msgpack or application/x-msgpack. ASCII case-insensitive
    // (ToLowerInvariant pulls the Unicode tables into Wasm).
    internal static bool IsFormat(string? mediaType, ServerFormat format)
    {
        if (mediaType is null)
        {
            return false;
        }

        if (format == ServerFormat.MessagePack)
        {
            return EqualsAscii(mediaType, ServerMedia.MessagePack) || EqualsAscii(mediaType, "application/x-msgpack");
        }

        return EqualsAscii(mediaType, ServerMedia.Json)
            || (mediaType.Length > 17 && StartsWithAscii(mediaType, "application/") && EndsWithAscii(mediaType, "+json"));
    }

    internal static bool EqualsAscii(string value, string lower) => value.Length == lower.Length && StartsWithAscii(value, lower);

    private static bool StartsWithAscii(string value, string lower)
    {
        if (value.Length < lower.Length)
        {
            return false;
        }

        for (var i = 0; i < lower.Length; i++)
        {
            if ((value[i] is >= 'A' and <= 'Z' ? (char)(value[i] | 0x20) : value[i]) != lower[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool EndsWithAscii(string value, string lower) =>
        StartsWithAscii(value.Substring(value.Length - lower.Length), lower);
}
