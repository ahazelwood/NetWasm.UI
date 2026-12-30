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

    private static readonly RenderLocal<State> Shared = new(static () => new State());

    /// <summary>The running version, the name of its folder below <c>v/</c>; null in an app without versioned files.</summary>
    public static string? Current => Renderer.VersionHost?.CurrentVersion() is { Length: > 0 } version ? version : null;

    /// <summary>
    /// The running version's name, to show to people: the app's own (<c>NetWasmUIVersionName</c>, such as <c>2.4.1</c>), or
    /// else the same as <see cref="Current"/>. Null where <see cref="Current"/> is: <c>AppVersion.Name ?? "development"</c>.
    /// </summary>
    public static string? Name => Renderer.VersionHost?.VersionName() is { Length: > 0 } name ? name : null;

    /// <summary>Whether another version is online, as the last check found.</summary>
    public static IReadOnlySignal<bool> UpdateAvailable => Shared.Value.Available;

    /// <summary>
    /// Whether another version is online and the running one is no longer: its time (<c>NetWasmUIKeepVersionsDays</c>) is
    /// over, or none was kept. A page, view or worker that wasn't loaded yet may then fail to load.
    /// </summary>
    public static IReadOnlySignal<bool> UpdateRequired => Shared.Value.Required;

    /// <summary>
    /// Checks for another version now, each time the page becomes visible again, and every <paramref name="interval"/> if
    /// given, but never more than once a minute and never while the page is hidden. A check is one request for a file of
    /// some bytes. Call it while building a component or in an effect: it stops with it, or when the result is disposed.
    /// </summary>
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

        // The cleanup first: where there is nothing to clean up with, it throws, and nothing would stop a watch that runs already.
        var watch = new Subscription();
        Lifecycle.OnCleanup(watch.Dispose);
        watch.Stop = Renderer.VersionHost?.WatchVersion(milliseconds, Shared.Value.Set);
        return watch;
    }

    /// <summary>
    /// Asks now whether another version is online, and updates <see cref="UpdateAvailable"/> and <see cref="UpdateRequired"/>.
    /// Unlike <see cref="Watch"/> it always asks. False when the running version is online, and when it can't be told. For the retry of something that failed to load:
    /// <c>if (await AppVersion.CheckAsync()) AppVersion.Reload(); else error.Reset();</c>
    /// </summary>
    public static Task<bool> CheckAsync()
    {
        if (Renderer.VersionHost is not { } host)
        {
            return Task.FromResult(false);
        }

        // The host reports to the signals before the task ends. Without an await of its own, this adds about 1 KB less to an app.
        Shared.Value.Listen(host);
        return host.CheckVersionAsync();
    }

    /// <summary>Loads the page again, which gets the version that is online. Anything typed and not saved is lost.</summary>
    public static void Reload() => Renderer.VersionHost?.ReloadPage();

    /// <summary>
    /// <see cref="Reload"/> for an app that reloads by itself: only when a check found another version, and once per change
    /// of version in a tab, so a server that keeps sending the old page can't make it reload for ever. False when it didn't.
    /// </summary>
    public static bool TryAutoReload() => Renderer.VersionHost?.ReloadPageOnce() ?? false;

    /// <summary>Forgets what a check found, and the host. For TestRenderer, whose apps follow each other in one process.</summary>
    internal static void Reset() => Shared.Value.Clear();

    private sealed class State
    {
        public Signal<bool> Available { get; private set; } = new(false);

        public Signal<bool> Required { get; private set; } = new(false);

        private Action? listening;

        // For as long as the app runs: a check needs no watch.
        public void Listen(IVersionHost host) => listening ??= host.WatchVersion(-1, Set);

        // New signals, and no write to the old ones: that could run code of the app before.
        public void Clear()
        {
            Available = new(false);
            Required = new(false);
            listening = null;
        }

        // Together: one update, and an error in it can't keep the second from being set.
        public void Set(int found) => Scheduler.Batch(() =>
        {
            Available.Value = found > 0;
            Required.Value = found > 1;
        });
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
