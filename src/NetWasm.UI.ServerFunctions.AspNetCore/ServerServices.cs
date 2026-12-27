using System;
using System.Buffers;
using System.ComponentModel;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace NetWasm.UI.ServerFunctions;

/// <summary>Called by the code the NwUi.ServerFunctions source generator writes for <c>AddServerService</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ServerServices
{
    /// <summary>Records the registration of <paramref name="contract"/> and the services its guard needs.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="contract">The contract.</param>
    /// <param name="configure">The options callback of <c>AddServerService</c>.</param>
    /// <param name="operations">The contract's operations.</param>
    /// <param name="createGuard">Creates the guard of an HTTP call; the origin carries the request's services.</param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="configure"/> did not choose who may call the contract, or the contract, one of its IDs or one of its
    /// routes is already registered.
    /// </exception>
    public static ServerServiceRegistration Register(
        IServiceCollection services,
        Type contract,
        Action<ServerServiceOptions> configure,
        ServerOperation[] operations,
        Func<ServerServiceRegistration, ServerCallOrigin, object> createGuard)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registry = Registry(services);
        var registration = registry.Register(contract, configure, operations, createGuard, addService: null);
        services.AddHttpContextAccessor();
        services.TryAddSingleton<IServerIdempotencyStore>(static _ => new InMemoryServerIdempotencyStore());
        if (!registration.AllowsAnonymous && !registration.HasAuthorizeCallback)
        {
            services.AddAuthorizationCore();
        }

        return registration;
    }

    /// <summary>The caller of in-process calls made through <paramref name="services"/>: the current HTTP request, if any.</summary>
    /// <param name="services">The scope's services.</param>
    public static ServerCallOrigin Origin(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new ScopeOrigin(services);
    }

    internal static ServerFunctionRegistry Registry(IServiceCollection services)
    {
        var registry = services.FirstOrDefault(static d => d.ServiceType == typeof(ServerFunctionRegistry))?.ImplementationInstance as ServerFunctionRegistry;
        if (registry is null)
        {
            registry = new ServerFunctionRegistry(AspNetCoreHost.Instance);
            services.AddSingleton(registry);
        }

        return registry;
    }

    // In-process calls (server rendering): the user and headers of the request being rendered, read when first asked for.
    private sealed class ScopeOrigin(IServiceProvider services) : ServerCallOrigin
    {
        private ClaimsPrincipal? user;

        public override ClaimsPrincipal User => user ??= Context?.User ?? Anonymous();

        public override IServiceProvider? Services => services;

        public override string? GetRequestHeader(string name) => Context is { } context ? HttpExchange.Header(context, name) : null;

        private HttpContext? Context => services.GetService<IHttpContextAccessor>()?.HttpContext;
    }
}

internal sealed class HttpExchange(HttpContext context) : ServerCallOrigin, IServerExchange
{
    public static RequestDelegate Handler(ServerEndpoint endpoint) => context => endpoint.HandleAsync(new HttpExchange(context));

    public ServerCallOrigin Origin => this;

    public override ClaimsPrincipal User => context.User;

    public override IServiceProvider? Services => context.RequestServices;

    public CancellationToken Aborted => context.RequestAborted;

    public bool HasStarted => context.Response.HasStarted;

    public IBufferWriter<byte> Body => context.Response.BodyWriter;

    public override string? GetRequestHeader(string name) => Header(context, name);

    public string? GetPathValue(string name) => context.Request.RouteValues.TryGetValue(name, out var value) ? value as string : null;

    public string? GetQueryValue(string name, out bool repeated)
    {
        var values = context.Request.Query[name];
        repeated = values.Count > 1;
        return values.Count == 1 ? values[0] : null;
    }

    public async ValueTask<ReadOnlyMemory<byte>?> ReadBodyAsync(long limit)
    {
        var request = context.Request;
        if (request.ContentLength > limit)
        {
            return null;
        }

        var reader = request.BodyReader;
        while (true)
        {
            var result = await reader.ReadAsync(context.RequestAborted).ConfigureAwait(false);
            if (result.Buffer.Length > limit)
            {
                reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                return null;
            }

            if (result.IsCompleted)
            {
                var body = result.Buffer.ToArray();
                reader.AdvanceTo(result.Buffer.End);
                return body;
            }

            reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
        }
    }

    public void SetHeader(string name, string value) => context.Response.Headers[name] = value;

    public void Start(int status, string? contentType)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
    }

    public async ValueTask FlushAsync()
    {
        if (!context.Response.HasStarted)
        {
            // Response buffering (and compression middleware that honors this) would hold the items back.
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        }

        await context.Response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);
    }

    public async ValueTask CompleteAsync() => await context.Response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);

    public static string? Header(HttpContext context, string name)
    {
        var values = context.Request.Headers[name];
        return values.Count == 0 ? null : values.ToString();
    }
}

internal sealed partial class AspNetCoreHost : IServerHost
{
    public static readonly AspNetCoreHost Instance = new();

    public string RegisterMethod => "AddServerService";

    public IServerIdempotencyStore? GetIdempotencyStore(ServerCallOrigin origin) => origin.Services?.GetService<IServerIdempotencyStore>();

    public void Validate(Type contract, ServerServiceOptions options)
    {
    }

    public async ValueTask<bool> AuthorizeAsync(ServerCallContext call, string? policy)
    {
        var services = call.Services ?? throw new InvalidOperationException("The call has no request services to authorize with.");
        var authorization = services.GetRequiredService<IAuthorizationService>();
        AuthorizationResult result;
        if (policy is null)
        {
            var defaultPolicy = await services.GetRequiredService<IAuthorizationPolicyProvider>().GetDefaultPolicyAsync().ConfigureAwait(false);
            result = await authorization.AuthorizeAsync(call.User, resource: null, defaultPolicy).ConfigureAwait(false);
        }
        else
        {
            result = await authorization.AuthorizeAsync(call.User, resource: null, policy).ConfigureAwait(false);
        }

        return result.Succeeded;
    }

    public void LogFailure(ServerCallOrigin origin, ServerOperation operation, Exception exception)
    {
        var logger = origin.Services?.GetService<ILoggerFactory>()?.CreateLogger("NetWasm.UI.ServerFunctions");
        if (logger is not null)
        {
            Failed(logger, operation.Id, exception);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Server function {Operation} failed.")]
    private static partial void Failed(ILogger logger, string operation, Exception exception);
}
