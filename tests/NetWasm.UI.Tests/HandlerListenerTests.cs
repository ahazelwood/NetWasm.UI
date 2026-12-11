using NetWasm.UI.Reactive;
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
