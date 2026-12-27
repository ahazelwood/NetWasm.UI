using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace NetWasm.UI.Realtime;

/// <summary>The options of <c>AddRealtime</c> on the server.</summary>
public sealed class RealtimeServerOptions
{
    private string path = "/_nwui/live";
    private TimeSpan heartbeat = TimeSpan.FromSeconds(15);
    private int bufferSize = 256;
    private int maxPublishBodySize = 16 * 1024;

    internal RealtimeServerOptions()
    {
    }

    /// <summary>The endpoint path; the default is <c>/_nwui/live</c>, which browser apps use unless their <c>RealtimeOptions.Path</c> says otherwise.</summary>
    public string Path
    {
        get => path;
        set => path = string.IsNullOrEmpty(value) ? throw new ArgumentException("The path must not be empty.", nameof(value)) : value;
    }

    /// <summary>
    /// Whether a client publish reaches the sender's own connection too; <c>false</c> (the default) skips it, as does a
    /// server publish made while handling a request that carries the app's connection ID (<c>NwUi-Realtime-Connection</c>).
    /// </summary>
    public bool IncludeSelf { get; set; }

    /// <summary>The largest body a client publish may have, in bytes (default 16 KB); larger ones get 413.</summary>
    public int MaxPublishBodySize
    {
        get => maxPublishBodySize;
        set => maxPublishBodySize = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>How often an idle connection gets a heartbeat comment, so proxies keep it open (default 15 s).</summary>
    public TimeSpan HeartbeatInterval
    {
        get => heartbeat;
        set => heartbeat = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>
    /// How many events may wait for one slow connection (default 256). When it overflows, the server closes the
    /// connection; the app reconnects and gets <c>RealtimeReconnected</c>, so it can refetch.
    /// </summary>
    public int ConnectionBufferSize
    {
        get => bufferSize;
        set => bufferSize = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    internal string[]? Policies { get; private set; }

    internal bool Anonymous { get; private set; }

    internal Func<HttpContext, string?>? Partition { get; private set; }

    internal Func<ClaimsPrincipal, string?> UserId { get; private set; } = DefaultUserId;

    internal Func<HttpContext, bool>? Limiter { get; private set; }

    internal Func<HttpContext, RealtimeConnection, Task>? Connected { get; private set; }

    internal Dictionary<Type, RealtimePublishRule> Rules { get; } = new();

    internal Action<IServiceCollection>? AddBus { get; private set; }

    internal Func<IServiceProvider, IRealtimeBus>? Bus { get; private set; }

    internal IRealtimeServerTransport? Transport { get; private set; }

    /// <summary>
    /// Requires the policies (or, without any, an authenticated user) to connect and to publish. Every app must call
    /// this or <see cref="AllowAnonymous"/>; <c>MapRealtime</c> throws otherwise.
    /// </summary>
    /// <param name="policies">Authorization policy names.</param>
    public RealtimeServerOptions RequireAuthorization(params string[] policies)
    {
        Policies = policies ?? Array.Empty<string>();
        Anonymous = false;
        return this;
    }

    /// <summary>Lets anyone connect, signed in or not. Publishes still need <see cref="AllowClientPublish{T}"/>.</summary>
    public RealtimeServerOptions AllowAnonymous()
    {
        Anonymous = true;
        Policies = null;
        return this;
    }

    /// <summary>
    /// Partitions connections, for example by tenant: <c>o.PartitionBy(ctx =&gt; ctx.User.FindFirst("tenant")?.Value)</c>.
    /// Runs on the server when a connection opens and for each publish made while handling a request; a <c>null</c>
    /// partition refuses the connection (403). Every audience stays inside the sender's partition: only server code can
    /// cross with <c>Audience.Partition(id)</c> or <see cref="IRealtimePublisher.InPartition"/>. A user who signs in, out
    /// or switches tenant must reconnect (<c>RealtimeClient.Reconnect()</c> in the app).
    /// </summary>
    /// <param name="partition">The partition of a request, or <c>null</c> to refuse it.</param>
    public RealtimeServerOptions PartitionBy(Func<HttpContext, string?> partition)
    {
        Partition = partition ?? throw new ArgumentNullException(nameof(partition));
        return this;
    }

    /// <summary>The user ID that <c>Audience.User(id)</c> matches; by default the NameIdentifier claim, else the identity name, of a signed-in user.</summary>
    /// <param name="userId">Reads the ID, or <c>null</c> for none.</param>
    public RealtimeServerOptions UserIdFrom(Func<ClaimsPrincipal, string?> userId)
    {
        UserId = userId ?? throw new ArgumentNullException(nameof(userId));
        return this;
    }

    /// <summary>A rate limit for client publishes: return <c>false</c> to refuse one (429). For example a per-user token bucket.</summary>
    /// <param name="allow">Decides whether the request may publish now.</param>
    public RealtimeServerOptions LimitPublish(Func<HttpContext, bool> allow)
    {
        Limiter = allow ?? throw new ArgumentNullException(nameof(allow));
        return this;
    }

    /// <summary>Runs when a connection opens, before it gets events: for example to add it to groups (<see cref="IRealtimeGroups"/>).</summary>
    /// <param name="connected">The handler; the request's services are <see cref="HttpContext.RequestServices"/>.</param>
    public RealtimeServerOptions OnConnected(Func<HttpContext, RealtimeConnection, Task> connected)
    {
        Connected = connected ?? throw new ArgumentNullException(nameof(connected));
        return this;
    }

    /// <summary>
    /// Lets browser apps publish <typeparamref name="T"/> themselves (<c>RealtimeClient.PublishAsync</c>), to the
    /// <paramref name="audiences"/> kinds, when <paramref name="policy"/> allows the event. Without a rule for its type a
    /// client publish gets 403. Prefer a server function that publishes: it validates and stores the change too.
    /// </summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="audiences">The audiences a client may choose: <see cref="AudienceKinds.All"/>, <see cref="AudienceKinds.User"/> and <see cref="AudienceKinds.Group"/>; never <see cref="AudienceKinds.Partition"/>.</param>
    /// <param name="policy">Decides on each event, for example that the sender is in the group it writes to.</param>
    public RealtimeServerOptions AllowClientPublish<T>(AudienceKinds audiences, Func<RealtimePublishContext, T, bool> policy)
        where T : IRealtimeEvent
    {
        if (policy is null)
        {
            throw new ArgumentNullException(nameof(policy));
        }

        if ((audiences & AudienceKinds.Partition) != 0)
        {
            throw new ArgumentException("Clients cannot publish to another partition.", nameof(audiences));
        }

        Rules[typeof(T)] = new RealtimePublishRule(audiences, (context, value) => policy(context, (T)value));
        return this;
    }

    /// <summary>The backplane that carries events between server nodes; in memory (one node) by default.</summary>
    /// <param name="bus">The bus; the app does not dispose it.</param>
    public RealtimeServerOptions UseBus(IRealtimeBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        AddBus = null;
        Bus = _ => bus;
        return this;
    }

    /// <summary>
    /// The backplane that carries events between server nodes, as a singleton the app's services create: its constructor
    /// can ask for a connection or a logger, and the app disposes it.
    /// </summary>
    /// <typeparam name="TBus">The bus; registered unless the app has registered it already.</typeparam>
    public RealtimeServerOptions UseBus<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TBus>()
        where TBus : class, IRealtimeBus
    {
        AddBus = static services => services.TryAddSingleton<TBus>();
        Bus = static services => services.GetRequiredService<TBus>();
        return this;
    }

    /// <summary>
    /// The backplane that carries events between server nodes, created by <paramref name="create"/> from the app's
    /// services when it is first needed. The app disposes it.
    /// </summary>
    /// <param name="create">Creates the bus. Called once.</param>
    public RealtimeServerOptions UseBus(Func<IServiceProvider, IRealtimeBus> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        AddBus = services => services.TryAddSingleton(sp => new BusOwner(create(sp)));
        Bus = static services => services.GetRequiredService<BusOwner>().Bus;
        return this;
    }

    /// <summary>Server-Sent Events with POST publishes (the default).</summary>
    public RealtimeServerOptions UseSse()
    {
        Transport = null;
        return this;
    }

    /// <summary>Another transport, which maps its own endpoints under <see cref="Path"/>.</summary>
    /// <param name="transport">The transport.</param>
    [Experimental("NWUIEXP001")]
    public RealtimeServerOptions UseTransport(IRealtimeServerTransport transport)
    {
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        return this;
    }

    // Makes the container dispose a bus that a delegate created, without registering the bus as a service.
    private sealed class BusOwner(IRealtimeBus bus) : IAsyncDisposable, IDisposable
    {
        public IRealtimeBus Bus => bus;

        public void Dispose()
        {
            if (bus is IDisposable disposable)
            {
                disposable.Dispose();
            }
            else if (bus is IAsyncDisposable asyncDisposable)
            {
                asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        public ValueTask DisposeAsync()
        {
            if (bus is IAsyncDisposable asyncDisposable)
            {
                return asyncDisposable.DisposeAsync();
            }

            (bus as IDisposable)?.Dispose();
            return default;
        }
    }

    private static string? DefaultUserId(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true ? user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.Identity.Name : null;
}

internal sealed class RealtimePublishRule
{
    public RealtimePublishRule(AudienceKinds audiences, Func<RealtimePublishContext, object, bool> policy)
    {
        Audiences = audiences;
        Policy = policy;
    }

    public AudienceKinds Audiences { get; }

    public Func<RealtimePublishContext, object, bool> Policy { get; }
}

/// <summary>A client publish, as an <c>AllowClientPublish</c> policy sees it.</summary>
public sealed class RealtimePublishContext
{
    private readonly RealtimeHub hub;

    internal RealtimePublishContext(RealtimeHub hub, HttpContext httpContext, Audience audience, string? partition, string? connectionId)
    {
        this.hub = hub;
        HttpContext = httpContext;
        Audience = audience;
        Partition = partition;
        ConnectionId = connectionId;
    }

    /// <summary>The publish request.</summary>
    public HttpContext HttpContext { get; }

    /// <summary>The sender.</summary>
    public ClaimsPrincipal User => HttpContext.User;

    /// <summary>The audience the sender chose.</summary>
    public Audience Audience { get; }

    /// <summary>The sender's partition; <c>null</c> without <c>PartitionBy</c>.</summary>
    public string? Partition { get; }

    /// <summary>The sender's connection ID, if it sent one and it is connected to this node.</summary>
    public string? ConnectionId { get; }

    /// <summary>Whether the sender's connection is in <paramref name="group"/>, for example to allow writing to the groups it was added to.</summary>
    /// <param name="group">The group name.</param>
    public bool IsInGroup(string group) => ConnectionId is { } id && hub.Contains(id, group);
}
