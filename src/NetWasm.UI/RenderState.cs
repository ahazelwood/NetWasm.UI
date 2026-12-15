#if NWUI_ISOLATED
using System;
using System.Collections.Generic;
using System.Threading;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;

namespace NetWasm.UI;

/// <summary>
/// The runtime state of one server render, in NwUi's .NET build only (designs/0002): renderer, scheduler, tracking,
/// router, ids, transfer state and so on, grouped by subsystem. NwUi.Server binds a new one to the thread around each
/// synchronous part of a render (see <see cref="Enter"/>); outside a render, the process-wide <see cref="Standalone"/>
/// state is used (standalone reactivity, <c>TestRenderer</c>), and starting or ending a render never touches it.
/// </summary>
/// <remarks>
/// The browser and WASI build (<c>net10.0-netwasm</c>) and <c>netstandard2.1</c> keep plain static fields: each
/// subsystem declares its fields twice, as a static field there and in its <c>State</c> class here, behind a static
/// property of the same name, so the code that uses them is the same. <c>StaticStateInventoryTests</c> fails for a
/// static field that is not classified.
/// </remarks>
internal sealed class RenderState
{
    [ThreadStatic]
    private static RenderState? current;

    // The state the last render gave back (see Return). One is enough while renders run one at a time.
    private static RenderState? spare;

    /// <summary>The state used outside server renders.</summary>
    internal static readonly RenderState Standalone = new(render: false);

    internal RenderState()
        : this(render: true)
    {
    }

    private RenderState(bool render) => Token = render ? new RenderToken() : null;

    /// <summary>The state of the render bound to this thread, or <see cref="Standalone"/>.</summary>
    internal static RenderState Current => current ?? Standalone;

    /// <summary>The ownership token of the render bound to this thread; null outside a render.</summary>
    internal static RenderToken? CurrentToken => current?.Token;

    /// <summary>Whether a server render is bound to this thread.</summary>
    internal static bool InRender => current is not null;

    /// <summary>
    /// What signals created or first used in this render are bound to (see <see cref="Signal{T}"/>). A separate small
    /// object, so a signal that outlives the render does not keep the render's state alive; a new one for every render
    /// that uses this state (see <see cref="Return"/>). Null for <see cref="Standalone"/>.
    /// </summary>
    internal RenderToken? Token;

    // Tracker's fields, flattened: they are read on every signal read.
    internal Computation? TrackerCurrent;
    internal Scope? TrackerCurrentOwner;
    internal Scope? TrackerHandlerOwner;
    internal int TrackerPendingSettles;

    internal readonly Scheduler.State Scheduler = new();
    internal readonly Renderer.State Renderer = new();
    internal readonly FallbackSlot.State FallbackSlots = new();
    internal readonly TransferState.State Transfer = new();
    internal readonly ServerRendering.State Server = new();
    internal readonly List<App.MountedRoot> Mounted = new();
    internal Exception? PendingError;
    internal Action<Exception>? GlobalErrorHandler;
    internal Action<int, Action> Schedule = Timers.Real;
    internal Scope? Mounting;
    internal Action<Scope?>? Reran;
    internal int NextId;
    internal Router? Router;

    // RenderLocal values (UI environment state of component libraries), created on first use.
    private Dictionary<object, object>? locals;

    /// <summary>Binds <paramref name="state"/> to this thread; returns what to pass to <see cref="Exit"/>.</summary>
    internal static RenderState? Enter(RenderState state)
    {
        var previous = current;
        current = state;
        return previous;
    }

    /// <summary>Restores the binding <see cref="Enter"/> replaced.</summary>
    internal static void Exit(RenderState? previous) => current = previous;

    /// <summary>
    /// A state for a new render: the one the last render gave back (see <see cref="Return"/>), whose buffers and tables
    /// keep their capacity, as the global state of the other builds does across renders; else a new one.
    /// </summary>
    internal static RenderState Rent() => Interlocked.Exchange(ref spare, null) ?? new RenderState();

    /// <summary>
    /// Gives back the state of a render none of whose code can run any more (its <c>SerialContext</c> loop has ended,
    /// and nothing else binds the state). Everything is cleared as in a new state, with a new <see cref="Token"/>, so
    /// nothing reaches the next render; references that may have escaped (the transfer state, the router, the host,
    /// <see cref="RenderLocal{T}"/> values) are dropped rather than cleared. <c>RenderIsolationTests</c> compares a
    /// cleared state with a new one.
    /// </summary>
    internal static void Return(RenderState state)
    {
        if (state.Token is null)
        {
            throw new InvalidOperationException("The standalone state is not a render's.");
        }

        state.Clear();
        Volatile.Write(ref spare, state);
    }

    internal void Clear()
    {
        Token = new RenderToken();
        TrackerCurrent = null;
        TrackerCurrentOwner = null;
        TrackerHandlerOwner = null;
        TrackerPendingSettles = 0;

        var scheduler = Scheduler;
        scheduler.Queue.Clear();
        scheduler.AfterFlush.Clear();
        scheduler.Flushed.Clear();
        Array.Clear(scheduler.First, 0, scheduler.First.Length);
        scheduler.Depth = 0;
        scheduler.FlushDepth = 0;
        scheduler.Flushing = false;
        scheduler.FlushRequested = false;
        scheduler.DrainingAfterFlush = false;
        scheduler.Settling = false;

        var renderer = Renderer;
        renderer.Host = null;
        renderer.Batch.Clear();
        renderer.Handlers.Clear();
        renderer.NextNodeId = 1;
        renderer.FreeNodeIds.Clear();
        renderer.FreeNodeBlocks.Clear();
        renderer.NextHandlerId = 1;
        Array.Clear(renderer.Rows, 0, renderer.Rows.Length);
        Array.Clear(renderer.Defined, 0, renderer.Defined.Length);
        renderer.FlushCount = 0;
        renderer.BindingUsed = false;

        // A fallback region of the last render is not live in the next (-1 marks a disposed region).
        if (++renderer.Generation == -1)
        {
            renderer.Generation = 0;
        }

        var slots = FallbackSlots;
        slots.Live = 0;
        slots.LiveGeneration = -1;
        slots.Pending.Clear();
        slots.Batch.Clear();
        Array.Clear(slots.Anchors, 0, slots.Anchors.Length);
        Array.Clear(slots.Answers, 0, slots.Answers.Length);
        slots.BatchCount = 0;
        slots.RoundQueued = false;
        slots.Queried = false;

        Transfer.Incoming = null;
        Transfer.Outgoing = null;
        Transfer.Loaded = false;

        // Server.Generation is kept: each render advances it, so a load of the last render never counts in the next.
        Server.Active = false;
        Server.PendingLoads = 0;
        Server.Idle = null;

        Mounted.Clear();
        PendingError = null;
        GlobalErrorHandler = null;
        Schedule = Timers.Real;
        Mounting = null;
        Reran = null;
        NextId = 0;
        Router = null;
        locals = null;
    }

    internal T Local<T>(RenderLocal<T> key, Func<T> create)
        where T : class
    {
        locals ??= new Dictionary<object, object>();
        if (!locals.TryGetValue(key, out var value))
        {
            value = create() ?? throw new InvalidOperationException("A RenderLocal factory returned null.");
            locals.Add(key, value);
        }

        return (T)value;
    }

    /// <summary>The error for a signal used by a render that does not own it.</summary>
    internal static InvalidOperationException CrossRender() => new(
        "This Signal belongs to another server render. A signal in a static field (or another object shared across " +
        "requests) would show one user's state to another. Keep per-request state in a store: create the signal in the " +
        "component, or in a class the render's services provide (ServerRenderOptions.Services, an ASP.NET Core scoped " +
        "service), and Inject it. See docs/ssr.md, \"State ownership\".");
}

/// <summary>The ownership token of one server render (see <see cref="RenderState.Token"/>).</summary>
internal sealed class RenderToken
{
}
#endif
