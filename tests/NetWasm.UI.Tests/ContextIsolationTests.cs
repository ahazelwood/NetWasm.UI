using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Context and services after the build, from the other side: code that runs later (channel handlers, timers, window
/// listeners, cleanups, effect re-runs) never resolves <c>Use</c> or <c>Inject</c> from another subtree, from a
/// disposed scope, or from a handler owner left behind by an earlier callback.
/// </summary>
public class ContextIsolationTests : RendererTest
{
    private static readonly Context<string> Theme = new("Theme", "light");

    private readonly FakeClock clock = new();

    public ContextIsolationTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        ErrorHandling.Reset();
        base.Dispose();
    }

    private interface IApi
    {
        string Name { get; }
    }

    private sealed record Api(string Name) : IApi;

    // A subtree with its own Theme and IApi.
    private static Component Provider(string name, Func<Node> body) => new Lambda(() =>
    {
        Provide(Theme, name);
        Provide(new Services().Add<IApi>(new Api(name)));
        return body();
    });

    // What a lookup finds: the provided theme, or "none" (never the context's default, so a miss is visible).
    private static string Found() => TryUse(Theme, out var theme) ? theme : "none";

    private static void AssertNoOwnerLeft()
    {
        Assert.Null(Tracker.HandlerOwner);
        Assert.Null(Tracker.CurrentOwner);
        Assert.Null(Tracker.Current);
    }

    // ---- EventChannel ----

    [Fact]
    public void Each_channel_subscriber_resolves_from_its_own_scope()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        string? publisherAfter = null;
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                channel.Subscribe(_ => seen.Add(Found() + "/" + Inject<IApi>().Name));
                return Span();
            }),
            Provider("c", () =>
            {
                channel.Subscribe(_ => seen.Add(Found() + "/" + Inject<IApi>().Name));
                return Span();
            }),
            Provider("b", () => Button(OnClick(() =>
            {
                channel.Publish(1);
                // The publisher's own handler owner is restored once the handlers ran.
                publisherAfter = Found();
            }))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal(new[] { "a/a", "c/c" }, seen);
        Assert.Equal("b", publisherAfter);
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_publish_nested_in_a_handler_restores_the_outer_handler_scope()
    {
        var outer = new EventChannel<int>();
        var inner = new EventChannel<int>();
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                outer.Subscribe(_ =>
                {
                    seen.Add("a:" + Found());
                    inner.Publish(1);
                    seen.Add("a after:" + Found());
                });
                return Span();
            }),
            Provider("c", () =>
            {
                inner.Subscribe(_ => seen.Add("c:" + Found()));
                return Span();
            }),
            Provider("b", () => Button(OnClick(() => outer.Publish(1)))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal(new[] { "a:a", "c:c", "a after:a" }, seen);
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_throwing_subscriber_does_not_leave_its_scope_to_the_next_one()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        string? publisherAfter = null;
        App.Mount(new Lambda(() => Div(
            Provider("a", () => Div(ErrorBoundary(
                () =>
                {
                    channel.Subscribe(_ => throw new InvalidOperationException("a failed"));
                    return Span();
                },
                e => P("Error: " + e.Message)))),
            Provider("c", () =>
            {
                channel.Subscribe(_ => seen.Add(Found()));
                return Span();
            }),
            Provider("b", () => Button(OnClick(() =>
            {
                channel.Publish(1);
                publisherAfter = Found();
            }))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal(new[] { "c" }, seen);
        Assert.Equal("b", publisherAfter);
        Assert.Contains("<p>Error: a failed</p>", Dom.Html);   // A's own boundary
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_throwing_subscriber_with_no_boundary_restores_the_handler_owner()
    {
        var channel = new EventChannel<int>();
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        App.Mount(Provider("a", () =>
        {
            channel.Subscribe(_ => throw new InvalidOperationException("boom"));
            return Span();
        }), "#app");

        // Published from outside any handler (a service, an awaited continuation).
        channel.Publish(1);

        Assert.Single(errors);
        Assert.Equal("none", Found());   // not "a": the subscriber's scope did not stay behind
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_publish_from_an_effect_or_OnMount_reaches_the_subscriber_in_its_own_scope()
    {
        var channel = new EventChannel<string>();
        var tick = new Signal<int>(0);
        var seen = new List<string>();
        var publisher = new List<string>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                channel.Subscribe(from => seen.Add(from + "->" + Found()));
                return Span();
            }),
            Provider("b", () =>
            {
                OnMount(() =>
                {
                    channel.Publish("mount");
                    publisher.Add("mount:" + Found());
                });
                _ = new Effect(() =>
                {
                    if (tick.Value > 0)
                    {
                        channel.Publish("effect");
                        publisher.Add("effect:" + Found());
                    }
                });
                return Span();
            }))), "#app");

        tick.Value = 1;

        Assert.Equal(new[] { "mount->a", "effect->a" }, seen);
        Assert.Equal(new[] { "mount:b", "effect:b" }, publisher);
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_subscription_made_in_a_handler_ends_with_that_handler_scope()
    {
        var channel = new EventChannel<int>();
        var show = new Signal<bool>(true);
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            When(() => show.Value, () => Provider("a", () => Button(
                OnClick(() => channel.Subscribe(_ => seen.Add(Found()))))).Render()),
            Provider("b", () => Button(OnClick(() => channel.Publish(1)))))), "#app");

        Fire(Dom.QueryAll("button")[0], "click");
        Fire(Dom.QueryAll("button")[1], "click");
        Assert.Equal(new[] { "a" }, seen);

        show.Value = false;
        Fire(Dom.Query("button")!, "click");   // only B's button is left

        // Never called once A is gone (it would resolve from a disposed scope), and dropped from the channel.
        Assert.Equal(new[] { "a" }, seen);
        Assert.False(channel.HasSubscribers);
    }

    [Fact]
    public void A_subscriber_whose_scope_is_disposed_during_the_publish_is_skipped()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        var x = new Scope((Scope?)null);
        var y = new Scope((Scope?)null);
        x.Run(() =>
        {
            Theme.Provide("x");
            channel.Subscribe(_ =>
            {
                // Runs first and tears y down in the middle of the publish.
                y.Dispose();
                seen.Add("x:" + Found());
            });
        });
        y.Run(() =>
        {
            Theme.Provide("y");
            channel.Subscribe(_ => seen.Add("y:" + Found()));
        });

        channel.Publish(1);

        Assert.Equal(new[] { "x:x" }, seen);
        Assert.True(channel.HasSubscribers);   // x is still subscribed
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_handler_subscribed_in_an_effect_reports_to_the_boundary_of_the_effect_scope()
    {
        var channel = new EventChannel<int>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () => Div(ErrorBoundary(
                () =>
                {
                    _ = new Effect(() => channel.Subscribe(_ => throw new InvalidOperationException("from effect")));
                    return Span();
                },
                e => P("Error: " + e.Message)))),
            Provider("b", () => Button(OnClick(() => channel.Publish(1)))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Contains("<p>Error: from effect</p>", Dom.Html);
    }

    // ---- effects, computeds, timers, listeners, cleanups ----

    [Fact]
    public void An_effect_created_in_a_handler_does_not_re_run_in_the_scope_of_a_timer_elsewhere()
    {
        var tick = new Signal<int>(0);
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () => Button(OnClick(() => _ = new Effect(() =>
            {
                _ = tick.Value;
                seen.Add(Found());
            })))),
            Provider("b", () =>
            {
                After(10, () => tick.Value++);
                return Span();
            }))), "#app");

        Fire(Dom.Query("button")!, "click");
        clock.Advance(10);

        // First run: in A's click handler. The re-run comes from B's timer: it must not see B's context.
        Assert.Equal(new[] { "a", "none" }, seen);
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_computed_read_in_a_handler_does_not_take_the_handler_context()
    {
        // Shared and cached: if it resolved from the first reader's scope, every later reader would get that value.
        var shared = new Computed<string>(Found);
        string? read = null;
        App.Mount(Provider("b", () => Button(OnClick(() => read = shared.Value))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("none", read);
    }

    [Fact]
    public void SetInterval_in_an_effect_ticks_in_the_effect_scope()
    {
        var seen = new List<string>();
        App.Mount(Provider("a", () =>
        {
            _ = new Effect(() => SetInterval(() => seen.Add(Found() + "/" + Inject<IApi>().Name), 100));
            return Span();
        }), "#app");

        clock.Advance(100);

        Assert.Equal(new[] { "a/a" }, seen);
    }

    [Fact]
    public void A_window_listener_added_in_OnMount_or_an_effect_resolves_from_its_component()
    {
        var seen = new List<string>();
        App.Mount(Provider("a", () =>
        {
            OnMount(() => OnWindow("keydown", _ => seen.Add("mount:" + Found())));
            _ = new Effect(() => OnDocument("keydown", _ => seen.Add("effect:" + Found())));
            return Span();
        }), "#app");

        foreach (var handlerId in Dom.GlobalListeners.Keys.ToArray())
        {
            Renderer.Dispatch(handlerId, new DomEvent("keydown", key: "x").Encode());
        }

        Assert.Equal(new[] { "effect:a", "mount:a" }, seen.OrderBy(s => s));
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_cleanup_run_from_another_component_handler_does_not_see_that_component_context()
    {
        string? cleanup = null;
        var a = new Scope((Scope?)null);
        a.Run(() =>
        {
            Theme.Provide("a");
            OnCleanup(() => cleanup = Found());
        });
        App.Mount(Provider("b", () => Button(OnClick(a.Dispose))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("none", cleanup);   // never "b"
    }

    [Fact]
    public void An_effect_cleanup_run_from_another_component_handler_does_not_see_that_component_context()
    {
        string? cleanup = null;
        var a = new Scope((Scope?)null);
        a.Run(() =>
        {
            Theme.Provide("a");
            _ = new Effect(() => OnCleanup(() => cleanup = Found()));
        });
        App.Mount(Provider("b", () => Button(OnClick(a.Dispose))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("none", cleanup);   // never "b"
    }

    [Fact]
    public void A_disposed_scope_is_not_used_for_lookups()
    {
        var channel = new EventChannel<int>();
        string? afterDispose = null;
        var parent = new Scope((Scope?)null);
        var child = parent.Run(() =>
        {
            Theme.Provide("parent");
            return new Scope();
        });
        child.Run(() =>
        {
            Theme.Provide("child");
            channel.Subscribe(_ =>
            {
                child.Dispose();
                // The child's own value is gone; falling back to the parent's would be a value it shadowed.
                afterDispose = Found();
            });
        });

        channel.Publish(1);

        Assert.Equal("none", afterDispose);
        AssertNoOwnerLeft();
    }

    // ---- cost: running user callbacks with their own scope adds no flush or batch ----

    [Fact]
    public void An_effect_cleanup_run_by_another_component_handler_adds_no_flush()
    {
        var value = new Signal<int>(0);
        var seen = new List<string>();
        var flushes = 0;
        void Count() => flushes++;
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                _ = new Effect(() =>
                {
                    _ = value.Value;
                    OnCleanup(() => seen.Add(Found()));
                });
                return Span();
            }),
            Provider("b", () => Button(OnClick(() => value.Value++))))), "#app");

        Scheduler.Flushed += Count;
        try
        {
            for (var i = 0; i < 3; i++)
            {
                flushes = 0;
                Fire(Dom.Query("button")!, "click");
                Assert.Equal(1, flushes);
            }
        }
        finally
        {
            Scheduler.Flushed -= Count;
        }

        Assert.Equal(3, seen.Count);
        Assert.DoesNotContain("b", seen);   // the click's scope never leaks into the cleanup
        AssertNoOwnerLeft();
    }

    [Fact]
    public void An_effect_cleanup_run_by_a_timer_adds_no_flush()
    {
        var value = new Signal<int>(0);
        var cleanups = 0;
        var flushes = 0;
        void Count() => flushes++;
        App.Mount(Provider("a", () =>
        {
            _ = new Effect(() =>
            {
                _ = value.Value;
                OnCleanup(() => cleanups++);
            });
            SetInterval(() => value.Value++, 10);
            return Span();
        }), "#app");

        Scheduler.Flushed += Count;
        try
        {
            for (var i = 0; i < 3; i++)
            {
                flushes = 0;
                clock.Advance(10);
                Assert.Equal(1, flushes);
            }
        }
        finally
        {
            Scheduler.Flushed -= Count;
        }

        Assert.Equal(3, cleanups);
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_throwing_effect_cleanup_is_reported_once_and_the_update_goes_on()
    {
        var value = new Signal<int>(0);
        var errors = new List<Exception>();
        var runs = 0;
        App.OnError = errors.Add;
        App.Mount(new Lambda(() =>
        {
            _ = new Effect(() =>
            {
                _ = value.Value;
                runs++;
                OnCleanup(() => throw new InvalidOperationException("boom"));
            });
            return Span(Text(() => value.Value.ToString()));
        }), "#app");

        value.Value = 1;

        Assert.Single(errors);
        Assert.Equal(2, runs);                  // the effect still re-ran after its cleanup threw
        Assert.Equal("<span>1</span>", Dom.Query("span")!.ToHtml());
        Assert.False(Scheduler.InBatch);
        AssertNoOwnerLeft();
    }

    [Fact]
    public void A_cleanup_disposed_outside_any_update_is_one_batch_and_restores_everything()
    {
        var value = new Signal<int>(0);
        var seen = new List<int>();
        _ = new Effect(() => seen.Add(value.Value));
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var scope = new Scope((Scope?)null);
        scope.Run(() =>
        {
            Theme.Provide("a");
            OnCleanup(() =>
            {
                // Two writes, one re-run: the cleanup is a batch of its own when nothing else is.
                value.Value = 1;
                value.Value = 2;
            });
            OnCleanup(() => throw new InvalidOperationException("boom"));
        });

        scope.Dispose();

        Assert.Equal(new[] { 0, 2 }, seen);
        Assert.Single(errors);
        Assert.False(Scheduler.InBatch);
        AssertNoOwnerLeft();
    }
}
