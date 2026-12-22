using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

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
    /// Requests go to the operation's route under <see cref="NetWasmAppServices.BaseUri"/> with an
    /// <see cref="HttpClient"/> registered in the app services, if any (its <see cref="HttpClient.BaseAddress"/>, when set,
    /// replaces the base URI), or else one client the app creates on first use and disposes when it stops.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static NetWasmAppServices AddServerClient<T>(this NetWasmAppServices services)
        where T : class, IServerContract => throw NotRewritten();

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
    private IServerClientFilter[] filters = { ServerRetryFilter.Default };
    private int retryIndex;

    internal ServerClientOptions()
    {
    }

    /// <summary>The wire format; <see cref="ServerFormat.Json"/> unless <see cref="UseMessagePack"/> is called.</summary>
    public ServerFormat Format { get; private set; }

    /// <summary>The JSON context of <see cref="UseJson(JsonSerializerContext)"/>, or <c>null</c> for generated JSON codecs.</summary>
    public JsonSerializerContext? JsonContext { get; private set; }

    /// <summary>
    /// The client filters of the contract, in the order they run: the retry filter (<see cref="ServerRetryFilter.Default"/>
    /// unless <see cref="UseRetries"/> changes it) and then those of <see cref="AddFilter"/>.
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
    /// the generator writes for <see cref="ServerClientExtensions.AddServerClient{T}(NetWasmAppServices, Action{ServerClientOptions})"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ServerClientOptions Create(Action<ServerClientOptions>? configure, ServerFormat format, bool jsonContext)
    {
        var options = new ServerClientOptions();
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
/// <see cref="HttpClient"/>; each contract registered with <see cref="ServerClientExtensions.AddServerClient{T}"/> gets a
/// client with its own filters around it.
/// </summary>
public sealed class ServerClient : IDisposable
{
    private static readonly IServerClientFilter[] DefaultFilters = { ServerRetryFilter.Default };

    private readonly HttpClient http;
    private readonly bool ownsHttp;
    private readonly IServerClientFilter[] filters;

    // The filters as one delegate, or null when there are none.
    private readonly ServerClientDelegate? pipeline;

    /// <summary>
    /// Creates a client that sends requests with <paramref name="http"/>, which the caller owns, under <paramref name="baseUri"/>,
    /// with the default retries (<see cref="ServerRetryFilter.Default"/>).
    /// </summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="baseUri">The absolute URL the routes are relative to; a trailing slash is added when missing.</param>
    public ServerClient(HttpClient http, string baseUri)
        : this(http, baseUri, DefaultFilters)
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
        : this(http ?? throw new ArgumentNullException(nameof(http)), Slash(baseUri ?? throw new ArgumentNullException(nameof(baseUri))), owns: false, Copy(filters))
    {
    }

    private ServerClient(HttpClient http, string baseUri, bool owns, IServerClientFilter[] filters)
    {
        this.http = http;
        ownsHttp = owns;
        BaseUri = baseUri;
        this.filters = filters;
        if (filters.Length == 0)
        {
            return;
        }

        ServerClientDelegate next = static context => context.SendToServerAsync();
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
    /// <see cref="ServerClient"/>. Called by the code the generator writes for <see cref="ServerClientExtensions.AddServerClient{T}"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWasmAppServices Register<T>(NetWasmAppServices services, Func<ServerClient, T> create) =>
        Register(services, create, null, null);

    /// <summary>
    /// Registers the generated proxy of <typeparamref name="T"/>, created by <paramref name="create"/> with a client that
    /// runs the filters of <paramref name="options"/> (the default retries without them), inside the one
    /// <paramref name="filter"/> returns in the app scope on first use (the generator passes one that refetches
    /// invalidated queries when the app uses NwUi.Data). Called by the code the generator writes for
    /// <see cref="ServerClientExtensions.AddServerClient{T}"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWasmAppServices Register<T>(NetWasmAppServices services, Func<ServerClient, T> create, ServerClientOptions? options, Func<IServerClientFilter?>? filter)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (create is null)
        {
            throw new ArgumentNullException(nameof(create));
        }

        // Every contract registers the same lazy client, which owns the HTTP client; the last registration wins.
        var baseUri = services.BaseUri;
        services.AddSingleton(() => FromApp(baseUri));
        var filters = options?.Filters as IServerClientFilter[] ?? DefaultFilters;
        return services.AddSingleton(() => create(Html.Inject<ServerClient>().With(filters, filter?.Invoke())));
    }

    /// <summary>
    /// Calls <paramref name="operation"/>, a query, at <paramref name="path"/> (its route with the arguments filled in,
    /// relative to <see cref="BaseUri"/>) and reads the result with <paramref name="codec"/>. Called by generated proxies.
    /// </summary>
    /// <exception cref="ServerFunctionException">The call failed; <see cref="ServerFunctionException.Error"/> says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task<TResult> GetAsync<TResult>(ServerOperation<TResult> operation, ServerCodec<TResult> codec, string path, CancellationToken cancellationToken)
    {
        if (codec is null)
        {
            throw new ArgumentNullException(nameof(codec));
        }

        return SendAsync<ServerVoid, TResult>(operation, codec, path, null, default, cancellationToken);
    }

    /// <summary>
    /// Calls <paramref name="operation"/> at <paramref name="path"/> with its <see cref="ServerOperation.Method"/>, sending
    /// <paramref name="arguments"/> as the body with <paramref name="argumentsCodec"/> (when the operation has one) and
    /// reading the result with <paramref name="codec"/>, which also sets the format of the request and its errors (for
    /// <see cref="ServerVoid"/>, answered with 204, <see cref="JsonVoidCodec"/> or <see cref="MessagePackVoidCodec"/>).
    /// The call runs through the client's <see cref="Filters"/>. Called by generated proxies.
    /// </summary>
    /// <exception cref="ServerFunctionException">The call failed; <see cref="ServerFunctionException.Error"/> says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task<TResult> SendAsync<TArguments, TResult>(
        ServerOperation<TResult> operation,
        ServerCodec<TResult> codec,
        string path,
        ServerCodec<TArguments>? argumentsCodec,
        TArguments arguments,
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

        // One key per call, the same for every retry, so the server runs an idempotent command once.
        var key = !operation.IsQuery && operation.Idempotent ? NewKey() : null;
        if (pipeline is not null)
        {
            return FilteredAsync(operation, codec, path, argumentsCodec, arguments, key, cancellationToken);
        }

        return SendCoreAsync(operation, codec, path, argumentsCodec, arguments, key, null, cancellationToken);
    }

    // 32 lower-case hex digits of a random GUID, written by hand: Guid's formatting would add to the Wasm.
    private static string NewKey()
    {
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

    /// <summary>Disposes the <see cref="HttpClient"/> if this client created it.</summary>
    public void Dispose()
    {
        if (ownsHttp)
        {
            http.Dispose();
        }
    }

    // A client with the same HTTP client and other filters: `filters`, inside `outer` when there is one.
    internal ServerClient With(IServerClientFilter[] filters, IServerClientFilter? outer)
    {
        if (outer is not null)
        {
            var all = new IServerClientFilter[filters.Length + 1];
            all[0] = outer;
            filters.CopyTo(all, 1);
            filters = all;
        }

        return Same(filters, this.filters) ? this : new ServerClient(http, BaseUri, owns: false, filters);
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

    private async Task<TResult> FilteredAsync<TArguments, TResult>(
        ServerOperation<TResult> operation,
        ServerCodec<TResult> codec,
        string path,
        ServerCodec<TArguments>? argumentsCodec,
        TArguments arguments,
        string? key,
        CancellationToken cancellationToken)
    {
        var context = new ServerRequestContext<TArguments, TResult>(this, operation, codec, path, argumentsCodec, arguments, key, cancellationToken);
        await pipeline!(context).ConfigureAwait(false);
        return context.TypedResult;
    }

    // One try: the request is built again each time, since a sent HttpRequestMessage cannot be reused.
    internal async Task<TResult> SendCoreAsync<TArguments, TResult>(
        ServerOperation<TResult> operation,
        ServerCodec<TResult> codec,
        string path,
        ServerCodec<TArguments>? argumentsCodec,
        TArguments arguments,
        string? key,
        List<KeyValuePair<string, string>>? headers,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(Method(operation.Method), BaseUri + path);
        request.Headers.TryAddWithoutValidation("Accept", codec.MediaType);
        request.Headers.TryAddWithoutValidation(ServerOperation.SignatureHeader, operation.Signature);
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(ServerOperation.IdempotencyKeyHeader, key);
        }

        if (headers is not null)
        {
            foreach (var header in headers)
            {
                request.Headers.Remove(header.Key);
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        if (argumentsCodec is not null)
        {
            var content = new ByteArrayContent(argumentsCodec.Serialize(arguments));
            content.Headers.TryAddWithoutValidation("Content-Type", argumentsCodec.MediaType);
            request.Content = content;
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"'{operation.Id}' timed out.");
        }
        catch (HttpRequestException)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"The server could not be reached for '{operation.Id}'.");
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            var signature = Header(response, ServerOperation.SignatureHeader);
            if (signature is null)
            {
                // Not answered by a server function endpoint: a proxy, the auth middleware or another route.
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

            var body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (status is < 200 or > 299)
            {
                // Only the client's own format is read, so the other format's reader trims away.
                var message = codec.ReadMessage(body, out var error);
                throw Failure(operation, status, message, error, response);
            }

            if (typeof(TResult) == typeof(ServerVoid))
            {
                return default!;
            }

            if (!IsFormat(response.Content.Headers.ContentType?.MediaType, codec.Format))
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is not {codec.Format}.", status);
            }

            TResult? result;
            try
            {
                result = codec.Deserialize(body);
            }
            catch (FormatException)
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is malformed.", status);
            }

            if (result is null && !operation.ResultNullable)
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is empty.", status);
            }

            return result!;
        }
    }

    // Runs in the app scope, on first use: a registered HttpClient is borrowed, otherwise the app owns a new one.
    private static ServerClient FromApp(string baseUri)
    {
        if (Html.TryInject<HttpClient>(out var http) && http is not null)
        {
            return new ServerClient(http, Slash(http.BaseAddress?.AbsoluteUri ?? baseUri), owns: false, DefaultFilters);
        }

        return new ServerClient(new HttpClient(), Slash(baseUri), owns: true, DefaultFilters);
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

    private static string? Header(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values))
        {
            foreach (var value in values)
            {
                return value;
            }
        }

        return null;
    }

    // Retry-After in seconds; the HTTP-date form is ignored (parsing dates would add to the Wasm).
    private static TimeSpan? RetryAfter(HttpResponseMessage response)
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

        return TimeSpan.FromSeconds(seconds);
    }

    private static ServerFunctionException Failure(ServerOperation operation, int status, string? message, string? error, HttpResponseMessage response)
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

    private static HttpMethod Method(ServerMethod method) => method switch
    {
        ServerMethod.Get => HttpMethod.Get,
        ServerMethod.Put => HttpMethod.Put,
        ServerMethod.Patch => HttpMethod.Patch,
        ServerMethod.Delete => HttpMethod.Delete,
        _ => HttpMethod.Post,
    };

    // application/json or application/*+json; application/vnd.msgpack or application/x-msgpack. ASCII case-insensitive
    // (ToLowerInvariant pulls the Unicode tables into Wasm).
    private static bool IsFormat(string? mediaType, ServerFormat format)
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

    private static bool EqualsAscii(string value, string lower) => value.Length == lower.Length && StartsWithAscii(value, lower);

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
