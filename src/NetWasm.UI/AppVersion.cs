using System;
using System.Threading.Tasks;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Tells a running app that another version of it is online, in an app published with <c>NetWasmUIVersionedFiles</c>:
/// <code>
/// AppVersion.Watch();
/// return Div(When(() => AppVersion.UpdateAvailable.Value,
///     () => Button("New version. Reload", OnClick(AppVersion.Reload))));
/// </code>
/// </summary>
/// <remarks>
/// Another version, not a newer one: after a rollback it is the earlier one. A check that fails (offline, an error, an
/// unexpected answer) changes nothing. Nothing reloads unless the app asks for it. On the dev server, in an app without
/// versioned files and in a server render there is no version, and nothing is ever available.
/// </remarks>
public static class AppVersion
{
    private const int ShortestInterval = 60_000;

#if NWUI_ISOLATED
    private static readonly RenderLocal<State> Shared = new(static () => new State());

    private static State Checks => Shared.Value;
#else
    // One app, so a field is enough and smaller. A server render in Wasm has no version host, so nothing ever changes it there.
    private static State? checks;

    private static State Checks => checks ??= new State();
#endif

    /// <summary>The running version, the name of its folder below <c>v/</c>; null in an app without versioned files.</summary>
    public static string? Current => Renderer.VersionHost?.CurrentVersion() is { Length: > 0 } version ? version : null;

    /// <summary>
    /// The running version's name, to show to people: the app's own (<c>NetWasmUIVersionName</c>, such as <c>2.4.1</c>), or
    /// else the same as <see cref="Current"/>. Null where <see cref="Current"/> is: <c>AppVersion.Name ?? "development"</c>.
    /// </summary>
    public static string? Name => Renderer.VersionHost?.VersionName() is { Length: > 0 } name ? name : null;

    /// <summary>Whether another version is online, as the last check found.</summary>
    public static IReadOnlySignal<bool> UpdateAvailable => Checks.Available;

    /// <summary>
    /// Whether another version is online and the running one is no longer: a later publish removed it
    /// (<c>NetWasmUIKeepVersionsDays</c>, <c>NetWasmUIKeepVersionsMax</c>), or none was kept. A page, view or worker that
    /// wasn't loaded yet may then fail to load.
    /// </summary>
    public static IReadOnlySignal<bool> UpdateRequired => Checks.Required;

    /// <summary>
    /// Checks for another version now, each time the page becomes visible again, and every <paramref name="interval"/> if
    /// given, but never more than once a minute and never while the page is hidden. A check is one request for a file of
    /// some bytes. Call it while building a component: it stops with that component or branch, or when the
    /// result is disposed.
    /// </summary>
    /// <exception cref="InvalidOperationException">No component is being built, so nothing would stop it.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="interval"/> is under a minute, or over 24 days.</exception>
    public static IDisposable Watch(TimeSpan? interval = null)
    {
        var milliseconds = 0;
        if (interval is { } every)
        {
            // Upper bound: a browser timer counts in 32 bits, and a longer one would fire at once, over and over.
            if (every.TotalMilliseconds < ShortestInterval || every.TotalMilliseconds > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(interval), "The interval must be between a minute and 24 days.");
            }

            milliseconds = (int)every.TotalMilliseconds;
        }

        // Before it starts: nothing would stop a watch that runs already. The scope itself and not OnCleanup, which also works in
        // an effect and so brings the code for those cleanups into the app.
        var scope = Tracker.CurrentOwner ?? throw new InvalidOperationException("Call AppVersion.Watch while building a component.");
        var watch = new Subscription { Stop = Renderer.VersionHost?.WatchVersion(milliseconds, Checks.Answer) };
        scope.Register(watch);
        return watch;
    }

    /// <summary>
    /// Asks now whether another version is online, and updates <see cref="UpdateAvailable"/> and <see cref="UpdateRequired"/>.
    /// Unlike <see cref="Watch"/> it always asks. False when the running version is online, and when it can't be told. To retry
    /// something that failed to load, use <see cref="ReloadOr"/>: an <c>await</c> of this adds about 2 KB to an app with no other.
    /// </summary>
    public static Task<bool> CheckAsync()
    {
        if (Renderer.VersionHost is not { } host)
        {
            return Task.FromResult(false);
        }

        // The host reports to the signals before the task ends. Without an await of its own, this adds about 1 KB less to an app.
        Checks.Listen(host);
        return host.CheckVersionAsync();
    }

    /// <summary>
    /// Asks now, as <see cref="CheckAsync"/> does, and then loads the page again if another version is online, or else calls
    /// <paramref name="otherwise"/>. For the retry of something that failed to load:
    /// <c>OnClick(() => AppVersion.ReloadOr(error.Reset))</c>
    /// </summary>
    /// <remarks>
    /// Only from an event such as a click: unlike <see cref="TryAutoReload"/>, nothing limits how often it reloads. The answer
    /// can take 30 seconds. If the component or branch that asked is gone by then, nothing happens, so a user who went on
    /// loses nothing. An exception in <paramref name="otherwise"/> goes to the error boundary around that component.
    /// </remarks>
    public static void ReloadOr(Action otherwise)
    {
        if (otherwise is null)
        {
            throw new ArgumentNullException(nameof(otherwise));
        }

        if (Renderer.VersionHost is not { } host)
        {
            otherwise();
            return;
        }

        var state = Checks;
        state.Listen(host);
        state.Wait(otherwise);
        host.AskVersion();
    }

    /// <summary>Loads the page again, which gets the version that is online. Anything typed and not saved is lost.</summary>
    public static void Reload() => Renderer.VersionHost?.ReloadPage();

    /// <summary>
    /// <see cref="Reload"/> for an app that reloads by itself: only when a check found another version, and once per change
    /// of version in a tab, so a server that keeps sending the old page can't make it reload for ever. False when it didn't.
    /// </summary>
    public static bool TryAutoReload() => Renderer.VersionHost?.ReloadPageOnce() ?? false;

    /// <summary>Forgets what a check found, and the host. For TestRenderer, whose apps follow each other in one process.</summary>
    internal static void Reset() => Checks.Clear();

    private sealed class State
    {
        private Action? listening;
        private Waiting? waiting;

        public Signal<bool> Available { get; private set; } = new(false);

        public Signal<bool> Required { get; private set; } = new(false);

        // For as long as the app runs: a check needs no watch.
        public void Listen(IVersionHost host) => listening ??= host.WatchVersion(-1, Answer);

        /// <summary>Calls <paramref name="otherwise"/> after the next answer, unless that one loads the page again.</summary>
        // It picks its scope as Scheduler.AfterFlush does.
        public void Wait(Action otherwise) =>
            waiting = new Waiting(otherwise, Tracker.CurrentOwner ?? (Tracker.Current as Effect)?.Owner ?? Tracker.HandlerOwner, waiting);

        // New signals, and no write to the old ones: that could run code of the app before.
        public void Clear()
        {
            Available = new(false);
            Required = new(false);
            listening = null;
            waiting = null;
        }

        /// <summary>What a check found: see <see cref="IVersionHost.WatchVersion"/>.</summary>
        public void Answer(int found)
        {
            var next = waiting;
            waiting = null;
            // One update: an error in it can't keep the second signal from being set, or a retry waiting.
            Scheduler.BeginBatch();
            try
            {
                if (found >= 0)
                {
                    Available.Value = found > 0;
                    Required.Value = found > 1;
                }

                for (; next is not null; next = next.Next)
                {
                    var owner = next.Owner;
                    if (owner?.Live != owner)
                    {
                        continue;
                    }

                    if (found > 0)
                    {
                        Reload();
                        return;
                    }

                    // An exception goes to the boundary there, and the others still get their turn.
                    Lifecycle.Invoke(next.Otherwise, owner);
                }
            }
            finally
            {
                Scheduler.EndBatch();
            }
        }
    }

    // A list of its own and not a combined delegate: the first of those in an app makes the calls of all its delegates larger.
    private sealed class Waiting(Action otherwise, Scope? owner, Waiting? next)
    {
        public Action Otherwise => otherwise;

        public Scope? Owner => owner;

        public Waiting? Next => next;
    }

    // A type of its own around the host's action: a call of any IDisposable's Dispose here would bring every such method of the
    // app into one more place.
    private sealed class Subscription : IDisposable
    {
        public Action? Stop { get; set; }

        public void Dispose()
        {
            var stop = Stop;
            Stop = null;
            stop?.Invoke();
        }
    }
}
