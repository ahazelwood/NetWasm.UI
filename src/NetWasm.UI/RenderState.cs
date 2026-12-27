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

    // The render whose code runs in this execution context (set by NwUi.Server's SerialContext): it flows into
    // continuations and Task.Run, so UI work that escapes the render's context is rejected (see Current).
    private static readonly AsyncLocal<RenderToken?> flowing = new();

    // Cleared states no render uses, given to the next renders (see Rent and Return); a slot is taken and filled with
    // Interlocked.Exchange. Slots only hold states renders gave back, so an idle process keeps as many as it ran at
    // once. NwUi.AspNetCore grows it to the renders its limiter admits at once (see EnsurePoolCapacity).
    private static RenderState?[] pool = new RenderState?[DefaultPoolSize];

    private static readonly object poolGrowth = new();

    /// <summary>The pool's size until a render endpoint asks for more (the serial <c>RenderAsync</c> needs one).</summary>
    internal const int DefaultPoolSize = 8;

    /// <summary>The largest pool <see cref="EnsurePoolCapacity"/> makes, whatever the permit limit.</summary>
    internal const int MaxPoolSize = 256;

    /// <summary>How many cleared states the pool can keep.</summary>
    internal static int PoolCapacity => Volatile.Read(ref pool).Length;

    /// <summary>The state used outside server renders.</summary>
    internal static readonly RenderState Standalone = new(render: false);

    internal RenderState()
        : this(render: true)
    {
    }

    private RenderState(bool render) => Token = render ? new RenderToken() : null;

    /// <summary>
    /// The state of the render bound to this thread, or <see cref="Standalone"/>. Code a render started outside its
    /// context (<c>Task.Run</c>, an await with <c>ConfigureAwait(false)</c>) has neither: it throws rather than use the
    /// standalone state.
    /// </summary>
    internal static RenderState Current => current ?? Unbound();

    /// <summary>The ownership token of the render bound to this thread; null outside a render.</summary>
    internal static RenderToken? CurrentToken => current is { } state ? state.Token : Unbound().Token;

    /// <summary>Whether a server render is bound to this thread.</summary>
    internal static bool InRender => current is not null;

    private static RenderState Unbound() => flowing.Value is null ? Standalone : throw Escaped();

    /// <summary>Marks the execution context as running render <paramref name="token"/>'s code; returns the previous mark.</summary>
    internal static RenderToken? Flow(RenderToken? token)
    {
        var previous = flowing.Value;
        if (previous != token)
        {
            flowing.Value = token;
        }

        return previous;
    }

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
    internal Exception? UndoError;
    internal bool Undoing;
    internal Exception? ToldError;
    internal Action<Exception>? GlobalErrorHandler;

    // Where ErrorHandling.Unobserved sends this render's errors, called with UnobservedErrorTarget: the host's logger
    // (NwUi.AspNetCore); null for stderr. A static callback and a target rather than a closure, so a host that sets one
    // on every request allocates nothing for errors that almost never happen.
    internal Action<object, Exception>? UnobservedError;
    internal object? UnobservedErrorTarget;

    // What App.Unmount threw after the render (NwUi.Server reports it once the render is done).
    internal Exception? CleanupError;
    internal Action<int, Action> Schedule = Timers.Real;
    internal Scope? Mounting;
    internal Action<Scope?>? Reran;
    internal int NextId;
    internal Router? Router;
    internal KeptContent? KeptFirst;
    internal readonly Queue<Effect> KeptEffects = new();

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
    /// A state for a new render: one a finished render gave back (see <see cref="Return"/>), whose buffers and tables
    /// keep their capacity, as the global state of the other builds does across renders; else a new one.
    /// </summary>
    internal static RenderState Rent()
    {
        var slots = Volatile.Read(ref pool);
        var i = ScanStart(slots.Length);
        for (var n = 0; n < slots.Length; n++, i = i + 1 == slots.Length ? 0 : i + 1)
        {
            if (Volatile.Read(ref slots[i]) is not null && Interlocked.Exchange(ref slots[i], null) is { } state)
            {
                return state;
            }
        }

        return new RenderState();
    }

    // Where Rent and Return start scanning: a slot picked from the current processor, eight slots (a cache line of
    // references) apart, so concurrent renders on different cores neither fight over the first slots nor walk the same
    // lines (docs/benchmarks.md, "SsrBench pool"). The scan wraps around, so every slot is still tried.
    private static int ScanStart(int length) => Thread.GetCurrentProcessorId() * 8 % length;

    /// <summary>
    /// Lets the pool keep at least <paramref name="capacity"/> states (at most <see cref="MaxPoolSize"/>), so that many
    /// concurrent renders reuse states instead of allocating them; it never shrinks. A state given back to the old
    /// pool while it grows is left to the GC.
    /// </summary>
    internal static void EnsurePoolCapacity(int capacity)
    {
        capacity = Math.Min(capacity, MaxPoolSize);
        if (capacity <= PoolCapacity)
        {
            return;
        }

        lock (poolGrowth)
        {
            var old = pool;
            if (capacity <= old.Length)
            {
                return;
            }

            var grown = new RenderState?[capacity];
            for (var i = 0; i < old.Length; i++)
            {
                grown[i] = Interlocked.Exchange(ref old[i], null);
            }

            Volatile.Write(ref pool, grown);
        }
    }

    /// <summary>
    /// Gives back the state of a render none of whose code can run any more (its <c>SerialContext</c> has closed,
    /// and nothing else binds the state). Everything is cleared as in a new state, with a new <see cref="Token"/>, so
    /// nothing reaches the next render; references that may have escaped (the transfer state, the router, the host,
    /// <see cref="RenderLocal{T}"/> values) are dropped rather than cleared. <c>RenderIsolationTests</c> compares a
    /// cleared state with a new one. When the pool is full the state is left to the GC.
    /// </summary>
    internal static void Return(RenderState state)
    {
        if (state.Token is null)
        {
            throw new InvalidOperationException("The standalone state is not a render's.");
        }

        state.Clear();
        var slots = Volatile.Read(ref pool);
        var i = ScanStart(slots.Length);
        for (var n = 0; n < slots.Length; n++, i = i + 1 == slots.Length ? 0 : i + 1)
        {
            if (Volatile.Read(ref slots[i]) is null && Interlocked.CompareExchange(ref slots[i], state, null) is null)
            {
                return;
            }
        }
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
        scheduler.Drain = 0;
        scheduler.Guard = 0;
        scheduler.Running = null;
        scheduler.Wakes = null;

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
        Transfer.Mounted = false;

        // Each use of the state advances the generation, so a load of the last render never counts in the next.
        Server.Active = false;
        Server.PendingLoads = 0;
        Server.InFlight = 0;
        Server.Idle = null;
        if (++Server.Generation == -1)
        {
            Server.Generation = 0;
        }

        Mounted.Clear();
        KeptFirst = null;
        KeptEffects.Clear();
        PendingError = null;
        UndoError = null;
        Undoing = false;
        ToldError = null;
        GlobalErrorHandler = null;
        UnobservedError = null;
        UnobservedErrorTarget = null;
        CleanupError = null;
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

    /// <summary>The error for UI work that a render started outside its context.</summary>
    internal static InvalidOperationException Escaped() => new(
        "A server render's UI code ran outside the render (from Task.Run, a timer, or after an await with " +
        "ConfigureAwait(false)). Renders run concurrently on the server, so read and write signals and other UI state " +
        "only in the component's own code and continuations; do the work in the background and return its result " +
        "(for example from a Resource fetcher). See docs/ssr.md, \"State ownership\".");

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
