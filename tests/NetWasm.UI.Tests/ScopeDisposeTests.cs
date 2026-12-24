using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A scope disposes everything it owns even when some of it throws: nothing else holds those children, so one that is
/// skipped keeps its effects and listeners for good.
/// </summary>
public class ScopeDisposeTests : RendererTest
{
    private sealed class Child(string name, List<string> log, Exception? error = null) : IDisposable
    {
        public void Dispose()
        {
            log.Add(name);
            if (error is not null)
            {
                throw error;
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_child_that_throws_does_not_keep_the_others_from_being_disposed(int throwing)
    {
        // Index 0 is the child the scope holds inline, the others are in its array.
        var log = new List<string>();
        var error = new InvalidOperationException("dispose");
        var scope = new Scope((Scope?)null);
        for (var i = 0; i < 4; i++)
        {
            scope.Register(new Child(i.ToString(), log, i == throwing ? error : null));
        }

        Assert.Same(error, Assert.Throws<InvalidOperationException>(scope.Dispose));

        Assert.Equal(["3", "2", "1", "0"], log);
    }

    [Fact]
    public void The_first_error_is_the_one_thrown()
    {
        var log = new List<string>();
        var first = new InvalidOperationException("first");
        var scope = new Scope((Scope?)null);
        scope.Register(new Child("a", log, new InvalidOperationException("last")));
        scope.Register(new Child("b", log, new InvalidOperationException("second")));
        scope.Register(new Child("c", log, first));

        var thrown = Assert.Throws<InvalidOperationException>(scope.Dispose);

        Assert.Same(first, thrown);
        // Rethrown with the trace of the child that failed, not only of the scope.
        Assert.Contains(nameof(Child), thrown.StackTrace);
        Assert.Equal(["c", "b", "a"], log);
    }

    [Fact]
    public void A_scope_whose_child_threw_holds_nothing_and_does_not_dispose_twice()
    {
        var log = new List<string>();
        var key = new object();
        var scope = new Scope((Scope?)null) { ErrorHandler = _ => { } };
        scope.SetContext(key, "value");
        scope.Register(new Child("a", log, new InvalidOperationException("dispose")));

        Assert.Throws<InvalidOperationException>(scope.Dispose);

        Assert.True(scope.IsDisposed);
        Assert.False(scope.TryGetLocalContext(key, out _));
        Assert.Null(scope.ErrorHandler);
        scope.Dispose();
        Assert.Equal(["a"], log);
    }

    [Fact]
    public void An_error_in_a_nested_scope_does_not_stop_the_scopes_around_it()
    {
        var log = new List<string>();
        var error = new InvalidOperationException("dispose");
        var outer = new Scope((Scope?)null);
        outer.Register(new Child("outer first", log));
        var middle = new Scope(outer);
        middle.Register(new Child("middle first", log));
        var inner = new Scope(middle);
        inner.Register(new Child("inner first", log));
        inner.Register(new Child("inner last", log, error));
        middle.Register(new Child("middle last", log));
        outer.Register(new Child("outer last", log));

        Assert.Same(error, Assert.Throws<InvalidOperationException>(outer.Dispose));

        Assert.Equal(["outer last", "middle last", "inner last", "inner first", "middle first", "outer first"], log);
        Assert.True(middle.IsDisposed);
        Assert.True(inner.IsDisposed);
    }

    [Fact]
    public void Effects_of_a_hidden_branch_stop_when_its_cleanup_error_is_rethrown()
    {
        var shown = new Signal<bool>(true);
        var count = new Signal<int>(0);
        var runs = 0;
        App.Mount(
            new Lambda(() => Div(When(() => shown.Value, () =>
            {
                _ = new Effect(() => { _ = count.Value; runs++; });
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
                return P("branch");
            }))),
            "#app");
        App.OnError = ex => throw ex;
        try
        {
            Assert.Throws<InvalidOperationException>(() => shown.Value = false);

            // The error ended the update before its ops were sent.
            Renderer.Flush();
            Assert.Equal("<div><!----></div>", Dom.Html);
            count.Value = 1;
            Assert.Equal(1, runs);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void A_list_row_whose_cleanup_throws_does_not_stop_a_cleanup_registered_before_the_list()
    {
        var shown = new Signal<bool>(true);
        var items = new Signal<IReadOnlyList<int>>(new[] { 0, 1, 2 });
        var log = new List<string>();
        App.Mount(
            new Lambda(() => Div(When(() => shown.Value, () =>
            {
                OnCleanup(() => log.Add("timer"));
                return Ul(Each(items, i => i, i =>
                {
                    OnCleanup(() =>
                    {
                        log.Add($"row {i}");
                        if (i == 1)
                        {
                            throw new InvalidOperationException("cleanup");
                        }
                    });
                    return Li(i.ToString());
                }));
            }))),
            "#app");
        App.OnError = ex => throw ex;
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => shown.Value = false);

            Assert.Equal("cleanup", error.Message);
            Assert.Equal(["row 2", "row 1", "row 0", "timer"], log);
        }
        finally
        {
            App.OnError = null;
        }
    }
}
