using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Document and window listeners and resize observations added from an event handler or <c>OnMount</c> belong to that
/// handler's component (or list row) and are removed when it goes; disposed earlier, they leave its scope.
/// </summary>
public class HandlerListenerTests : RendererTest
{
    private readonly Signal<bool> show = new(true);

    private void MountButton(Action click) =>
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => new Lambda(() => Button("go", OnClick(click))).Render()))), "#app");

    private void Click() => Fire(Dom.Query("button")!, "click");

    [Fact]
    public void A_document_listener_added_in_an_event_handler_goes_with_its_component()
    {
        var keys = new List<string>();
        MountButton(() => OnDocument("keydown", e => keys.Add(e.Key)));
        Click();
        Assert.Single(Dom.GlobalListeners);

        show.Value = false;

        Assert.Empty(Dom.GlobalListeners);
        Assert.Single(Dom.Log, l => l.Op == "RemoveGlobalListener");
    }

    [Fact]
    public void A_window_listener_and_a_resize_observation_added_in_OnMount_go_with_their_component()
    {
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => new Lambda(() =>
        {
            var box = Div();
            OnMount(() =>
            {
                OnWindow("resize", _ => { });
                OnResize(box, _ => { });
            });
            return box;
        }).Render()))), "#app");
        Assert.Single(Dom.GlobalListeners);
        Assert.Single(Dom.ResizeObservers);

        show.Value = false;

        Assert.Empty(Dom.GlobalListeners);
        Assert.Empty(Dom.ResizeObservers);
    }

    [Fact]
    public void A_listener_disposed_in_a_later_handler_is_removed_once_and_not_again_with_its_component()
    {
        IDisposable? open = null;
        Scope? handlerScope = null;
        MountButton(() =>
        {
            handlerScope = Tracker.HandlerOwner;
            if (open is null)
            {
                open = OnDocument("pointerdown", _ => { });
            }
            else
            {
                open.Dispose();
                open = null;
            }
        });

        Click();
        var owning = OwnedCount(handlerScope!);

        // Closed and opened again ten times: the scope holds the open one only, not one per open.
        for (var i = 0; i < 20; i++)
        {
            Click();
        }

        Assert.Equal(owning, OwnedCount(handlerScope!));
        Assert.Single(Dom.GlobalListeners);
        show.Value = false;

        Assert.Empty(Dom.GlobalListeners);
        Assert.Equal(11, Dom.Log.Count(l => l.Op == "AddGlobalListener"));
        Assert.Equal(11, Dom.Log.Count(l => l.Op == "RemoveGlobalListener"));
    }

    private static int OwnedCount(Scope scope) =>
        (int)typeof(Scope).GetField("ownedCount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(scope)!;

    [Fact]
    public void A_listener_added_for_a_handler_whose_component_is_gone_is_removed_at_once()
    {
        var gone = new Scope((Scope?)null);
        gone.Dispose();
        var previous = Tracker.HandlerOwner;
        Tracker.HandlerOwner = gone;
        try
        {
            Scheduler.Batch(() => OnWindow("keydown", _ => { }));
        }
        finally
        {
            Tracker.HandlerOwner = previous;
        }

        Assert.Empty(Dom.GlobalListeners);
    }

    [Fact]
    public void A_listener_added_outside_any_component_handler_or_effect_stays_until_disposed()
    {
        App.Mount(new Lambda(() => Div()), "#app");
        IDisposable? listener = null;
        Scheduler.Batch(() => listener = OnWindow("keydown", _ => { }));
        Assert.Single(Dom.GlobalListeners);

        Scheduler.Batch(() => listener!.Dispose());

        Assert.Empty(Dom.GlobalListeners);
    }
}

/// <summary>
/// A listener an event handler adds belongs to the handler's component (or list row), not to the branch (<c>When</c>,
/// an error boundary, a provider) the handler's element is in: a handler that hides its own branch keeps it.
/// </summary>
public class HandlerListenerBranchTests : RendererTest
{
    private static readonly Context<string> Theme = new("Theme", "light");

    private readonly Signal<bool> mounted = new(true);
    private readonly Signal<bool> editing = new(false);
    private readonly FakeClock clock = new();

    public override void Dispose()
    {
        Timers.Reset();
        base.Dispose();
    }

    private void Click(int index = 0) => Fire(Dom.QueryAll("button")[index], "click");

    // As the browser does: every document and window listener gets the event.
    private void Global(string type)
    {
        foreach (var handlerId in Dom.GlobalListeners.Keys.ToArray())
        {
            Renderer.Dispatch(handlerId, new DomEvent(type, "").Encode());
        }
    }

    private static int OwnedCount(Scope scope) =>
        (int)typeof(Scope).GetField("ownedCount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(scope)!;

    [Fact]
    public void A_handler_that_hides_its_own_branch_keeps_the_document_listener_it_adds()
    {
        var editing = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(
            When(() => !editing.Value, () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                OnDocument("pointerdown", _ => editing.Value = false);
            }))))), "#app");
        Fire(Dom.Query("button")!, "click");
        Assert.Single(Dom.GlobalListeners);
    }

    [Fact]
    public void A_click_outside_listener_added_by_the_button_it_hides_closes_the_editor_and_goes_with_its_component()
    {
        IDisposable? outside = null;
        App.Mount(new Lambda(() => Div(When(() => mounted.Value, () => new Lambda(() => Div(When(
            () => !editing.Value,
            () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                outside = OnDocument("pointerdown", _ =>
                {
                    editing.Value = false;
                    outside!.Dispose();
                });
            })),
            () => Span("editor")))).Render()))), "#app");

        Click();
        Assert.Single(Dom.GlobalListeners);
        Assert.Empty(Dom.QueryAll("button"));

        Global("pointerdown");
        Assert.Empty(Dom.GlobalListeners);
        Assert.Single(Dom.QueryAll("button"));

        // Opened again, then its component goes while the editor is still open.
        Click();
        Assert.Single(Dom.GlobalListeners);
        mounted.Value = false;

        Assert.Empty(Dom.GlobalListeners);
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "RemoveGlobalListener"));
    }

    [Theory]
    [InlineData("when")]
    [InlineData("otherwise")]
    [InlineData("nested")]
    [InlineData("boundary")]
    [InlineData("provider")]
    public void A_listener_a_handler_adds_outlives_the_branch_it_hides_and_goes_with_its_component(string branch)
    {
        Node Edit()
        {
            Element? self = null;
            return self = Button("edit", OnClick(() =>
            {
                editing.Value = true;
                OnWindow("keydown", _ => { });
                OnResize(self!, _ => { });
            }));
        }

        Node Branch() => branch switch
        {
            "when" => Div(When(() => !editing.Value, Edit)),
            "otherwise" => Div(When(() => editing.Value, () => Span("editing"), Edit)),
            "nested" => Div(When(() => !editing.Value, () => Div(When(() => mounted.Value, Edit)))),
            "boundary" => Div(When(() => !editing.Value, () => Div(ErrorBoundary(Edit, e => P(e.Message))))),
            _ => Div(When(() => !editing.Value, () => Provide(Theme, "dark", Edit))),
        };

        App.Mount(new Lambda(() => Div(When(() => mounted.Value, () => new Lambda(Branch).Render()))), "#app");
        Click();

        Assert.Empty(Dom.QueryAll("button"));
        Assert.Single(Dom.GlobalListeners);
        Assert.Single(Dom.ResizeObservers);

        mounted.Value = false;

        Assert.Empty(Dom.GlobalListeners);
        Assert.Empty(Dom.ResizeObservers);
    }

    [Fact]
    public void A_listener_that_outlived_its_branch_runs_in_the_nearest_scope_still_there()
    {
        Timers.Schedule = clock.Schedule;
        var seen = new List<string>();
        var errors = new List<string>();
        var fail = false;
        App.Mount(new Lambda(() => Div(ErrorBoundary(() => new Lambda(() =>
        {
            Provide(Theme, "component");
            return Div(When(() => !editing.Value, () => Provide(Theme, "branch", () => Button("edit", OnClick(() =>
                OnWindow("keydown", _ =>
                {
                    seen.Add(Use(Theme));
                    After(10, () => seen.Add("after " + Use(Theme)));
                    if (fail)
                    {
                        throw new InvalidOperationException("bad key");
                    }
                }))))));
        }).Render(), e =>
        {
            errors.Add(e.Message);
            return P(e.Message);
        }))), "#app");
        Click();

        // While its branch is there, it runs in the scope that added it.
        Global("keydown");
        clock.Advance(10);
        Assert.Equal(["branch", "after branch"], seen);

        // Then in its component: Use, timers and errors go there rather than nowhere.
        seen.Clear();
        editing.Value = true;
        Global("keydown");
        clock.Advance(10);
        Assert.Equal(["component", "after component"], seen);

        fail = true;
        Global("keydown");

        Assert.Equal(["bad key"], errors);
        Assert.Empty(Dom.GlobalListeners);
    }

    [Fact]
    public void A_resize_observation_that_outlived_its_branch_reads_context_from_its_component()
    {
        var seen = new List<string>();
        App.Mount(new Lambda(() =>
        {
            Provide(Theme, "component");
            var box = Div();
            return Div(box, When(() => !editing.Value, () => Provide(Theme, "branch", () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                OnResize(box, _ => seen.Add(Use(Theme)));
            })))));
        }), "#app");
        Click();
        Assert.Single(Dom.ResizeObservers);

        foreach (var handlerId in Dom.ResizeObservers.Keys.ToArray())
        {
            Renderer.Dispatch(handlerId, new DomEvent("resize", "").Encode());
        }

        Assert.Equal(["component"], seen);
    }

    [Fact]
    public void Disposing_a_listener_that_outlived_its_branch_takes_it_out_of_its_component()
    {
        Scope? component = null;
        IDisposable? listener = null;
        App.Mount(new Lambda(() =>
        {
            component = Tracker.CurrentOwner;
            return Div(When(() => !editing.Value, () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                listener = OnDocument("pointerdown", _ => { });
            }))));
        }), "#app");
        Click();
        var holding = OwnedCount(component!);

        Scheduler.Batch(() => listener!.Dispose());

        Assert.Equal(holding - 1, OwnedCount(component!));
        Assert.Empty(Dom.GlobalListeners);

        // Disposed twice, and then with its component: removed once.
        Scheduler.Batch(() => listener!.Dispose());
        mounted.Value = false;
        Assert.Single(Dom.Log, l => l.Op == "RemoveGlobalListener");
    }

    [Fact]
    public void A_listener_a_handler_of_an_inner_component_adds_goes_with_that_component_not_the_outer_one()
    {
        var inner = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => inner.Value, () => new Lambda(() => Div(When(() => !editing.Value,
            () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                OnWindow("keydown", _ => { });
            }))))).Render()))), "#app");
        Click();
        Assert.Single(Dom.GlobalListeners);

        inner.Value = false;

        Assert.Empty(Dom.GlobalListeners);
    }

    [Fact]
    public void A_listener_a_handler_adds_while_its_own_component_is_swapped_out_goes_with_that_component()
    {
        var choice = new Signal<int>(0);
        App.Mount(new Lambda(() => Div(DynamicComponent(() =>
        {
            var c = choice.Value;
            return () => new Lambda(() => Button("b" + c, OnClick(() =>
            {
                choice.Value = c + 1;
                OnWindow("keydown", _ => { });
            })));
        }))), "#app");

        Click();
        Click();

        Assert.Empty(Dom.GlobalListeners);
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "RemoveGlobalListener"));
    }

    [Fact]
    public void A_listener_OnMount_adds_in_a_branch_goes_with_that_branch_not_its_component()
    {
        App.Mount(new Lambda(() => Div(When(() => !editing.Value, () =>
        {
            var box = Div();
            OnMount(() =>
            {
                OnWindow("resize", _ => { });
                OnResize(box, _ => { });
            });
            return box;
        }))), "#app");
        Assert.Single(Dom.GlobalListeners);
        Assert.Single(Dom.ResizeObservers);

        editing.Value = true;
        Assert.Empty(Dom.GlobalListeners);
        Assert.Empty(Dom.ResizeObservers);

        editing.Value = false;
        Assert.Single(Dom.GlobalListeners);
        Assert.Single(Dom.ResizeObservers);
    }

    [Fact]
    public void What_OnMount_and_a_branch_handler_of_one_component_add_goes_with_that_component()
    {
        App.Mount(new Lambda(() => Div(When(() => mounted.Value, () => new Lambda(() =>
        {
            OnMount(() => OnWindow("keydown", _ => { }));
            return Div(When(() => !editing.Value, () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                OnDocument("pointerdown", _ => { });
            }))));
        }).Render()))), "#app");
        Assert.Single(Dom.GlobalListeners);

        Click();
        Assert.Equal(2, Dom.GlobalListeners.Count);

        mounted.Value = false;
        Assert.Empty(Dom.GlobalListeners);
    }

    [Fact]
    public void In_a_list_row_a_listener_outlives_the_rows_branch_and_goes_with_the_row()
    {
        var items = new Signal<IReadOnlyList<int>>([1, 2]);
        var open = new Signal<int>(0);
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(When(() => open.Value != i, () => Button("edit " + i,
            OnClick(() =>
            {
                open.Value = i;
                OnWindow("keydown", _ => { });
            }))))))), "#app");

        Click(0);
        Assert.Single(Dom.GlobalListeners);
        Assert.Single(Dom.QueryAll("button"));

        // Its row stays while another row opens; the first listener stays with its row.
        Click(0);
        Assert.Equal(2, Dom.GlobalListeners.Count);

        items.Value = [2];
        Assert.Single(Dom.GlobalListeners);

        items.Value = [];
        Assert.Empty(Dom.GlobalListeners);
    }

    [Fact]
    public void A_listener_a_row_handler_adds_while_removing_its_own_row_goes_with_the_row()
    {
        var items = new Signal<IReadOnlyList<int>>([1, 2]);
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(Button("remove " + i, OnClick(() =>
        {
            items.Value = items.Peek().Where(x => x != i).ToArray();
            OnWindow("keydown", _ => { });
        })))))), "#app");

        Click(0);

        Assert.Empty(Dom.GlobalListeners);
        Assert.Single(Dom.Log, l => l.Op == "RemoveGlobalListener");
    }
}

/// <summary><see cref="Scope.Unregister"/>: what a scope disposes, and in which order, after some of it was taken out.</summary>
public class ScopeUnregisterTests
{
    private sealed class Owned(string name, List<string> log) : IDisposable
    {
        public void Dispose() => log.Add(name);
    }

    private readonly List<string> log = new();

    private Owned[] Register(Scope scope, params string[] names)
    {
        var owned = names.Select(n => new Owned(n, log)).ToArray();
        foreach (var o in owned)
        {
            scope.Register(o);
        }

        return owned;
    }

    [Fact]
    public void Taking_out_the_only_one_leaves_nothing_to_dispose()
    {
        var scope = new Scope((Scope?)null);
        var a = Register(scope, "a")[0];

        scope.Unregister(a);
        scope.Dispose();

        Assert.Empty(log);
    }

    [Theory]
    [InlineData("a", "c b")]
    [InlineData("b", "c a")]
    [InlineData("c", "b a")]
    [InlineData("x", "c b a")]
    public void Taking_one_out_keeps_the_others_in_reverse_order(string name, string disposed)
    {
        var scope = new Scope((Scope?)null);
        var owned = Register(scope, "a", "b", "c");

        // "x" was never registered.
        scope.Unregister(name == "x" ? new Owned("x", log) : owned[name[0] - 'a']);
        scope.Dispose();

        Assert.Equal(disposed, string.Join(" ", log));
    }

    [Fact]
    public void A_slot_freed_at_the_end_is_used_by_the_next_registration()
    {
        var scope = new Scope((Scope?)null);
        var owned = Register(scope, "a", "b", "c");

        scope.Unregister(owned[2]);
        Register(scope, "d");
        scope.Dispose();

        Assert.Equal("d b a", string.Join(" ", log));
    }

    [Fact]
    public void Many_taken_out_past_the_first_array_keep_their_order()
    {
        var scope = new Scope((Scope?)null);
        var owned = Register(scope, Enumerable.Range(0, 20).Select(i => i.ToString()).ToArray());

        foreach (var o in owned.Where((_, i) => i % 2 == 0))
        {
            scope.Unregister(o);
        }

        scope.Dispose();

        Assert.Equal(string.Join(" ", Enumerable.Range(0, 20).Where(i => i % 2 == 1).Reverse()), string.Join(" ", log));
    }

    [Fact]
    public void Taking_out_while_the_scope_is_being_disposed_changes_nothing()
    {
        var scope = new Scope((Scope?)null);
        scope.Register(new Owned("a", log));
        var b = new Owned("b", log);
        scope.Register(b);
        scope.Register(new Callback(() =>
        {
            log.Add("c");
            scope.Unregister(b);
        }));

        scope.Dispose();

        Assert.Equal("c b a", string.Join(" ", log));
    }

    [Fact]
    public void Taking_out_of_an_empty_scope_does_nothing()
    {
        var scope = new Scope((Scope?)null);

        scope.Unregister(new Owned("a", log));
        scope.Dispose();

        Assert.Empty(log);
    }

    private sealed class Callback(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
