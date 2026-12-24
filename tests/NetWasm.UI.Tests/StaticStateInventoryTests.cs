using System.Reflection;
using System.Runtime.CompilerServices;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Testing;

namespace NetWasm.UI.Tests;

/// <summary>
/// Guards per-render isolation on .NET (issue #194, designs/0002): every static field in the libraries a server render
/// runs is either immutable or classified below. A new mutable static (or a static readonly object that can change)
/// fails this test until it moves into <c>RenderState</c> (or a <see cref="RenderLocal{T}"/>) or is classified here.
/// </summary>
public class StaticStateInventoryTests
{
    // Field ("Type.field", nested types as Outer+Inner) and why it may be shared by concurrent renders.
    private static readonly Dictionary<string, string> Classified = new()
    {
        // Process-wide, immutable after initialization: keys, empty values, static delegates.
        ["FallbackSlot.checkRound"] = "immutable: cached delegate to a static method",
        ["FallbackSlot.queryHost"] = "immutable: cached delegate to a static method",
        ["Reactive.SuspenseRegistry.Key"] = "immutable: context key",
        ["Reactive.Timers.Real"] = "immutable: the real timer, a render's state starts with it",
        ["Routing.QueryValues.Empty"] = "immutable: empty value",
        ["Routing.RouteOutlet.PageKey"] = "immutable: context key",
        ["Routing.RouteParams.Empty"] = "immutable: empty value",
        ["Routing.RouteQuery.Empty"] = "immutable: empty value",
        ["Services.ProviderKey"] = "immutable: service key",
        ["TemplateRow.IsNumber"] = "immutable: marker object",
        ["TemplateRow.IsRemoved"] = "immutable: marker object",
        ["TemplateRuntime.Bools"] = "immutable: never written ({ false, true })",

        // Process-wide by design, safe across threads.
        ["Routing.RouteOutlet.TitleChanged"] = "process-wide: always Router.UpdateTitle, which reads the render's Router.Current",
        ["Routing.RouteTables.InUse"] = "process-wide: only ever a marker that some route table can change",
        ["KeptContent.Key"] = "immutable: context key",
        ["KeptHooks.Attach"] = "process-wide: always KeptContent.Attach, which reads the render's Scope.Current",
        ["KeptHooks.Shown"] = "process-wide: always KeptContent.IsShown, which only looks at the scope it is given",
        ["KeptHooks.Joined"] = "process-wide: always KeptContent.Joined on the outlet it is given",
        ["KeptHooks.Hold"] = "process-wide: always KeptContent.Hold, which only looks at the effect it is given",
        ["KeptHooks.Swap"] = "process-wide: always KeptPages.Swap on the outlet it is given",
        ["KeptHooks.Opened"] = "process-wide: always KeptPages.Opened on the outlet it is given",
        ["Routing.RoutePage.Key"] = "immutable: context key",
        ["KeptHooks.Cleared"] = "process-wide: always KeptPages.Clear on the outlet it is given",
        ["Routing.Router.SameLinkNavigated"] = "process-wide: always Router.ReloadIfSameLink, which takes the render's router",
        ["Routing.Router.ReloadCommitted"] = "process-wide: always Router.Rebuild on the router it is given",
        ["Dom.Renderer.scrollToUsed"] = "process-wide: set before the app's first scroll op, to tell the browser host (a browser process's only host), and cleared with it by Renderer.Reset; other hosts have nothing to load",
        ["Dom.Renderer.scrollPositionUsed"] = "process-wide: set once the app reads a scroll position, to tell the browser host (a browser process's only host); other hosts have nothing to load",
        ["Dom.Renderer.resizeRectsUsed"] = "process-wide: set once the app observes a size, to tell the browser host (a browser process's only host); other hosts have nothing to load",
        ["Template.nextId"] = "process-wide: template identity, taken with Interlocked.Increment",
        ["RenderState.Standalone"] = "process-wide: the state outside server renders (browser, tests, console)",
        ["RenderState.current"] = "per thread: the render bound by SerialContext",
        ["RenderState.pool"] = "process-wide: cleared states no render uses, taken and given back with Interlocked, grown to the permit limit (see RenderIsolationTests)",
        ["RenderState.poolGrowth"] = "process-wide: lock that serializes growing the pool",
        ["RenderState.flowing"] = "per async flow: AsyncLocal marker of the render whose code started it, so escaped UI work throws",
        ["Primitives.DismissLayer.Shared"] = "per render: a RenderLocal",
        ["Server.HtmlDomHost.Parsed"] = "process-wide cache under a lock, keyed by template markup",
        ["Server.ServerRenderer.Gate"] = "process-wide: the gate of direct RenderAsync calls (MapNetWasmUI uses a limit per app instead)",
        ["Server.ServerRenderer.HydrateScript"] = "process-wide: Lazy, thread-safe, an embedded resource",
        ["Server.ServerRenderer.CollectCleanupError"] = "immutable: cached delegate to a static method",
        ["Server.ServerRenderer.cleanupErrors"] = "per thread: [ThreadStatic], set and taken within one synchronous App.Unmount",

        // Browser only: DevReload (NwUi.Browser, Debug builds) is what sets Tracker; never set on a server.
        ["Reactive.DevState.Tracker"] = "browser only (dev reload)",
        ["Reactive.DevState.entries"] = "browser only (dev reload)",
        ["Reactive.DevState.entryCount"] = "browser only (dev reload)",
        ["Reactive.DevState.next"] = "browser only (dev reload)",
        ["Reactive.DevState.saved"] = "browser only (dev reload)",
        ["Reactive.DevState.savedCount"] = "browser only (dev reload)",
        ["Reactive.DevState.savedCursor"] = "browser only (dev reload)",
        ["DomEvent.ThrowWhenStale"] = "browser only (dev reload): set once by DevReload.Install in Debug builds",
        ["NetWasmApplication.running"] = "browser only: one NetWasmApplication per Wasm instance; server renders take services from ServerRenderOptions",

        // Test infrastructure (NwUi.Testing).
        ["Testing.FakeDomHost+FakeNode.VoidTags"] = "testing: immutable after initialization",
        ["Testing.FakeTemplate.VoidTags"] = "testing: immutable after initialization",
        ["Testing.TestRenderer.Gate"] = "testing: one TestRenderer at a time on the standalone state",
        ["Testing.TestRenderer.GateTimeout"] = "testing: immutable",

        // Lazy views: a test hook, compiled out of NetWasm builds; null everywhere else.
        ["LazyLoading.Loader"] = "testing: a stand-in piece loader that only tests set (absent in NetWasm builds)",
    };

    private static IEnumerable<Assembly> Assemblies =>
    [
        typeof(Component).Assembly,
        typeof(Dialog).Assembly,
        typeof(ServerRenderer).Assembly,
        typeof(TestRenderer).Assembly,
    ];

    [Fact]
    public void Every_static_field_is_immutable_or_classified()
    {
        var unclassified = Fields().Where(f => !Immutable(f)).Select(Name).Where(n => !Classified.ContainsKey(n)).Order(StringComparer.Ordinal).ToList();

        Assert.True(unclassified.Count == 0, "Unclassified static state (move it into RenderState or classify it):\n" + string.Join("\n", unclassified));
    }

    [Fact]
    public void Every_classified_field_still_exists()
    {
        var names = Fields().Select(Name).ToHashSet();

        Assert.DoesNotContain(Classified.Keys, k => !names.Contains(k));
    }

    private static IEnumerable<FieldInfo> Fields() =>
        Assemblies.SelectMany(a => a.GetTypes())
            // The code coverage collector adds a type of its own, with static fields, to each assembly it measures.
            .Where(t => t.Namespace?.StartsWith("Microsoft.CodeCoverage", StringComparison.Ordinal) != true)
            .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute)) && !t.Name.StartsWith('<'))
            .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(f => !f.IsLiteral);

    // A readonly field of a type with no mutable state: a primitive, enum, string, Type or context key.
    private static bool Immutable(FieldInfo field) =>
        field.IsInitOnly && (field.FieldType.IsPrimitive || field.FieldType.IsEnum || field.FieldType == typeof(string) || field.FieldType == typeof(Type)
            || (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(Context<>)));

    private static string Name(FieldInfo field) => field.DeclaringType!.FullName!.Replace("NetWasm.UI.", "", StringComparison.Ordinal) + "." + field.Name;
}
