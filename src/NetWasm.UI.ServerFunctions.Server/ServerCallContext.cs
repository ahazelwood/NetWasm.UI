using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// One call of a server function, as authorization callbacks (<see cref="ServerServiceOptions.Authorize"/>) and server
/// filters (<see cref="IServerFunctionFilter"/>) see it: the operation, the caller and the request. The same for HTTP
/// calls and in-process calls (server rendering).
/// </summary>
public sealed class ServerCallContext
{
    private Dictionary<string, object?>? items;
    private object? result;

    internal ServerCallContext(ServerCallOrigin origin, ServerOperation operation, CancellationToken cancellationToken, bool isHttp)
    {
        Origin = origin;
        Operation = operation;
        CancellationToken = cancellationToken;
        IsHttp = isHttp;
    }

    /// <summary>The operation called.</summary>
    public ServerOperation Operation { get; }

    /// <summary>
    /// The caller: on ASP.NET Core <c>HttpContext.User</c>; on <see cref="ServerFunctionHost"/> the user passed to
    /// <see cref="ServerFunctionHost.TryHandleAsync"/> or <see cref="ServerFunctionHost.AddTo"/>. An unauthenticated
    /// principal when there is none.
    /// </summary>
    public ClaimsPrincipal User => Origin.User;

    /// <summary>The request's services on ASP.NET Core (<c>HttpContext.RequestServices</c>); <c>null</c> on <see cref="ServerFunctionHost"/>.</summary>
    public IServiceProvider? Services => Origin.Services;

    /// <summary>Canceled when the caller cancels the call or the HTTP request is aborted.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Whether the call came over HTTP (<c>true</c>) or in-process, from server-rendered components (<c>false</c>).</summary>
    public bool IsHttp { get; }

    /// <summary>State that filters share during this call, by name.</summary>
    public IDictionary<string, object?> Items => items ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The call's result. After <c>next</c> returns it holds what the implementation returned, which a filter may replace;
    /// a filter that sets it and does not call <c>next</c> answers the call without the implementation. It must be of the
    /// operation's result type.
    /// </summary>
    public object? Result
    {
        get => result;
        set
        {
            result = value;
            HasResult = true;
        }
    }

    /// <summary>
    /// A request header: on HTTP calls the call's own; in-process, those of the page request being rendered, when the host
    /// knows it. <c>null</c> when it is absent.
    /// </summary>
    /// <param name="name">The header name.</param>
    public string? GetRequestHeader(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Origin.GetRequestHeader(name);
    }

    internal ServerCallOrigin Origin { get; }

    internal bool HasResult { get; private set; }

    internal ServerCallBody? Body { get; set; }
}

/// <summary>
/// Runs around server function calls: logging, metrics, exception mapping, caching. Add one to a contract with
/// <see cref="ServerServiceOptions.AddFilter"/>, or to every contract with <see cref="ServerFunctionHost.AddFilter"/> or
/// <c>services.AddServerFunctionFilter(…)</c> on ASP.NET Core.
/// </summary>
/// <remarks>
/// Filters run after authorization and argument validation, for HTTP calls and in-process calls alike; a filter that does
/// not call <c>next</c> must set <see cref="ServerCallContext.Result"/>. Exceptions other than
/// <see cref="ServerFunctionException"/> that leave the filters are logged and reach the caller as
/// <see cref="ServerFunctionError.Failed"/>, so a filter maps exceptions by catching them around <c>next</c> and throwing
/// a <see cref="ServerFunctionException"/>.
/// </remarks>
public interface IServerFunctionFilter
{
    /// <summary>Runs the filter: call <paramref name="next"/> to run the next filter and, at the end, the implementation.</summary>
    /// <param name="context">The call.</param>
    /// <param name="next">The rest of the pipeline.</param>
    ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next);
}

/// <summary>The rest of a server function's pipeline, as an <see cref="IServerFunctionFilter"/> sees it.</summary>
/// <param name="context">The call.</param>
public delegate ValueTask ServerFunctionDelegate(ServerCallContext context);

/// <summary>Where calls come from: the caller and its request. Used by generated guards.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class ServerCallOrigin
{
    internal ServerCallOrigin()
    {
    }

    /// <summary>The caller.</summary>
    public abstract ClaimsPrincipal User { get; }

    /// <summary>The request's services, if the host has them.</summary>
    public abstract IServiceProvider? Services { get; }

    /// <summary>A request header, or <c>null</c>.</summary>
    /// <param name="name">The header name.</param>
    public abstract string? GetRequestHeader(string name);

    internal static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());
}

internal abstract class ServerCallBody
{
    public abstract ValueTask RunAsync(ServerCallContext context);
}

internal sealed class ServerCallBody<TResult>(Func<Task<TResult>> body) : ServerCallBody
{
    public override async ValueTask RunAsync(ServerCallContext context) => context.Result = await body().ConfigureAwait(false);
}
