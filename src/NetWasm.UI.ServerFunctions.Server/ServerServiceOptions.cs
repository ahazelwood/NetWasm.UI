using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Who may call a server contract registered with <c>AddServerService</c> or <see cref="ServerFunctionHost"/> (choose
/// exactly one), its server filters and, optionally, the format of its transfer state.
/// </summary>
public sealed class ServerServiceOptions
{
    internal ServerServiceOptions()
    {
    }

    internal bool IsConfigured { get; private set; }

    internal bool Anonymous { get; private set; }

    internal string? Policy { get; private set; }

    internal Func<ServerCallContext, bool>? AuthorizeCallback { get; private set; }

    internal bool FormatSet { get; private set; }

    internal ServerFormat Format { get; private set; }

    internal JsonSerializerContext? JsonContext { get; private set; }

    internal List<IServerFunctionFilter>? Filters { get; private set; }

    /// <summary>
    /// The largest request body a command of the contract accepts, in bytes; a larger one is refused with 413
    /// (<see cref="ServerFunctionError.InvalidArgument"/>). 1 MB by default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxRequestBodySize
    {
        get => maxRequestBodySize;
        set => maxRequestBodySize = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), "The request body limit must be positive.");
    }

    private long maxRequestBodySize = 1024 * 1024;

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
    public ServerServiceOptions AllowAnonymous() => Set(anonymous: true, policy: null, callback: null);

    /// <summary>
    /// Callers must satisfy the default authorization policy: on ASP.NET Core the app's default policy (by default, be
    /// signed in); on <see cref="ServerFunctionHost"/>, be signed in (<c>User.Identity.IsAuthenticated</c>).
    /// </summary>
    public ServerServiceOptions RequireAuthorization() => Set(anonymous: false, policy: null, callback: null);

    /// <summary>
    /// Callers must satisfy the ASP.NET Core authorization policy named <paramref name="policy"/>. Policies need ASP.NET
    /// Core: on <see cref="ServerFunctionHost"/>, use <see cref="Authorize"/>.
    /// </summary>
    public ServerServiceOptions RequireAuthorization(string policy)
    {
        if (string.IsNullOrEmpty(policy))
        {
            throw new ArgumentException("Name the authorization policy.", nameof(policy));
        }

        return Set(anonymous: false, policy, callback: null);
    }

    /// <summary>
    /// Callers must pass <paramref name="authorize"/>, which sees the call (its <see cref="ServerCallContext.User"/>,
    /// <see cref="ServerCallContext.Operation"/> and request headers) before the arguments are read. A denied call fails
    /// with <see cref="ServerFunctionError.Unauthenticated"/> when the user is not signed in, otherwise with
    /// <see cref="ServerFunctionError.Forbidden"/>. Works on every host.
    /// </summary>
    /// <param name="authorize">Returns whether the call may proceed. It runs for every call, so keep it fast and thread-safe.</param>
    public ServerServiceOptions Authorize(Func<ServerCallContext, bool> authorize) =>
        Set(anonymous: false, policy: null, authorize ?? throw new ArgumentNullException(nameof(authorize)));

    /// <summary>
    /// Runs <paramref name="filter"/> around every call of the contract, after authorization and argument validation, on
    /// HTTP calls and in-process calls (server rendering) alike. Filters run in the order they are added, after the host's
    /// global filters.
    /// </summary>
    /// <param name="filter">The filter. One instance serves every call, so it must be thread-safe.</param>
    public ServerServiceOptions AddFilter(IServerFunctionFilter filter)
    {
        (Filters ??= []).Add(filter ?? throw new ArgumentNullException(nameof(filter)));
        return this;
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

    private ServerServiceOptions Set(bool anonymous, string? policy, Func<ServerCallContext, bool>? callback)
    {
        if (IsConfigured)
        {
            throw new InvalidOperationException("Access to the server contract is already set: call one of AllowAnonymous(), RequireAuthorization() and Authorize(…).");
        }

        IsConfigured = true;
        Anonymous = anonymous;
        Policy = policy;
        AuthorizeCallback = callback;
        return this;
    }
}
