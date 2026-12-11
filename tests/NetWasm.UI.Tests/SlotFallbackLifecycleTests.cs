using System.Reflection;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Slot fallback content (<see cref="FallbackSlot"/>) through its lifecycle: teardown in every order, what the
/// fallback owns, nesting, errors, and the host read (<c>hasContent</c>) that both hosts must answer alike.
/// </summary>
public sealed class SlotFallbackLifecycleTests : RendererTest
{
    private readonly FakeClock clock = new();

    public SlotFallbackLifecycleTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        ErrorHandling.Reset();
        base.Dispose();
    }

    // A passed slot whose content is an @if on `filled`, with `fallback` for when it renders nothing.
    private static Content Region(Signal<bool> filled, Func<Node> fallback, string given = "given") =>
        TemplateRuntime.RenderOr(new Slot(() => When(() => filled.Value, () => El("b", Class(given)))), fallback);

    private static Predicate<FakeDomHost.FakeNode> HasClass(string cls) =>
        n => n.Attributes.GetValueOrDefault("class")?.Split(' ').Contains(cls) == true;

    private int Count(string cls) => Dom.Document.Descendants().Count(n => HasClass(cls)(n));

    // Checks run as after-flush callbacks: none may be left queued once an update is done.
    private static int PendingChecks() =>
        ((Queue<Action>)typeof(Scheduler).GetField("afterFlush", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!).Count;

    // ---- the host read: FakeDomHost and dom.mjs (E2E HasContentParityTests) answer the same cases ----

    public static TheoryData<HasContentCases.Case> Cases()
    {
        var data = new TheoryData<HasContentCases.Case>();
        foreach (var c in HasContentCases.All)
        {
            data.Add(c);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Has_content_follows_the_rules_dom_mjs_follows(HasContentCases.Case c)
    {
        var host = new FakeDomHost();
        host.ApplyBatch(c.Ops);

        Assert.Equal(c.Expected, host.HasContent(c.Start, c.End));
    }

    [Fact]
    public void The_shared_cases_use_the_renderers_opcodes()
    {
        Assert.Equal((byte)Op.CreateElement, HasContentCases.CreateElement);
        Assert.Equal((byte)Op.CreateText, HasContentCases.CreateText);
        Assert.Equal((byte)Op.CreateAnchor, HasContentCases.CreateAnchor);
        Assert.Equal((byte)Op.SetAttribute, HasContentCases.SetAttribute);
        Assert.Equal((byte)Op.SetBoolProperty, HasContentCases.SetBoolProperty);
        Assert.Equal((byte)Op.AppendChild, HasContentCases.AppendChild);
        Assert.Equal((byte)Op.CreateSvgElement, HasContentCases.CreateSvgElement);
    }

    [Fact]
    public void Whitespace_is_exactly_what_javascripts_trim_removes()
    {
        // String.prototype.trim()'s set, as dom.mjs's hasContent sees it (node: every char c with c.trim() === "").
        var js = new HashSet<int>
        {
            0x9, 0xA, 0xB, 0xC, 0xD, 0x20, 0xA0, 0x1680, 0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006, 0x2007,
            0x2008, 0x2009, 0x200A, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000, 0xFEFF,
        };
        var host = new FakeDomHost();
        var w = new HasContentCases.Writer();
        w.Element(1, "div");
        w.Anchor(2);
        w.Append(1, 2);
        w.Text(10, "", 1);
        w.Anchor(3);
        w.Append(1, 3);
        host.ApplyBatch(w.ToArray());
        var text = host.Nodes[10];

        var wrong = new List<string>();
        for (var c = 0; c <= 0xFFFF; c++)
        {
            if (c is >= 0xD800 and <= 0xDFFF)
            {
                continue;
            }

            text.Text = ((char)c).ToString();
            if (host.HasContent(2, 3) == js.Contains(c))
            {
                wrong.Add(c.ToString("X4"));
            }
        }

        Assert.Empty(wrong);
    }

    // ---- a host that can't tell ----

    // Applies ops like FakeDomHost but answers no queries (no IDomQueries, no IDomContentQueries).
    private sealed class WriteOnlyHost : IDomHost
    {
        public readonly FakeDomHost Inner = new();

        public void ApplyBatch(ReadOnlySpan<byte> ops) => Inner.ApplyBatch(ops);
    }

    [Fact]
    public void A_host_that_cannot_tell_keeps_what_was_given_and_never_shows_the_fallback()
    {
        Renderer.Reset();
        var host = new WriteOnlyHost();
        Renderer.Initialize(host);
        var filled = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Region(filled, () => Span(Class("default"), "Untitled")))), "#app");
        Assert.Contains("class=\"given\"", host.Inner.Html);

        // Empty now, but the host can't say so: the region counts as having content, like a host without the check.
        filled.Value = false;
        Assert.DoesNotContain("default", host.Inner.Html);
        Assert.Equal(0, PendingChecks());

        filled.Value = true;
        Assert.Contains("class=\"given\"", host.Inner.Html);
        Assert.DoesNotContain("default", host.Inner.Html);
    }

    // ---- teardown ----

    [Fact]
    public void Disposing_a_region_whose_check_is_queued_reads_nothing_and_sends_nothing()
    {
        var filled = new Signal<bool>(true);
        var present = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => present.Value, () => Section(Region(filled, () => Span(Class("default"), "Untitled")))))), "#app");
        Assert.Equal(1, Count("given"));
        var reads = Dom.Reads;

        // The content empties (queuing a check of the region) and the region goes, in one update.
        Scheduler.Batch(() =>
        {
            filled.Value = false;
            present.Value = false;
        });

        Assert.Equal(reads, Dom.Reads);
        Assert.Null(Dom.Query("section"));
        Assert.Equal(0, Count("default"));
        Assert.Equal(0, PendingChecks());
    }

    [Fact]
    public void Unmounting_in_the_update_that_empties_the_slot_tears_down_cleanly()
    {
        var filled = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Region(filled, () => Span(Class("default"), "Untitled")))), "#app");
        var reads = Dom.Reads;

        Scheduler.Batch(() =>
        {
            filled.Value = false;
            App.Unmount();
        });

        Assert.Equal(reads, Dom.Reads);
        Assert.Equal("", Dom.Html);
        Assert.Empty(Dom.Nodes);
    }

    [Fact]
    public void What_the_fallback_owns_is_disposed_when_it_hides_and_when_its_owner_goes()
    {
        var filled = new Signal<bool>(false);
        var outside = new Signal<int>(0);
        int mounts = 0, cleanups = 0, effectRuns = 0, ticks = 0, clicks = 0;
        var root = new Lambda(() => Div(Region(filled, () =>
        {
            OnMount(() => mounts++);
            OnCleanup(() => cleanups++);
            _ = new Effect(() =>
            {
                _ = outside.Value;
                effectRuns++;
            });
            SetInterval(() => ticks++, 100);
            return Button(Class("default"), On("click", () => clicks++), Text(() => outside.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        })));
        App.Mount(root, "#app");

        Assert.Equal((1, 0, 1), (mounts, cleanups, effectRuns));
        clock.Advance(100);
        Fire(Dom.Query("button")!, "click");
        Assert.Equal((1, 1), (ticks, clicks));

        // Hidden: its cleanup runs, and its effect, timer and text binding stop.
        filled.Value = true;
        Assert.Equal(1, cleanups);
        outside.Value = 1;
        clock.Advance(1_000);
        Assert.Equal((1, 1), (effectRuns, ticks));
        Assert.Null(Dom.Query("button"));

        // Shown again: a fresh build; then the owner goes while it shows.
        filled.Value = false;
        Assert.Equal((2, 1, 2), (mounts, cleanups, effectRuns));
        App.Unmount();

        Assert.Equal(2, cleanups);
        outside.Value = 2;
        clock.Advance(1_000);
        Assert.Equal((2, 1), (effectRuns, ticks));
        Assert.Empty(Dom.Nodes);
    }

    [Fact]
    public void Toggling_many_times_leaks_no_nodes_or_marks()
    {
        var filled = new Signal<bool>(false);
        var cleanups = 0;
        App.Mount(new Lambda(() => Div(Region(filled, () =>
        {
            OnCleanup(() => cleanups++);
            return Span(Class("default"), On("click", () => { }), "Untitled");
        }))), "#app");
        var nodes = Dom.Nodes.Count;
        var reads = Dom.Reads;

        for (var i = 0; i < 200; i++)
        {
            filled.Value = !filled.Value;
        }

        // An even number of toggles: back where it started, one read per toggle.
        Assert.Equal(1, Count("default"));
        Assert.Equal(0, Count("given"));
        Assert.Equal(nodes, Dom.Nodes.Count);
        Assert.Equal(reads + 200, Dom.Reads);
        Assert.Equal(100, cleanups);
        Assert.Single(Dom.Nodes.Values, n => n.Listeners.Count > 0);
        Assert.Equal(0, PendingChecks());
    }

    // ---- nesting ----

    [Fact]
    public void An_outer_region_asked_in_the_same_round_never_builds_its_fallback_when_the_inner_fallback_fills_it()
    {
        // Emptying the inner content marks both regions in one round; the host answers "empty" for both before the
        // inner fallback goes in. The outer answer is stale by then: it is asked again next round, not acted on.
        var filled = new Signal<bool>(true);
        var outerBuilds = 0;
        App.Mount(new Lambda(() => Div(TemplateRuntime.RenderOr(
            new Slot(() => Region(filled, () => Span(Class("inner")))),
            () =>
            {
                outerBuilds++;
                return Span(Class("outer"));
            }))), "#app");
        var reads = Dom.Reads;

        filled.Value = false;

        Assert.Equal((1, 0, 0), (Count("inner"), Count("outer"), outerBuilds));
        Assert.Equal(reads + 2, Dom.Reads);
        Assert.Equal(0, PendingChecks());
    }

    [Fact]
    public void A_region_forwarded_into_another_shows_one_fallback_at_a_time()
    {
        // Slot forwarding: the outer region's content is the inner region, with no element in between, so the inner
        // fallback is content of the outer region.
        var filled = new Signal<bool>(false);
        var innerFallback = new Signal<bool>(true);
        var outer = new Lambda(() => Div(TemplateRuntime.RenderOr(
            new Slot(() => Region(filled, () => innerFallback.Value ? Span(Class("inner")) : (Node)Text(" "))),
            () => Span(Class("outer")))));
        App.Mount(outer, "#app");

        Assert.Equal((1, 0, 0), (Count("inner"), Count("outer"), Count("given")));

        filled.Value = true;
        Assert.Equal((0, 0, 1), (Count("inner"), Count("outer"), Count("given")));

        filled.Value = false;
        Assert.Equal((1, 0, 0), (Count("inner"), Count("outer"), Count("given")));

        // An inner fallback that is only whitespace renders nothing either: the outer one shows too.
        innerFallback.Value = false;
        filled.Value = true;
        filled.Value = false;
        Assert.Equal((0, 1, 0), (Count("inner"), Count("outer"), Count("given")));

        // And the outer one goes again when the inner content fills.
        filled.Value = true;
        Assert.Equal((0, 0, 1), (Count("inner"), Count("outer"), Count("given")));

        App.Unmount();
        Assert.Empty(Dom.Nodes);
    }

    [Fact]
    public void Deeply_forwarded_regions_settle_with_one_read_per_level()
    {
        const int Depth = 6;
        var filled = new Signal<bool>(true);
        Content Nest(int level) => level == 0
            ? Region(filled, () => Text(" "))
            : TemplateRuntime.RenderOr(new Slot(() => Nest(level - 1)), () => Text(" "));
        App.Mount(new Lambda(() => Div(Nest(Depth - 1), Span(Class("after")))), "#app");
        var reads = Dom.Reads;

        // Every level's fallback is whitespace, so emptying the innermost empties them all, one level per round.
        filled.Value = false;

        Assert.True(Dom.Reads - reads <= 2 * Depth, $"{Dom.Reads - reads} reads");
        Assert.Equal(0, Count("given"));
        Assert.Equal(0, PendingChecks());
        reads = Dom.Reads;

        filled.Value = true;
        Assert.Equal(1, Count("given"));
        Assert.True(Dom.Reads - reads <= 2 * Depth, $"{Dom.Reads - reads} reads");
    }

    [Fact]
    public void A_region_inside_a_showing_fallback_goes_with_it()
    {
        var outerFilled = new Signal<bool>(false);
        var innerFilled = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(Region(outerFilled, () => Section(Region(innerFilled, () => Span(Class("inner-default")), "inner-given")), "outer-given"))), "#app");
        Assert.Equal(1, Count("inner-default"));

        innerFilled.Value = true;
        Assert.Equal((0, 1), (Count("inner-default"), Count("inner-given")));
        innerFilled.Value = false;

        // The outer content fills: the outer fallback goes, and the region inside it with its own fallback.
        outerFilled.Value = true;
        Assert.Null(Dom.Query("section"));
        innerFilled.Value = true;   // nothing listens any more
        Assert.Null(Dom.Query("section"));

        App.Unmount();
        Assert.Empty(Dom.Nodes);
    }

    // ---- Suspense ----

    [Fact]
    public void A_region_in_suspense_content_works_while_the_content_waits_detached_and_after()
    {
        var load = new TaskCompletionSource<string>();
        App.Mount(new Lambda(() => Div(Suspense(
            () =>
            {
                var r = Resource.Create(_ => load.Task);
                return Section(TemplateRuntime.RenderOr(
                    new Slot(() => When(() => r.Value is not null, () => El("b", Class("given"), Text(() => r.Value ?? "")))),
                    () => Span(Class("default"))));
            },
            () => Span(Class("wait"))))), "#app");

        // The content is built but not in the document yet: its region still answers, inside the detached section.
        Assert.Equal(1, Count("wait"));
        Assert.Single(Dom.Nodes.Values, n => HasClass("default")(n));
        Assert.Null(Dom.Query("section"));

        load.SetResult("loaded");

        Assert.Equal((0, 1, 0), (Count("wait"), Count("given"), Count("default")));
    }

    [Fact]
    public void Unmounting_while_suspense_waits_with_a_fallback_showing_tears_down_cleanly()
    {
        var load = new TaskCompletionSource<string>();
        App.Mount(new Lambda(() => Div(Suspense(
            () =>
            {
                var r = Resource.Create(_ => load.Task);
                return Section(TemplateRuntime.RenderOr(
                    new Slot(() => When(() => r.Value is not null, () => El("b", Class("given")))),
                    () => Span(Class("default"))));
            },
            () => Span(Class("wait"))))), "#app");
        Assert.Single(Dom.Nodes.Values, n => HasClass("default")(n));

        App.Unmount();
        load.SetResult("late");

        Assert.Empty(Dom.Nodes);
    }

    // ---- errors ----

    [Fact]
    public void A_fallback_that_throws_goes_to_the_error_boundary_and_leaves_nothing_behind()
    {
        var filled = new Signal<bool>(true);
        var seen = new Signal<int>(0);
        var runs = 0;
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Section(Region(filled, () =>
            {
                _ = new Effect(() =>
                {
                    _ = seen.Value;
                    runs++;
                });
                throw new InvalidOperationException("broken fallback");
            })),
            e => P(Class("caught"), e.Message)))), "#app");
        Assert.Null(Dom.Query("p"));

        filled.Value = false;

        Assert.Equal("broken fallback", Dom.Query("p")!.Descendants().Single().Text);
        Assert.Null(Dom.Query("section"));
        Assert.Equal(1, runs);
        seen.Value = 1;   // the effect built before the throw was disposed
        Assert.Equal(1, runs);
        Assert.Equal(0, PendingChecks());
    }

    [Fact]
    public void A_throwing_fallback_does_not_stop_other_regions_checked_with_it()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var filled = new Signal<bool>(true);
        var fail = true;
        var seen = new Signal<int>(0);
        var runs = 0;
        App.Mount(new Lambda(() => Div(
            Region(filled, () =>
            {
                if (fail)
                {
                    // Built before the throw: with no boundary to tear the slot down, the slot disposes it itself.
                    _ = new Effect(() =>
                    {
                        _ = seen.Value;
                        runs++;
                    });
                    throw new InvalidOperationException("first");
                }

                return Span(Class("first-default"));
            }),
            Region(filled, () => Span(Class("second-default"))))), "#app");

        // Both regions empty in one update; the first one's fallback throws.
        filled.Value = false;

        Assert.Equal("first", Assert.Single(errors).Message);
        Assert.Equal(1, Count("second-default"));
        Assert.Equal(0, Count("first-default"));
        seen.Value = 1;
        Assert.Equal(1, runs);

        // The failed region isn't stuck: the next change checks it again.
        fail = false;
        filled.Value = true;
        filled.Value = false;
        Assert.Equal((1, 1), (Count("first-default"), Count("second-default")));
        Assert.Single(errors);
    }

    // ---- cost for effects outside a region ----

    // Scopes nested `depth` deep under `parent`, each with a context entry of its own (as providers add), and an
    // effect on `signal` owned by the innermost one.
    private static Scope Nest(Scope? parent, int depth, Signal<int> signal, Action ran)
    {
        var scope = parent;
        for (var i = 0; i < depth; i++)
        {
            scope = new Scope(scope);
            scope.SetContext(new object(), i);
        }

        scope!.Run(() => _ = new Effect(() =>
        {
            _ = signal.Value;
            ran();
        }));
        return scope;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void An_effect_outside_every_region_finds_none_with_one_field_read_at_any_depth(int depth)
    {
        // A region is live, so every effect that runs again is reported to it.
        var filled = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(Region(filled, () => Span(Class("default"))))), "#app");
        var unrelated = new Signal<int>(0);
        var runs = 0;
        var scope = Nest(new Scope(), depth, unrelated, () => runs++);
        var reads = Dom.Reads;

        // What the region needs to know about the effect's owner is in the owner itself, not up its chain: no scope
        // at any depth points at a region, so the check stops at the first field read.
        for (var s = scope; s is not null; s = s.Parent)
        {
            Assert.Null(s.Region);
        }

        for (var i = 1; i <= 100; i++)
        {
            unrelated.Value = i;
        }

        Assert.Equal(101, runs);
        Assert.Equal(reads, Dom.Reads);
        Assert.Equal(0, PendingChecks());
        Assert.Equal(1, Count("default"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1000)]
    public void An_unrelated_effect_reads_only_its_own_scope_however_deep(int depth)
    {
        // A live region, and the scope its content builds in.
        var filled = new Signal<bool>(false);
        Scope? inside = null;
        App.Mount(new Lambda(() => Div(TemplateRuntime.RenderOr(
            new Slot(() =>
            {
                inside = Scope.Current;
                return When(() => filled.Value, () => El("b", Class("given")));
            }),
            () => Span(Class("default"))))), "#app");
        var live = inside!.Region!;

        // An unrelated effect `depth` scopes below a root. The root is then made to point at the live region, after
        // the scopes below it were created, so only an implementation that walks up the chain could find it.
        var unrelated = new Signal<int>(0);
        var root = new Scope();
        var deep = Nest(root, depth, unrelated, () => { });
        root.Region = live;
        var reads = Dom.Reads;

        for (var i = 1; i <= 100; i++)
        {
            unrelated.Value = i;
        }

        // The update cost does not depend on the depth: the check never looked past the effect's own scope.
        Assert.Equal(reads, Dom.Reads);
        Assert.Equal(0, PendingChecks());

        // Control: the same effect whose own scope is in the region is reported, with one host read per update.
        deep.Region = live;
        unrelated.Value = 101;
        Assert.Equal(reads + 1, Dom.Reads);
        Assert.Equal(1, Count("default"));
    }

    [Fact]
    public void Scopes_deep_inside_nested_regions_find_each_region_once()
    {
        // An outer region whose content holds an inner region; each content builds 100 scopes with an effect at the
        // bottom. The inner content's effect must mark both regions, the outer one's only the outer.
        var outerFilled = new Signal<bool>(true);
        var innerFilled = new Signal<bool>(true);
        var outerTick = new Signal<int>(0);
        var innerTick = new Signal<int>(0);
        Scope? outerDeep = null, innerDeep = null;
        App.Mount(new Lambda(() => Div(TemplateRuntime.RenderOr(
            new Slot(() =>
            {
                outerDeep = Nest(Scope.Current, 100, outerTick, () => { });
                return Section(
                    When(() => outerFilled.Value, () => El("i", Class("outer-given"))),
                    TemplateRuntime.RenderOr(
                        new Slot(() =>
                        {
                            innerDeep = Nest(Scope.Current, 100, innerTick, () => { });
                            return When(() => innerFilled.Value, () => El("b", Class("inner-given")));
                        }),
                        () => Span(Class("inner-default"))));
            }),
            () => Span(Class("outer-default"))))), "#app");

        var outer = outerDeep!.Region!;
        var inner = innerDeep!.Region!;
        Assert.NotSame(outer, inner);
        for (var s = outerDeep; s is not null && s.Region is not null; s = s.Parent)
        {
            Assert.Same(outer, s.Region);
        }

        // The inner content's scopes point at the inner region, until the inner region's owner, which is in the
        // outer content.
        var t = innerDeep;
        while (t!.Region == inner)
        {
            t = t.Parent;
        }

        Assert.Same(outer, t.Region);

        // An effect 100 scopes deep that changes nothing in the DOM still marks both its regions: one read for both.
        var reads = Dom.Reads;
        innerTick.Value = 1;
        Assert.Equal(reads + 1, Dom.Reads);
        reads = Dom.Reads;
        outerTick.Value = 1;
        Assert.Equal(reads + 1, Dom.Reads);

        // And the regions still work: emptying the inner content shows its fallback only (the outer still has <i>).
        innerFilled.Value = false;
        Assert.Equal((1, 0), (Count("inner-default"), Count("outer-default")));
        outerFilled.Value = false;
        Assert.Equal((1, 0), (Count("inner-default"), Count("outer-default")));
        Assert.Equal(0, PendingChecks());
    }

    // ---- renderer resets (tests) ----

    [Fact]
    public void A_region_of_a_previous_renderer_never_reads_or_writes_the_new_one()
    {
        var oldSignal = new Signal<int>(0);
        // The old region's content is an effect only, so it reruns without touching the DOM.
        App.Mount(new Lambda(() => Div(TemplateRuntime.RenderOr(
            new Slot(() =>
            {
                _ = new Effect(() => _ = oldSignal.Value);
                return Text("old");
            }),
            () => Span(Class("old-default"))))), "#app");

        // A new renderer and host, as between tests; the old app is never unmounted.
        Renderer.Reset();
        Scheduler.Reset();
        var dom = new FakeDomHost();
        Renderer.Initialize(dom);
        var filled = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Region(filled, () => Span(Class("default"))))), "#app");
        var html = dom.Html;
        var reads = dom.Reads;

        // The old content's effect runs again: its region must not ask the new host about its old ids (which now
        // name the new app's nodes), nor insert its fallback among them.
        oldSignal.Value = 1;

        Assert.Equal(reads, dom.Reads);
        Assert.Equal(html, dom.Html);
        filled.Value = false;
        Assert.Single(dom.Document.Descendants(), HasClass("default"));
    }

    // ---- tracking ----

    [Fact]
    public void Building_a_fallback_subscribes_no_running_computation()
    {
        var filled = new Signal<bool>(true);
        var label = new Signal<string>("a");
        App.Mount(new Lambda(() => Div(Region(filled, () => Span(Class("default"), label.Value)))), "#app");

        // An effect created outside any update whose first run empties the slot: the flush, and the fallback's build
        // after it, run inside that first run.
        var runs = 0;
        _ = new Effect(() =>
        {
            runs++;
            if (runs == 1)
            {
                filled.Value = false;
            }
        });
        Assert.Equal(1, Count("default"));

        label.Value = "b";   // read while building the fallback, not by the effect

        Assert.Equal(1, runs);
    }

    // ---- the rerun hook lives only as long as some region ----

    // A passed slot like Region's, which also hands back the region (the content's scope records it).
    private static Content CapturedRegion(Signal<bool> filled, string fallbackClass, Action<IDisposable> captured) =>
        TemplateRuntime.RenderOr(
            new Slot(() =>
            {
                captured((IDisposable)Scope.Current!.Region!);
                return When(() => filled.Value, () => El("b", Class("given")));
            }),
            () => Span(Class(fallbackClass)));

    [Fact]
    public void The_rerun_hook_is_set_while_a_region_is_live_and_cleared_when_the_last_one_goes()
    {
        var firstShown = new Signal<bool>(true);
        var secondShown = new Signal<bool>(true);
        var firstFilled = new Signal<bool>(true);
        var secondFilled = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            When(() => firstShown.Value, () => Section(Region(firstFilled, () => Span(Class("first-default"))))),
            When(() => secondShown.Value, () => Section(Region(secondFilled, () => Span(Class("second-default"))))))), "#app");
        Assert.NotNull(Effect.Reran);

        // One region goes: the other still needs the hook, and still follows its content.
        firstShown.Value = false;
        Assert.NotNull(Effect.Reran);
        secondFilled.Value = false;
        Assert.Equal(1, Count("second-default"));

        // The last region goes: effect reruns stop paying for the hook.
        secondShown.Value = false;
        Assert.Null(Effect.Reran);
        var reads = Dom.Reads;
        secondFilled.Value = true;
        firstFilled.Value = false;
        Assert.Equal(reads, Dom.Reads);
        Assert.Equal(0, PendingChecks());

        // A region shown again sets it again and works as before.
        secondShown.Value = true;
        Assert.NotNull(Effect.Reran);
        Assert.Equal(1, Count("given"));
        secondFilled.Value = false;
        Assert.Equal(1, Count("second-default"));
        Assert.Equal(0, Count("given"));

        App.Unmount();
        Assert.Null(Effect.Reran);
    }

    [Fact]
    public void Disposing_a_region_twice_does_not_clear_the_hook_another_region_needs()
    {
        IDisposable? first = null;
        var firstFilled = new Signal<bool>(true);
        var secondFilled = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            CapturedRegion(firstFilled, "first-default", r => first = r),
            Section(Region(secondFilled, () => Span(Class("second-default")))))), "#app");

        // The first region is disposed twice (its owner disposing it again must not count twice).
        first!.Dispose();
        first.Dispose();
        Assert.NotNull(Effect.Reran);

        secondFilled.Value = false;
        Assert.Equal(1, Count("second-default"));

        App.Unmount();
        Assert.Null(Effect.Reran);
    }

    [Fact]
    public void A_region_of_an_earlier_renderer_disposed_later_does_not_clear_the_current_ones_hook()
    {
        // A region built on this renderer, then a new renderer (as tests and dev reload do) with a region of its own.
        IDisposable? old = null;
        App.Mount(new Lambda(() => Div(CapturedRegion(new Signal<bool>(true), "old-default", r => old = r))), "#app");
        Renderer.Reset();
        var host = new FakeDomHost();
        Renderer.Initialize(host);
        var filled = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Region(filled, () => Span(Class("default"))))), "#app");

        // The old region goes late: it no longer counts, so the new region keeps the hook and keeps working.
        old!.Dispose();
        Assert.NotNull(Effect.Reran);
        filled.Value = false;
        Assert.Contains("class=\"default\"", host.Html);

        App.Unmount();
        Assert.Null(Effect.Reran);
    }
}
