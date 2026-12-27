using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Serves server contracts without ASP.NET Core: from a NetWasm wasi:http service (<c>wasmtime serve</c>) or any host that
/// speaks <see cref="HttpRequestMessage"/>. Register each contract's implementation once at startup, answer requests with
/// <see cref="TryHandleAsync"/> and give server-rendered components the same guarded services with <see cref="AddTo"/>.
/// <code>
/// static readonly ServerFunctionHost Functions = new ServerFunctionHost()
///     .Add&lt;IQuoteApi, QuoteStore&gt;(o =&gt; o.AllowAnonymous());
///
/// if (await Functions.TryHandleAsync(request) is { } response)
/// {
///     return response;
/// }
/// </code>
/// </summary>
/// <remarks>
/// Every call goes through a guard that authorizes the caller, validates the arguments, runs the server filters and hides
/// unexpected exceptions, as with <c>AddServerService</c> on ASP.NET Core. Responses are JSON or MessagePack, as each
/// request's <c>Accept</c> header asks.
/// </remarks>
public sealed class ServerFunctionHost
{
    private readonly ServerFunctionRegistry registry;
    private HostRoute[]? routes;

    /// <summary>Creates a host with no contracts.</summary>
    public ServerFunctionHost()
    {
        registry = new ServerFunctionRegistry(new HostSupport(this));
    }

    /// <summary>
    /// Called when a server function fails with an exception the caller does not see (it gets
    /// <see cref="ServerFunctionError.Failed"/>). Writes to standard error when <c>null</c>.
    /// </summary>
    public Action<ServerOperation, Exception>? OnFailure { get; set; }

    /// <summary>
    /// Dedupes idempotent commands the client retries, by their <see cref="ServerOperation.IdempotencyKeyHeader"/>:
    /// a <see cref="InMemoryServerIdempotencyStore"/> by default. <c>null</c> runs every repeat again.
    /// </summary>
    /// <remarks>
    /// The default store lives in this instance's memory. Under <c>wasmtime serve</c>, which may run each request in a
    /// separate instance, a repeat can land where the key is unknown; set a store shared by the instances to dedupe there.
    /// </remarks>
    public IServerIdempotencyStore? IdempotencyStore { get; set; } = new InMemoryServerIdempotencyStore();

    /// <summary>
    /// Registers <typeparamref name="TImplementation"/>, created with its parameterless constructor for each call, as the
    /// server side of <typeparamref name="TService"/>, a <see cref="IServerContract"/> interface.
    /// </summary>
    /// <remarks>The NwUi.ServerFunctions source generator rewrites each call at compile time; there is no reflection.</remarks>
    /// <param name="configure">
    /// Chooses who may call the contract (<see cref="ServerServiceOptions.AllowAnonymous"/>,
    /// <see cref="ServerServiceOptions.RequireAuthorization()"/> or <see cref="ServerServiceOptions.Authorize"/>), and
    /// optionally its filters and the format of transfer state.
    /// </param>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public ServerFunctionHost Add<TService, TImplementation>(Action<ServerServiceOptions> configure)
        where TService : class, IServerContract
        where TImplementation : class, TService, new() => throw NotGenerated();

    /// <summary>
    /// Registers the <typeparamref name="TImplementation"/> that <paramref name="factory"/> returns for each call as the
    /// server side of <typeparamref name="TService"/>, a <see cref="IServerContract"/> interface. Return one shared instance
    /// (<c>() =&gt; store</c>) for a singleton; the host never disposes implementations.
    /// </summary>
    /// <remarks>The NwUi.ServerFunctions source generator rewrites each call at compile time; there is no reflection.</remarks>
    /// <param name="factory">Creates or returns the implementation.</param>
    /// <param name="configure">Chooses who may call the contract, and optionally its filters and the format of transfer state.</param>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public ServerFunctionHost Add<TService, TImplementation>(Func<TImplementation> factory, Action<ServerServiceOptions> configure)
        where TService : class, IServerContract
        where TImplementation : class, TService => throw NotGenerated();

    /// <summary>
    /// Runs <paramref name="filter"/> around every call of every contract, outside the contracts' own filters. Add global
    /// filters before the first call.
    /// </summary>
    /// <param name="filter">The filter. One instance serves every call, so it must be thread-safe.</param>
    /// <exception cref="InvalidOperationException">A server function has already been called.</exception>
    public ServerFunctionHost AddFilter(IServerFunctionFilter filter)
    {
        registry.AddFilter(filter);
        return this;
    }

    /// <summary>
    /// Answers <paramref name="request"/> when its path is the route of a registered operation: with the result (status 200),
    /// 204 for a command with no result, an error (4xx or 5xx, with an <c>{ "error", "message" }</c> body) or 405 (with <c>Allow</c>) for a method the path does not serve. Returns
    /// <c>null</c> for any other path, so the caller can serve pages and files.
    /// </summary>
    /// <param name="request">The request. The caller still owns it and must dispose it.</param>
    /// <param name="user">The caller, for <see cref="ServerServiceOptions.RequireAuthorization()"/> and <see cref="ServerServiceOptions.Authorize"/>; anonymous when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<HttpResponseMessage?> TryHandleAsync(HttpRequestMessage request, ClaimsPrincipal? user = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is not { } uri)
        {
            return Task.FromResult<HttpResponseMessage?>(null);
        }

        string path, query;
        if (uri.IsAbsoluteUri)
        {
            path = uri.AbsolutePath;
            query = uri.Query;
        }
        else
        {
            var text = uri.OriginalString;
            var hash = text.IndexOf('#');
            text = hash < 0 ? text : text.Substring(0, hash);
            var mark = text.IndexOf('?');
            path = mark < 0 ? text : text.Substring(0, mark);
            query = mark < 0 ? "" : text.Substring(mark);
        }

        // A path may serve several methods (GET and DELETE /api/orders/{id}): match the path, then the method.
        var method = request.Method.Method;
        string? allow = null;
        foreach (var route in Routes())
        {
            if (route.Match(path, out var values))
            {
                if (route.Method == method)
                {
                    // A stream is also canceled when the host stops reading its response (the client went away).
                    var abort = route.Endpoint.Operation.IsStream ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
                    return HandleAsync(route, new HostExchange(request, user, route, values, query, abort?.Token ?? cancellationToken, abort));
                }

                if (allow is null || !ContainsMethod(allow, route.Method))
                {
                    allow = allow is null ? route.Method : allow + ", " + route.Method;
                }
            }
        }

        if (allow is not null)
        {
            var refused = new HttpResponseMessage(HttpStatusCode.MethodNotAllowed) { Content = new ByteArrayContent([]) };
            refused.Content.Headers.TryAddWithoutValidation("Allow", allow);
            return Task.FromResult<HttpResponseMessage?>(refused);
        }

        return Task.FromResult<HttpResponseMessage?>(null);
    }

    /// <summary>
    /// Adds every registered contract to <paramref name="services"/> as its guard, for server-rendered components to
    /// <c>Inject</c>: a call checks the same access, validation and filters as an HTTP call, with no loopback request.
    /// </summary>
    /// <param name="services">The services of the page being rendered.</param>
    /// <param name="request">The page request, whose headers <see cref="ServerCallContext.GetRequestHeader"/> reads.</param>
    /// <param name="user">The caller; anonymous when <c>null</c>.</param>
    /// <returns><paramref name="services"/>.</returns>
    public NetWasm.UI.Services AddTo(NetWasm.UI.Services services, HttpRequestMessage? request = null, ClaimsPrincipal? user = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        Routes();
        var origin = new HostOrigin(request, user);
        foreach (var registration in registry.Registrations)
        {
            registration.AddService!(services, () => registration.CreateGuard(registration, origin));
        }

        return services;
    }

    /// <summary>Records the registration of <paramref name="contract"/>. Called by the code the generator writes for <see cref="Add{TService, TImplementation}(Action{ServerServiceOptions})"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="configure"/> did not choose who may call the contract or names a policy, the contract, one of its IDs
    /// or one of its routes is already registered, or the host has already answered a request.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ServerServiceRegistration Register(
        Type contract,
        Action<ServerServiceOptions> configure,
        ServerOperation[] operations,
        Func<ServerServiceRegistration, ServerCallOrigin, object> createGuard,
        Action<NetWasm.UI.Services, Func<object>> addService)
    {
        ArgumentNullException.ThrowIfNull(addService);
        if (Volatile.Read(ref routes) is not null)
        {
            throw new InvalidOperationException("Register server contracts before the host answers its first request.");
        }

        return registry.Register(contract, configure, operations, createGuard, addService);
    }

    private static bool ContainsMethod(string allow, string method)
    {
        foreach (var part in allow.Split(", "))
        {
            if (part == method)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<HttpResponseMessage?> HandleAsync(HostRoute route, HostExchange exchange)
    {
        var run = route.Endpoint.HandleAsync(exchange);
        if (route.Endpoint.Operation.IsStream)
        {
            await Task.WhenAny(run, exchange.Streaming).ConfigureAwait(false);
        }

        if (exchange.HasStarted)
        {
            // The first items are flushed: answer now with a body the endpoint keeps writing to, and end it when the
            // endpoint is done (cut off, so the client sees an error, when it stopped without the end frame).
            _ = run.ContinueWith(static (_, state) => ((HostExchange)state!).EndStream(), exchange, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return exchange.ToResponse();
        }

        await run.ConfigureAwait(false);
        exchange.Aborted.ThrowIfCancellationRequested();
        return exchange.ToResponse();
    }

    private HostRoute[] Routes()
    {
        if (Volatile.Read(ref routes) is { } built)
        {
            return built;
        }

        registry.FreezeFilters();
        var list = new List<HostRoute>();
        foreach (var registration in registry.Registrations)
        {
            foreach (var endpoint in registration.Endpoints)
            {
                list.Add(new HostRoute(endpoint));
            }
        }

        var array = list.ToArray();
        return Interlocked.CompareExchange(ref routes, array, null) ?? array;
    }

    private static InvalidOperationException NotGenerated() => new(
        "ServerFunctionHost.Add<TService, TImplementation>() is rewritten at compile time by the NwUi.ServerFunctions source generator, which did not run for this call. " +
        "Reference the NwUi.ServerFunctions.Server package and include NetWasm.UI.Generated in InterceptorsNamespaces.");

    private sealed class HostSupport(ServerFunctionHost host) : IServerHost
    {
        public string RegisterMethod => "ServerFunctionHost.Add";

        public IServerIdempotencyStore? GetIdempotencyStore(ServerCallOrigin origin) => host.IdempotencyStore;

        public void Validate(Type contract, ServerServiceOptions options)
        {
            if (options.Policy is not null)
            {
                throw new InvalidOperationException(
                    $"{contract.Name} requires the authorization policy '{options.Policy}', and policies need ASP.NET Core. " +
                    "On ServerFunctionHost use options.Authorize(call => …) or options.RequireAuthorization().");
            }
        }

        public ValueTask<bool> AuthorizeAsync(ServerCallContext call, string? policy) => new(call.User.Identity?.IsAuthenticated == true);

        public void LogFailure(ServerCallOrigin origin, ServerOperation operation, Exception exception)
        {
            if (host.OnFailure is { } onFailure)
            {
                onFailure(operation, exception);
            }
            else
            {
                Console.Error.WriteLine("Server function " + operation.Id + " failed: " + exception);
            }
        }
    }

    // An operation's route: literal segments (matched without case, as ASP.NET Core does) and {parameter} segments (null).
    private sealed class HostRoute
    {
        private readonly string?[] segments;
        private readonly string?[] names;

        public HostRoute(ServerEndpoint endpoint)
        {
            Endpoint = endpoint;
            Method = ServerHttp.MethodName(endpoint.Operation.Method);
            var parts = endpoint.Operation.Route.Substring(1).Split('/');
            segments = new string?[parts.Length];
            names = new string?[parts.Length];
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith('{'))
                {
                    names[i] = parts[i].Substring(1, parts[i].Length - 2);
                }
                else
                {
                    segments[i] = parts[i];
                }
            }
        }

        public ServerEndpoint Endpoint { get; }

        public string Method { get; }

        public bool Match(string path, out string?[]? values)
        {
            values = null;
            var rest = path.AsSpan();
            if (rest.Length < 2 || rest[0] != '/')
            {
                return false;
            }

            rest = rest[1] == '/' ? [] : rest.Slice(1);
            if (rest.Length > 0 && rest[rest.Length - 1] == '/')
            {
                rest = rest.Slice(0, rest.Length - 1);
            }

            for (var i = 0; i < segments.Length; i++)
            {
                var slash = rest.IndexOf('/');
                if ((slash < 0) != (i == segments.Length - 1))
                {
                    values = null;
                    return false;
                }

                var segment = slash < 0 ? rest : rest.Slice(0, slash);
                if (segment.Length == 0)
                {
                    values = null;
                    return false;
                }

                if (segments[i] is { } literal)
                {
                    if (!ServerHttp.EqualsAscii(segment, literal))
                    {
                        values = null;
                        return false;
                    }
                }
                else
                {
                    (values ??= new string?[segments.Length])[i] = segment.ToString();
                }

                rest = slash < 0 ? [] : rest.Slice(slash + 1);
            }

            return true;
        }

        public string? PathValue(string?[]? values, string name)
        {
            for (var i = 0; i < names.Length; i++)
            {
                if (names[i] == name)
                {
                    return values?[i] is { } raw ? Uri.UnescapeDataString(raw) : null;
                }
            }

            return null;
        }
    }

    private class HostOrigin(HttpRequestMessage? request, ClaimsPrincipal? user) : ServerCallOrigin
    {
        private ClaimsPrincipal? user = user;

        protected HttpRequestMessage? Request => request;

        public override ClaimsPrincipal User => user ??= Anonymous();

        public override IServiceProvider? Services => null;

        public override string? GetRequestHeader(string name)
        {
            if (request is null)
            {
                return null;
            }

            if (request.Headers.TryGetValues(name, out var values) || (request.Content is { } content && content.Headers.TryGetValues(name, out values)))
            {
                string? first = null;
                List<string>? more = null;
                foreach (var value in values)
                {
                    if (first is null)
                    {
                        first = value;
                    }
                    else
                    {
                        (more ??= [first]).Add(value);
                    }
                }

                return more is null ? first : string.Join(", ", more);
            }

            return null;
        }
    }

    private sealed class HostExchange(
        HttpRequestMessage request,
        ClaimsPrincipal? user,
        HostRoute route,
        string?[]? pathValues,
        string query,
        CancellationToken aborted,
        CancellationTokenSource? abort)
        : HostOrigin(request, user), IServerExchange
    {
        private readonly ArrayBufferWriter<byte> body = new();
        private readonly TaskCompletionSource? streaming = abort is null ? null : new(TaskCreationOptions.RunContinuationsAsynchronously);
        private HostStreamBody? stream;
        private List<KeyValuePair<string, string>>? headers;
        private List<KeyValuePair<string, string>>? queryValues;
        private int status = 200;
        private string? contentType;

        public ServerCallOrigin Origin => this;

        public CancellationToken Aborted => aborted;

        // The response is built after the pipeline completes, so an error can replace a partial body; only a stream that
        // has flushed has started.
        public bool HasStarted => stream is not null;

        // Completes when a streaming query flushes its first items.
        public Task Streaming => streaming!.Task;

        public IBufferWriter<byte> Body => body;

        public string? GetPathValue(string name) => route.PathValue(pathValues, name);

        public string? GetQueryValue(string name, out bool repeated)
        {
            repeated = false;
            string? found = null;
            foreach (var pair in queryValues ??= ParseQuery(query))
            {
                if (ServerHttp.EqualsAscii(pair.Key, name))
                {
                    if (found is not null)
                    {
                        repeated = true;
                        return null;
                    }

                    found = pair.Value;
                }
            }

            return found;
        }

        public async ValueTask<ReadOnlyMemory<byte>?> ReadBodyAsync(long limit)
        {
            if (Request?.Content is not { } content)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            if (content.Headers.ContentLength > limit)
            {
                return null;
            }

            var stream = await content.ReadAsStreamAsync(aborted).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var buffer = new ArrayBufferWriter<byte>();
                while (true)
                {
                    var read = await stream.ReadAsync(buffer.GetMemory(4096), aborted).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return buffer.WrittenMemory;
                    }

                    buffer.Advance(read);
                    if (buffer.WrittenCount > limit)
                    {
                        return null;
                    }
                }
            }
        }

        public void SetHeader(string name, string value) => (headers ??= []).Add(new(name, value));

        public void Start(int status, string? contentType)
        {
            this.status = status;
            this.contentType = contentType;
            body.Clear();
        }

        public ValueTask FlushAsync()
        {
            if (abort is null)
            {
                return default;
            }

            if (stream is null)
            {
                stream = new HostStreamBody(abort);
                streaming!.TrySetResult();
            }

            return Send();
        }

        public ValueTask CompleteAsync()
        {
            if (stream is null)
            {
                return default;
            }

            var sent = Send();
            stream.Complete();
            return sent;
        }

        // Ends the body of a stream after the endpoint returned; cut off if it did not complete.
        public void EndStream() => stream?.Fail();

        public HttpResponseMessage ToResponse()
        {
            var response = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = stream is not null ? new StreamContent(stream) : new ReadOnlyMemoryContent(body.WrittenMemory),
            };
            if (contentType is not null)
            {
                response.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            if (headers is not null)
            {
                foreach (var header in headers)
                {
                    response.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            return response;
        }

        private ValueTask Send()
        {
            if (body.WrittenCount == 0)
            {
                return default;
            }

            var chunk = body.WrittenSpan.ToArray();
            body.Clear();
            return stream!.WriteAsync(chunk, aborted);
        }

        private static List<KeyValuePair<string, string>> ParseQuery(string query)
        {
            var list = new List<KeyValuePair<string, string>>();
            var rest = query.AsSpan();
            if (rest.Length > 0 && rest[0] == '?')
            {
                rest = rest.Slice(1);
            }

            while (rest.Length > 0)
            {
                var amp = rest.IndexOf('&');
                var part = amp < 0 ? rest : rest.Slice(0, amp);
                rest = amp < 0 ? [] : rest.Slice(amp + 1);
                if (part.Length == 0)
                {
                    continue;
                }

                var eq = part.IndexOf('=');
                var key = Decode(eq < 0 ? part : part.Slice(0, eq));
                var value = eq < 0 ? "" : Decode(part.Slice(eq + 1));
                list.Add(new(key, value));
            }

            return list;
        }

        private static string Decode(ReadOnlySpan<char> text) => Uri.UnescapeDataString(text.ToString().Replace('+', ' '));
    }
}
