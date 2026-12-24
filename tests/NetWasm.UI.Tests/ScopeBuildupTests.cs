using System.Runtime.CompilerServices;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A scope lets go of the scopes inside it that are gone. Content that is replaced again and again (a <c>When</c> that
/// toggles, a route that changes) gets a new scope each time, in a parent that may live as long as the app.
/// </summary>
public class ScopeBuildupTests : RendererTest
{
    private const int Changes = 500;

    // The first eight-entry array of a scope, the entry it holds inline, and the shown content's own scope.
    private const int Bound = 10;

    private readonly List<WeakReference> scopes = new();

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private sealed class Child(int name, List<int> log) : IDisposable
    {
        public void Dispose() => log.Add(name);
    }

    private Node Tracked(string text)
    {
        scopes.Add(new WeakReference(Scope.Current));
        return P(text);
    }

    private void AssertLetGo()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.True(scopes.Count >= Changes, $"only {scopes.Count} scopes were made");
        Assert.InRange(scopes.Count(s => s.IsAlive), 0, Bound);
    }

    // In a frame of its own, so no local of the changes keeps a scope alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Change(Action<int> change)
    {
        for (var i = 1; i <= Changes; i++)
        {
            change(i);
        }
    }

    [Fact]
    public void When_lets_go_of_the_branches_it_replaced()
    {
        var on = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => on.Value, () => Tracked("yes"), () => Tracked("no")))), "#app");

        Change(i => on.Value = i % 2 == 0);

        AssertLetGo();
    }

    [Fact]
    public void A_dynamic_component_lets_go_of_the_ones_it_replaced()
    {
        // The scope the component is made in, not the component's own: that one is only held by this one.
        Component Make(string text)
        {
            _ = Tracked(text);
            return new Lambda(() => P(text));
        }

        Func<Component> a = () => Make("a");
        Func<Component> b = () => Make("b");
        var shown = new Signal<Func<Component>?>(a);
        App.Mount(new Lambda(() => Div(DynamicComponent(() => shown.Value))), "#app");

        Change(i => shown.Value = i % 2 == 0 ? a : b);

        AssertLetGo();
    }

    [Fact]
    public void An_error_boundary_lets_go_of_the_content_it_replaced()
    {
        BoundaryError? caught = null;
        App.Mount(
            new Lambda(() => Div(new ErrorBoundary(
                () =>
                {
                    Tracked("content");
                    throw new InvalidOperationException("build");
                },
                error =>
                {
                    caught = error;
                    return P("fallback");
                }))),
            "#app");

        Change(_ => caught!.Reset());

        AssertLetGo();
    }

    [Fact]
    public void Routes_let_go_of_the_pages_they_replaced()
    {
        var router = Router.Install(new MemoryHistory("/a"));
        App.Mount(
            new Lambda(() => Div(Routes(Route("/a", () => Tracked("a")), Route("/b", () => Tracked("b"))))),
            "#app");

        Change(i => router.Navigate(i % 2 == 0 ? "/a" : "/b"));

        AssertLetGo();
    }

    [Fact]
    public void What_is_still_there_is_kept_and_disposed_in_reverse_order()
    {
        var log = new List<int>();
        var parent = new Scope((Scope?)null);
        var expected = new List<int>();
        for (var i = 0; i < 100; i++)
        {
            // Scopes that are gone, among them the first entry, between a scope and a disposable that stay.
            new Scope(parent).Dispose();
            if (i % 3 == 0)
            {
                new Scope(parent).Register(new Child(i, log));
                expected.Insert(0, i);
            }
            else if (i % 3 == 1)
            {
                parent.Register(new Child(i, log));
                expected.Insert(0, i);
            }
        }

        parent.Dispose();

        Assert.Equal(expected, log);
    }

    [Fact]
    public void Scopes_added_while_the_parent_is_disposed_do_not_disturb_the_rest()
    {
        var log = new List<int>();
        var parent = new Scope((Scope?)null);
        for (var i = 0; i < 6; i++)
        {
            parent.Register(new Child(i, log));
        }

        // Disposed first. What it adds fills the parent's array while the parent walks it.
        parent.Run(() => OnCleanup(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                new Scope(parent).Dispose();
            }
        }));

        parent.Dispose();

        Assert.Equal([5, 4, 3, 2, 1, 0], log);
    }
}
