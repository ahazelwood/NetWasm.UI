using System;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Marks an interface as a Server Functions contract: each method is an operation the server implements and the browser
/// calls over HTTP. It has no members and must be the contract's only base interface.
/// <code>
/// public interface IOrdersApi : IServerContract
/// {
///     [Query] Task&lt;OrderDto[]&gt; ListAsync(OrderFilter filter, CancellationToken ct);      // GET /api/fn/orders-api.list
///
///     [Invalidates(nameof(ListAsync))]
///     Task&lt;OrderDto&gt; CreateAsync(CreateOrder order, CancellationToken ct);              // POST /api/fn/orders-api.create
/// }
/// </code>
/// </summary>
/// <remarks>
/// A method with <see cref="QueryAttribute"/> is a read (<c>GET</c>); any other method is a command (<c>POST</c> by default,
/// <see cref="CommandAttribute"/> changes its options). The source generator writes a static <c>…Operations</c> class next
/// to the contract (<c>IOrdersApi</c> → <c>OrdersApiOperations</c>) with one <see cref="ServerOperation{TResult}"/> per
/// method, the HTTP proxy and its codecs at each <c>AddServerClient&lt;T&gt;()</c> and the guarded service, endpoints and
/// codecs at each <c>AddServerService&lt;T, TImplementation&gt;()</c>. Arguments and results are plain types (records,
/// classes, structs, collections); the wire format is chosen at registration
/// (<see cref="ServerClientOptions.UseMessagePack"/>), not on the contract.
/// </remarks>
public interface IServerContract
{
}

/// <summary>The HTTP method of a <see cref="ServerOperation"/>.</summary>
public enum ServerMethod
{
    /// <summary><c>GET</c>: a <see cref="QueryAttribute">query</see>.</summary>
    Get,

    /// <summary><c>POST</c>: a command with a body (the default for commands).</summary>
    Post,

    /// <summary><c>PUT</c>: a command with a body, idempotent unless <see cref="CommandAttribute.Idempotent"/> says otherwise.</summary>
    Put,

    /// <summary><c>PATCH</c>: a command with a body.</summary>
    Patch,

    /// <summary><c>DELETE</c>: a command without a body, idempotent unless <see cref="CommandAttribute.Idempotent"/> says otherwise.</summary>
    Delete,
}

/// <summary>
/// Exposes a contract method as a read: an HTTP <c>GET</c> whose result may be shared by queries, sent with a
/// server-rendered page (<see cref="Transfer"/>) and refetched after a command <see cref="InvalidatesAttribute">invalidates</see> it.
/// </summary>
/// <remarks>
/// The method returns <c>Task&lt;T&gt;</c> or <c>ValueTask&lt;T&gt;</c> and takes a final
/// <see cref="System.Threading.CancellationToken"/>. Before it, arguments are scalars (<see cref="int"/>, <see cref="long"/>,
/// <see cref="bool"/>, <see cref="string"/>, <see cref="Guid"/>, enums, <see cref="DateTime"/>, <see cref="DateOnly"/>,
/// <see cref="TimeOnly"/>, <see cref="TimeSpan"/>, <see cref="decimal"/>, each optionally nullable), which go in the query
/// string, or plain objects whose scalar properties are flattened into the query string
/// (<c>?status=1&amp;page=2</c>); nested objects and collections are not flattened (<c>NWUI202</c>).
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class QueryAttribute : Attribute
{
    /// <summary>Exposes the method under its default identity: <c>{contract}.{method}</c> in kebab case (<c>orders-api.list</c>).</summary>
    public QueryAttribute()
    {
    }

    /// <summary>Exposes the method under <paramref name="id"/>.</summary>
    /// <param name="id">
    /// The operation's identity, unique in the app: lower-case ASCII letters and digits separated by <c>.</c>, <c>-</c> or
    /// <c>_</c> (<c>weather.forecast</c>). Set one to keep the URL stable when the contract or method is renamed.
    /// </param>
    public QueryAttribute(string id) => Id = id;

    /// <summary>The operation's identity, or <c>null</c> for the default.</summary>
    public string? Id { get; }

    /// <summary>
    /// The route, relative to the app's base path (<c>/api/items/{id}</c>). A <c>{name}</c> segment takes the argument of
    /// that name (<see cref="int"/>, <see cref="long"/>, <see cref="bool"/> or <see cref="Guid"/>); other arguments go in the query string.
    /// Defaults to <c>/api/fn/{Id}</c>.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>
    /// Allows a successful result to be sent with a server-rendered page as transfer state, so the browser starts with it.
    /// It permits transferring the data; it does not grant access to it.
    /// </summary>
    public bool Transfer { get; set; }

    /// <summary>
    /// How many times the browser sends the query again after it fails with <see cref="ServerFunctionError.Unavailable"/>
    /// (network error, timeout, 502, 503 or 504): <c>0</c> turns retries off. Leave it out for the client's default
    /// (<see cref="ServerRetryFilter.MaxRetries"/>, 2 unless the registration changes it).
    /// </summary>
    public int Retries { get; set; } = -1;

    /// <summary>
    /// How long, in seconds, a result the browser already has stays fresh: a component that reads it again within this
    /// time gets it without a request. After it, the old result is shown while one request loads it again. <c>0</c> (the
    /// default) makes a kept result stale at once. It only matters together with <see cref="CacheTime"/>; a single read can
    /// override both through <c>QueryRequest.Cache</c>.
    /// </summary>
    public int StaleTime { get; set; }

    /// <summary>
    /// How long, in seconds, the browser keeps a result after the last component that reads it is gone, so a component that
    /// comes back shows it at once. <c>0</c> (the default) keeps nothing: every new reader loads it again.
    /// Cleared by <c>QueryClient.Clear()</c> (sign-in and sign-out) and marked stale by invalidation.
    /// </summary>
    public int CacheTime { get; set; }

    /// <summary>
    /// Lets HTTP caches keep the response: it is sent with <c>Cache-Control: private|public, max-age=</c><see cref="MaxAge"/>
    /// and an <c>ETag</c>, and a request that sends the <c>ETag</c> back in <c>If-None-Match</c> gets <c>304 Not Modified</c>
    /// without a body. <see cref="HttpCacheMode.None"/> (the default) sends <c>Cache-Control: no-store</c>.
    /// <see cref="HttpCacheMode.Public"/> needs a contract that allows anonymous callers (<c>NWUI212</c>).
    /// </summary>
    public HttpCacheMode HttpCache { get; set; }

    /// <summary>The <c>max-age</c>, in seconds, sent with <see cref="HttpCache"/>. <c>0</c> means the cache asks the server (and gets a <c>304</c>) every time.</summary>
    public int MaxAge { get; set; }
}

/// <summary>Who may keep a query's response in an HTTP cache (<see cref="QueryAttribute.HttpCache"/>).</summary>
public enum HttpCacheMode
{
    /// <summary>No HTTP cache: the response is sent with <c>Cache-Control: no-store</c>.</summary>
    None,

    /// <summary>
    /// Only the user's browser (<c>Cache-Control: private</c>): proxies and CDNs do not keep it. Use it for data that depends
    /// on the user.
    /// </summary>
    Private,

    /// <summary>
    /// The browser and shared caches such as CDNs and proxies (<c>Cache-Control: public</c>), so one response can be served
    /// to many users. Only for data that is the same for everyone and needs no sign-in: the contract must allow anonymous
    /// callers.
    /// </summary>
    Public,
}

/// <summary>
/// Sets the options of a command: a contract method that changes data. A method without <see cref="QueryAttribute"/> is a
/// command (<c>POST</c>) even without this attribute; it is needed only to change the method, identity, route,
/// <see cref="Idempotent"/> or <see cref="Invalidates"/>.
/// </summary>
/// <remarks>
/// A command returns <c>Task</c>, <c>ValueTask</c> (answered with <c>204 No Content</c>), <c>Task&lt;T&gt;</c> or
/// <c>ValueTask&lt;T&gt;</c> and takes a final <see cref="System.Threading.CancellationToken"/>. Arguments named in the
/// route are path segments; the others are the request body (a JSON object keyed by parameter name, or a MessagePack array
/// in parameter order). A <see cref="ServerMethod.Delete"/> has no body, so its arguments are path segments or scalars in
/// the query string. Commands are never cached or transferred, and are retried only when <see cref="Idempotent"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class CommandAttribute : Attribute
{
    /// <summary>A command under its default identity: <c>{contract}.{method}</c> in kebab case (<c>orders-api.create</c>).</summary>
    public CommandAttribute()
    {
    }

    /// <summary>A command under <paramref name="id"/>.</summary>
    /// <param name="id">The operation's identity, unique in the app; see <see cref="QueryAttribute(string)"/>.</param>
    public CommandAttribute(string id) => Id = id;

    /// <summary>The operation's identity, or <c>null</c> for the default.</summary>
    public string? Id { get; }

    /// <summary>The route, relative to the app's base path; defaults to <c>/api/fn/{Id}</c>. See <see cref="QueryAttribute.Path"/>.</summary>
    public string? Path { get; set; }

    /// <summary>The HTTP method: <see cref="ServerMethod.Post"/> (the default), <see cref="ServerMethod.Put"/>, <see cref="ServerMethod.Patch"/> or <see cref="ServerMethod.Delete"/>.</summary>
    public ServerMethod Method { get; set; } = ServerMethod.Post;

    /// <summary>
    /// Whether running the command twice has the same effect as running it once, so a failed call may be sent again.
    /// Defaults to <c>true</c> for <see cref="ServerMethod.Put"/> and <see cref="ServerMethod.Delete"/> and <c>false</c> otherwise.
    /// An idempotent command is retried like a query and sent with an idempotency key, so the server runs it once and
    /// answers a repeat with the stored response.
    /// </summary>
    public bool Idempotent { get; set; }

    /// <summary>
    /// How many times the browser sends the command again after it fails with <see cref="ServerFunctionError.Unavailable"/>:
    /// <c>0</c> turns retries off. Leave it out for the client's default (<see cref="ServerRetryFilter.MaxRetries"/>). Only
    /// an <see cref="Idempotent"/> command is retried; setting this on another command is a build error (<c>NWUI210</c>).
    /// </summary>
    public int Retries { get; set; } = -1;

    /// <summary>
    /// Queries of the same contract to refetch after the command succeeds: <c>Invalidates = [nameof(ListAsync)]</c>. Same as
    /// <see cref="InvalidatesAttribute"/>, which can also name queries of other contracts.
    /// </summary>
    public string[]? Invalidates { get; set; }
}

/// <summary>
/// Names queries a command makes stale: after it succeeds in the browser, the shared queries (NwUi.Data) of those
/// operations are refetched, with every argument. Resolved at build time; an unknown method or one that is not a
/// <see cref="QueryAttribute">query</see> is a build error. Repeatable.
/// <code>
/// [Invalidates(nameof(ListAsync), nameof(GetAsync))]            // queries of this contract
/// [Invalidates(typeof(IStockApi), nameof(IStockApi.LevelAsync))] // a query of another contract
/// [Invalidates(typeof(IReportsApi))]                             // every query of another contract
/// </code>
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = true)]
public sealed class InvalidatesAttribute : Attribute
{
    /// <summary>Invalidates queries of the command's own contract.</summary>
    /// <param name="queries">The query method names (<c>nameof(ListAsync)</c>).</param>
    public InvalidatesAttribute(params string[] queries) => Queries = queries;

    /// <summary>Invalidates queries of <paramref name="contract"/>, or all of them when <paramref name="queries"/> is empty.</summary>
    /// <param name="contract">The <see cref="IServerContract"/> interface.</param>
    /// <param name="queries">The query method names (<c>nameof(IStockApi.LevelAsync)</c>).</param>
    public InvalidatesAttribute(Type contract, params string[] queries)
    {
        Contract = contract;
        Queries = queries;
    }

    /// <summary>The contract of the queries, or <c>null</c> for the command's own.</summary>
    public Type? Contract { get; }

    /// <summary>The query method names; empty for every query of <see cref="Contract"/>.</summary>
    public string[] Queries { get; }
}
