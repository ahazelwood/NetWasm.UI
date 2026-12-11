using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

[CollectionDefinition(nameof(PerformanceGuardTests), DisableParallelization = true)]
public sealed class PerformanceGuardCollection;

/// <summary>
/// Deterministic performance guards (see CONTRIBUTING.md, "Performance guards"): the exact render ops, scheduler
/// flushes and managed allocations of typical updates. A failure means a change made a hot path do more work; if that
/// is intended, update the expected value in the same pull request and say why.
/// </summary>
[Collection(nameof(PerformanceGuardTests))]
public sealed class PerformanceGuardTests : RendererTest
{
    private int flushes;

    public PerformanceGuardTests() => Scheduler.Flushed += () => flushes++;

    // ---- render ops ----

    [Fact]
    public void Ops_mount_and_update_of_components_with_splatted_attributes()
    {
        var big = new Signal<bool>(false);
        var buttons = new Content[100];
        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i] = i % 2 == 0
                ? new StyledSplat { Attributes = [Attr("id", "b" + i), Attr("title", "t")] }
                : new StyledSplat { Attributes = [Class(() => big.Value ? "big" : null)] };
        }

        App.Mount(new Lambda(() => Div(buttons)), "#app");

        // Half write id and title, half their reactive class joined with the static "btn" (#71: no extra writes).
        AssertOps("AppendChild x100, CloneTemplate x100, CreateElement x1, DefineTemplate x1, Mount x1, SetAttribute x150", "mount");

        Update(() => big.Value = true);
        AssertOps("SetAttribute x50", "update");

        Update(() => big.Value = false);
        AssertOps("SetAttribute x50", "update back");
    }

    [Fact]
    public void Ops_keyed_list_update()
    {
        var items = new Signal<IReadOnlyList<int>>(Range(0, 10));
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(i.ToString())))), "#app");
        AssertOps("AppendChild x11, CreateAnchor x1, CreateElement x11, CreateText x10, InsertBefore x10, Mount x1", "mount");

        Update(() => items.Value = Range(0, 11));
        AssertOps("AppendChild x1, CreateElement x1, CreateText x1, InsertBefore x1", "append one");

        Update(() => items.Value = [0, 9, 2, 3, 4, 5, 6, 7, 8, 1, 10]);
        AssertOps("InsertBefore x2", "swap two");

        Update(() => items.Value = [0, 9, 2, 3, 5, 6, 7, 8, 1, 10]);
        AssertOps("Release x2, Remove x1", "remove one");

        Update(() => items.Value = [0, 9, 2, 3, 5, 6, 7, 8, 1, 10]);
        AssertOps("", "same keys");
        Assert.Equal("<ul><li>0</li><li>9</li><li>2</li><li>3</li><li>5</li><li>6</li><li>7</li><li>8</li><li>1</li><li>10</li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void Ops_keyed_template_rows_update_and_selection()
    {
        var view = new RowEvents();
        App.Mount(view, "#app");
        Update(() => view.Entries.Value = Entries(0, 100));
        AssertOps("AddListener x100, CloneTemplate x100, DefineTemplate x1, InsertBefore x100, SetAttribute x101, SetText x100, TemplateListener x3", "first rows");

        Update(() => view.Entries.Value = Entries(0, 101));
        AssertOps("AddListener x1, CloneTemplate x1, InsertBefore x1, SetAttribute x1, SetText x1", "append one");

        // Entry 0 starts selected (Picked is 0): one row loses its class, one gets it.
        Update(() => view.Picked.Value = 5);
        AssertOps("RemoveAttribute x1, SetAttribute x1", "select");

        Update(() => view.Picked.Value = 6);
        AssertOps("RemoveAttribute x1, SetAttribute x1", "move selection");
    }

    [Fact]
    public void Ops_conditional_toggle()
    {
        var visible = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => visible.Value, () => Span(Class("on"), "on"), () => Em("off")))), "#app");
                AssertOps("AppendChild x2, CreateAnchor x1, CreateElement x2, CreateText x1, InsertBefore x1, Mount x1, SetAttribute x1", "mount");

        Update(() => visible.Value = false);
        AssertOps("AppendChild x1, CreateElement x1, CreateText x1, InsertBefore x1, Release x2, Remove x1", "hide");

        Update(() => visible.Value = true);
        AssertOps("AppendChild x1, CreateElement x1, CreateText x1, InsertBefore x1, Release x2, Remove x1, SetAttribute x1", "show");
    }

    [Fact]
    public void Ops_and_flushes_of_an_effect_with_a_cleanup()
    {
        var value = new Signal<int>(0);
        var cleanups = 0;
        App.Mount(new Lambda(() =>
        {
            _ = new Effect(() =>
            {
                _ = value.Value;
                Lifecycle.OnCleanup(() => cleanups++);
            });
            return Div(Class(() => "c" + value.Value));
        }), "#app");
        AssertOps("CreateElement x1, Mount x1, SetAttribute x1", "mount");

        Update(() => value.Value = 1);
        AssertOps("SetAttribute x1", "update");
        Assert.Equal(1, cleanups);
    }

    // ---- scheduler ----

    [Fact]
    public void One_flush_per_update_of_an_effect_with_a_cleanup()
    {
        var value = new Signal<int>(0);
        var cleanups = 0;
        _ = new Effect(() =>
        {
            _ = value.Value;
            Lifecycle.OnCleanup(() => cleanups++);
        });

        for (var i = 1; i <= 10; i++)
        {
            flushes = 0;
            value.Value = i;
            Assert.Equal(1, flushes);
        }

        Assert.Equal(10, cleanups);
    }

    [Fact]
    public void One_flush_and_one_batch_per_event()
    {
        var view = new Clicker();
        App.Mount(view, "#app");
        var button = Dom.Query("button")!;

        for (var i = 0; i < 5; i++)
        {
            flushes = 0;
            var batches = Dom.BatchCount;
            Fire(button, "click");
            Assert.Equal(1, flushes);
            Assert.Equal(batches + 1, Dom.BatchCount);
        }
    }

    // ---- allocations ----

    // 100 slot fallback regions whose content all re-run an effect in one update (an attribute flips, so each region is
    // marked and checked).
    private static Node FallbackRegions(Signal<int> tick)
    {
        var labels = new string[] { "a", "b" };
        var regions = new Content[100];
        for (var i = 0; i < regions.Length; i++)
        {
            regions[i] = TemplateRuntime.RenderOr(
                new Slot(() => El("b", Class(() => labels[tick.Value & 1]))), () => Span("Untitled"));
        }

        return Div(regions);
    }

    [Fact]
    public void One_host_read_per_update_that_changes_many_slot_fallback_regions()
    {
        var tick = new Signal<int>(0);
        App.Mount(new Lambda(() => FallbackRegions(tick)), "#app");
        var reads = Dom.Reads;
        flushes = 0;

        tick.Value = 1;

        // The update, then one check round for all 100 regions (it was one host call and one flush per region).
        Assert.Equal(reads + 1, Dom.Reads);
        Assert.Equal(2, flushes);
        Assert.Empty(Dom.QueryAll("span", _ => true));
    }

    [Fact]
    public void Allocations_per_signal_write_that_checks_many_slot_fallback_regions()
    {
        var tick = new Signal<int>(0);
        App.Mount(new Lambda(() => FallbackRegions(tick)), "#app");
        Renderer.Initialize(new NullDomHost());

        var bytes = BytesPerIteration(i => tick.Value = i);

        // 864 of it are the 100 attribute updates themselves; the check round adds the rest (it was about 200 per region).
        AssertBudget(bytes, budget: 904, "signal write that re-runs an effect in each of 100 slot fallback regions");
    }
    [Fact]
    public void Allocations_per_signal_write_with_an_effect()
    {
        var value = new Signal<int>(0);
        var seen = 0;
        _ = new Effect(() => seen = value.Value);

        var bytes = BytesPerIteration(i => value.Value = i);

        Assert.Equal(Calls - 1, seen);
        AssertBudget(bytes, budget: 40, "signal write that re-runs one effect");
    }

    [Fact]
    public void Allocations_per_run_of_an_effect_with_a_cleanup()
    {
        var value = new Signal<int>(0);
        var cleanups = 0;
        _ = new Effect(() =>
        {
            _ = value.Value;
            Lifecycle.OnCleanup(() => cleanups++);
        });

        var bytes = BytesPerIteration(i => value.Value = i + 1);

        Assert.Equal(Calls, cleanups);
        AssertBudget(bytes, budget: 128, "effect run with a cleanup");
    }

    [Fact]
    public void Allocations_per_signal_write_that_updates_an_attribute()
    {
        var value = new Signal<int>(0);
        var labels = new string[] { "a", "b" };
        App.Mount(new Lambda(() => Div(Class(() => labels[value.Value & 1]))), "#app");
        Renderer.Initialize(new NullDomHost());

        var bytes = BytesPerIteration(i => value.Value = i);

        AssertBudget(bytes, budget: 40, "signal write that updates one DOM attribute");
    }

    [Fact]
    public void Allocations_per_event_dispatch()
    {
        var view = new Clicker();
        App.Mount(view, "#app");
        var handler = Dom.HandlerFor(Dom.Query("button")!, "click");
        var payload = new DomEvent("click").Encode();
        Renderer.Initialize(new NullDomHost());

        var bytes = BytesPerIteration(_ => Renderer.Dispatch(handler, payload));

        Assert.Equal(1 + Calls, view.Clicks);
        AssertBudget(bytes, budget: 272, "click on a template element that updates its text");
    }

    [Fact]
    public void Allocations_per_form_field_binding()
    {
        var text = new Field<string>("");
        var check = new Field<bool>(false);

        var textBytes = BytesPerIteration(_ => Bind(text));
        var checkBytes = BytesPerIteration(_ => Bind(check));

        // The content array, its items and their closures, filled in place: no params array copied into a second one.
        AssertBudget(textBytes, budget: 800, "@bind on a text input");
        AssertBudget(checkBytes, budget: 864, "@bind on a checkbox");
    }

    [Fact]
    public void Allocations_per_row_event_dispatch()
    {
        var view = new RowEvents();
        App.Mount(view, "#app");
        Update(() => view.Entries.Value = Entries(0, 100));
        var pick = Dom.QueryAll("a", n => n.Attributes.GetValueOrDefault("class") == "pick");
        var payloads = new byte[2][];
        for (var i = 0; i < 2; i++)
        {
            var listener = pick[i].RowListeners.Single(l => l.Event == "click");
            var e = new DomEvent("click").Encode();
            payloads[i] = new byte[5 + e.Length];
            BitConverter.TryWriteBytes(payloads[i], listener.First);
            payloads[i][4] = (byte)listener.Slot;
            e.CopyTo(payloads[i], 5);
        }

        Renderer.Initialize(new NullDomHost());

        // Alternates the selection between two of 100 rows: two class updates per click.
        var bytes = BytesPerIteration(i => Renderer.Dispatch(Renderer.RowEventHandler, payloads[i & 1]));

        Assert.Equal((Calls - 1) & 1, view.Picked.Value);
        AssertBudget(bytes, budget: 3528, "click on a keyed template row that moves the selection");
    }

    [Fact]
    public void Allocations_per_template_row_created_and_removed()
    {
        // Rows as the generator emits them for an @foreach whose rows are only bindings (no setup content).
        var template = new Template("<li><!--$--></li>");
        var lists = new[] { Entries(0, 10), Entries(10, 10) };
        var items = new Signal<IReadOnlyList<RowEvents.Entry>>(lists[0]);
        App.Mount(new Lambda(() => Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<RowEvents.Entry>>)items,
            entry => entry.Id, template, 1, null, (row, entry) => row.Text(0, 1, entry.Name)))), "#app");
        Renderer.Initialize(new NullDomHost());

        // Each call replaces the ten rows with ten of other keys: ten rows created and ten removed.
        var bytes = BytesPerIteration(i => items.Value = lists[(i + 1) & 1]) / 10;

        AssertBudget(bytes, budget: 269, "template row created and removed");
    }

    // ---- helpers ----
    private const int Warmup = 1_000;
    private const int Iterations = 10_000;
    private const int Rounds = 3;

    /// <summary>Calls of the action made by <see cref="BytesPerIteration"/>.</summary>
    private const int Calls = Warmup + Rounds * Iterations;

    /// <summary>
    /// Managed bytes allocated on this thread per call of <paramref name="action"/>, after a warm-up so JIT tiering,
    /// static constructors and first-use growth of pooled buffers aren't counted. Takes the lowest of a few rounds,
    /// since the runtime occasionally allocates a few bytes on the thread in the middle of a round (for example when
    /// a method is promoted to a higher tier), and rounds down to whole bytes.
    /// </summary>
    private static long BytesPerIteration(Action<int> action)
    {
        var i = 0;
        for (; i < Warmup; i++)
        {
            action(i);
        }

        var lowest = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var end = i + Iterations; i < end; i++)
            {
                action(i);
            }

            lowest = Math.Min(lowest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return lowest / Iterations;
    }

    private static void AssertBudget(long bytes, int budget, string what) =>
        Assert.True(bytes <= budget,
            $"{what}: {bytes} bytes allocated per operation, over the budget of {budget}. If that is intended, raise the budget in the same pull request and explain why.");

    private void Update(Action write)
    {
        Dom.Log.Clear();
        flushes = 0;
        var batches = Dom.BatchCount;
        write();
        Assert.Equal(1, flushes);
        Assert.True(Dom.BatchCount - batches <= 1, "More than one batch for one update.");
    }

    private void AssertOps(string expected, string step)
    {
        var actual = string.Join(", ", Dom.Log
            .GroupBy(l => l.Op)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key} x{g.Count()}"));
        Assert.True(expected == actual, $"Render ops for '{step}' changed.\nExpected: {expected}\nActual:   {actual}");
        Dom.Log.Clear();
    }

    private static int[] Range(int start, int count) => Enumerable.Range(start, count).ToArray();

    // The same instances each time: a row whose item is a new instance is rendered again (see For.Replace).
    private static readonly RowEvents.Entry[] EntryPool = Enumerable.Range(0, 200).Select(i => new RowEvents.Entry(i, "n" + i)).ToArray();

    private static RowEvents.Entry[] Entries(int start, int count) => EntryPool[start..(start + count)];

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed class NullDomHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }
}
