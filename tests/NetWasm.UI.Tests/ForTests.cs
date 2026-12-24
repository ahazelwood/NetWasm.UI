using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class ForTests : RendererTest
{
    private sealed class ListView : Component
    {
        public readonly Signal<IReadOnlyList<int>> Items;

        public ListView(params int[] items) => Items = new Signal<IReadOnlyList<int>>(items);

        protected override Node Build() =>
            Ul(Each(Items, i => i, i => Li(i.ToString())));
    }

    private void Set(ListView view, params int[] items) => view.Items.Value = items;

    private static string Items(string html) =>
        html.Replace("<ul>", "").Replace("</ul>", "").Replace("<!---->", "").Replace("<li>", "").Replace("</li>", ",").TrimEnd(',');

    [Fact]
    public void Renders_initial_items_in_order()
    {
        App.Mount(new ListView(1, 2, 3), "#app");
        Assert.Equal("<ul><li>1</li><li>2</li><li>3</li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void New_items_are_built_in_list_order()
    {
        // What a row registers as it is built (a listbox option, say) has to come in the order the rows are shown.
        var built = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Host(() => Ul(Each(items, i => i, i =>
        {
            built.Add(i);
            return Li(i.ToString());
        }))), "#app");
        Assert.Equal([1, 2, 3], built);

        built.Clear();
        items.Value = new[] { 4, 5, 6 };
        Assert.Equal([4, 5, 6], built);

        built.Clear();
        items.Value = new[] { 7, 4, 8, 9, 6 };
        Assert.Equal([7, 8, 9], built);
        Assert.Equal("7,4,8,9,6", Items(Dom.Html));
    }

    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    [Fact]
    public void Appends_without_touching_existing_nodes()
    {
        var v = new ListView(1, 2);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 1, 2, 3);

        Assert.Equal("1,2,3", Items(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "InsertBefore" && l.Detail.StartsWith("1 ") || l.Op == "Remove");
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));
    }

    [Fact]
    public void Prepends_and_removes()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");
        var countBefore = Dom.Nodes.Count;

        Set(v, 0, 1, 3);

        Assert.Equal("0,1,3", Items(Dom.Html));
        // One item removed (li + text = 2 handles) and one added: same handle count.
        Assert.Equal(countBefore, Dom.Nodes.Count);
    }

    [Fact]
    public void Reorders_with_minimal_moves()
    {
        var v = new ListView(1, 2, 3, 4);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 4, 1, 2, 3);

        Assert.Equal("4,1,2,3", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "CreateElement");
    }

    [Fact]
    public void Reverses()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");

        Set(v, 3, 2, 1);

        Assert.Equal("3,2,1", Items(Dom.Html));
    }

    [Fact]
    public void Clears_and_refills()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");

        Set(v);
        Assert.Equal("<ul><!----></ul>", Dom.Html);

        Set(v, 7, 8);
        Assert.Equal("7,8", Items(Dom.Html));
    }

    [Theory]
    [InlineData(new[] { 9 }, "1,9,5")]          // middle replaced: range ends at the suffix item
    [InlineData(new int[0], "1,5")]              // middle dropped
    public void Drops_a_run_of_items_with_one_range_op(int[] middle, string expected)
    {
        var v = new ListView(1, 2, 3, 4, 5);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, [1, .. middle, 5]);

        Assert.Equal(expected, Items(Dom.Html));
        Assert.Single(Dom.Log, l => l.Op == "RemoveRange");
        Assert.DoesNotContain(Dom.Log, l => l.Op == "Remove");
    }

    [Fact]
    public void Removes_items_one_by_one_when_some_of_the_middle_survives()
    {
        var v = new ListView(1, 2, 3, 4);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 3, 1);

        Assert.Equal("3,1", Items(Dom.Html));
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "Remove"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "RemoveRange");
    }

    // Every leaving row goes by its own op, all of them before any row is released: one sequence of removals, which the
    // browser host may do in the order its engine prefers (dom.mjs, removeFromEnd).
    private void AssertRemovedOneByOneBeforeAnyRelease(int rows)
    {
        var ops = Dom.Log.Select(l => l.Op).ToList();
        Assert.Equal(rows, ops.Count(o => o == "Remove"));
        Assert.DoesNotContain("RemoveRange", ops);
        var released = ops.FindIndex(o => o.StartsWith("Release", StringComparison.Ordinal));
        Assert.True(released >= 0);
        Assert.True(released > ops.LastIndexOf("Remove"));
    }

    [Fact]
    public void Rows_around_a_few_survivors_all_leave_before_any_is_released()
    {
        var v = new ListView(Enumerable.Range(0, 20).ToArray());
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 1, 2, 3);

        Assert.Equal("1,2,3", Items(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "InsertBefore" or "CreateElement");
        AssertRemovedOneByOneBeforeAnyRelease(17);
    }

    [Fact]
    public void Rows_between_survivors_spread_through_the_list_all_leave_before_any_is_released()
    {
        var v = new ListView(Enumerable.Range(0, 20).ToArray());
        App.Mount(v, "#app");
        Dom.Log.Clear();

        // The prefix 0 and suffix 19 stay, and 10 between them.
        Set(v, 0, 10, 19);

        Assert.Equal("0,10,19", Items(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "InsertBefore");
        AssertRemovedOneByOneBeforeAnyRelease(17);
    }

    [Fact]
    public void Rows_removed_around_survivors_that_move_and_new_rows_end_in_the_new_order()
    {
        var v = new ListView(Enumerable.Range(0, 12).ToArray());
        App.Mount(v, "#app");
        Dom.Log.Clear();

        // 2, 5 and 11 stay and move around a new row.
        Set(v, 11, 99, 5, 2);

        Assert.Equal("11,99,5,2", Items(Dom.Html));
        AssertRemovedOneByOneBeforeAnyRelease(9);
    }

    [Fact]
    public void Rows_that_stay_around_removed_runs_keep_their_nodes_and_their_bindings()
    {
        var labels = Enumerable.Range(0, 10).Select(i => new Signal<string>("r" + i)).ToArray();
        var items = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 10).ToArray());
        var built = 0;
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i =>
        {
            built++;
            return Li(Text(() => labels[i].Value));
        }))), "#app");
        built = 0;

        items.Value = new[] { 3, 7 };
        Assert.Equal(0, built);
        labels[3].Value = "three";
        labels[7].Value = "seven";
        Assert.Equal("three,seven", Items(Dom.Html));
    }

    [Fact]
    public void Each_row_of_a_removed_run_is_disposed()
    {
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 8).ToArray());
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i =>
        {
            OnCleanup(() => disposed.Add(i));
            return Li(i.ToString());
        }))), "#app");

        items.Value = new[] { 2, 5 };

        Assert.Equal([0, 1, 3, 4, 6, 7], disposed);
    }

    [Fact]
    public void Animated_exit_still_removes_the_rows_around_survivors_one_by_one()
    {
        var items = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 10).ToArray());
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(i.ToString())).AnimateExit())), "#app");

        Dom.Log.Clear();
        items.Value = new[] { 4 };

        Assert.Equal(9, Dom.Log.Count(l => l.Op == "RemoveAnimated"));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");
    }

    // A list of 8 rows whose row 3 throws when it is cleaned up, with App.OnError rethrowing, as an app's may.
    private (Signal<IReadOnlyList<int>> Items, List<int> Disposed) MountWithThrowingCleanup(Signal<bool>? shown = null)
    {
        App.OnError = ex => throw ex;
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 8).ToArray());
        Node List() => Ul(Each(items, i => i, i =>
        {
            OnCleanup(() =>
            {
                if (i == 3)
                {
                    throw new InvalidOperationException("cleanup");
                }

                disposed.Add(i);
            });
            return Li(i.ToString());
        }));
        App.Mount(new Host(() => shown is null ? List() : Div(When(() => shown.Value, List))), "#app");
        return (items, disposed);
    }

    [Theory]
    [InlineData("2,5", "0,1,4,6,7")]        // some rows stay
    [InlineData("20,21", "0,1,2,4,5,6,7")]  // none stays
    [InlineData("", "0,1,2,4,5,6,7")]       // cleared
    public void A_cleanup_that_throws_leaves_the_list_whole(string next, string others)
    {
        static int[] Keys(string keys) => keys.Length == 0 ? [] : keys.Split(',').Select(int.Parse).ToArray();
        var (items, disposed) = MountWithThrowingCleanup();

        var error = Record.Exception(() => items.Value = Keys(next));

        // The error still comes out, after every other row that left was disposed and the list has its new rows. (An
        // App.OnError that throws ends the update before its output is sent, whatever failed; it waits for the next one.)
        Assert.Equal("cleanup", error?.Message);
        Assert.Equal(others, string.Join(',', disposed));
        Renderer.Flush();
        Assert.Equal(next, Items(Dom.Html));

        // And the next change works from there.
        items.Value = new[] { 5, 9 };
        Assert.Equal("5,9", Items(Dom.Html));
    }

    [Fact]
    public void A_cleanup_that_throws_as_its_row_is_rendered_again_leaves_the_new_row_in_place()
    {
        App.OnError = ex => throw ex;
        var throws = true;
        var items = new Signal<IReadOnlyList<(int Id, string Text)>>(new[] { (1, "a"), (2, "b") });
        App.Mount(new Host(() => Ul(Each(items, i => i.Id, i =>
        {
            OnCleanup(() =>
            {
                if (throws)
                {
                    throws = false;
                    throw new InvalidOperationException("cleanup");
                }
            });
            return Li(i.Text);
        }))), "#app");

        var error = Record.Exception(() => items.Value = new[] { (1, "A"), (2, "b") });

        Assert.Equal("cleanup", error?.Message);
        Renderer.Flush();
        Assert.Equal("A,b", Items(Dom.Html));
        items.Value = new[] { (2, "b"), (1, "AA") };
        Assert.Equal("b,AA", Items(Dom.Html));
    }

    [Fact]
    public void A_cleanup_that_throws_as_the_list_goes_does_not_stop_the_other_rows_cleanup()
    {
        var shown = new Signal<bool>(true);
        var (_, disposed) = MountWithThrowingCleanup(shown);

        var error = Record.Exception(() => shown.Value = false);

        Assert.Equal("cleanup", error?.Message);
        Assert.Equal([7, 6, 5, 4, 2, 1, 0], disposed);
    }

    [Fact]
    public void The_first_of_two_cleanup_errors_comes_out()
    {
        App.OnError = ex => throw ex;
        var items = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 6).ToArray());
        App.Mount(new Host(() => Ul(Each(items, i => i, i =>
        {
            OnCleanup(() => { if (i is 1 or 4) { throw new InvalidOperationException("cleanup " + i); } });
            return Li(i.ToString());
        }))), "#app");

        Assert.Equal("cleanup 1", Record.Exception(() => items.Value = new[] { 0, 5 })?.Message);
        Renderer.Flush();
        Assert.Equal("0,5", Items(Dom.Html));
    }

    [Theory]
    [InlineData(false)]     // row 2 leaves, and its cleanup throws
    [InlineData(true)]      // row 1 is rendered again, and its old content's cleanup throws
    public void A_cleanup_that_throws_does_not_keep_rows_from_showing_their_new_items(bool rendered)
    {
        App.OnError = ex => throw ex;
        var throws = true;
        var items = new Signal<IReadOnlyList<(int Id, string Text)>>(new[] { (1, "a"), (2, "b"), (3, "c") });
        App.Mount(new Host(() => Ul(Each(items, i => i.Id, i =>
        {
            OnCleanup(() =>
            {
                if (throws && i.Id == (rendered ? 1 : 2))
                {
                    throws = false;
                    throw new InvalidOperationException("cleanup");
                }
            });
            return Li(i.Text);
        }))), "#app");

        var next = rendered ? new[] { (1, "A"), (2, "B"), (3, "C") } : new[] { (1, "A"), (3, "C") };
        Assert.Equal("cleanup", Record.Exception(() => items.Value = next)?.Message);
        Renderer.Flush();
        Assert.Equal(rendered ? "A,B,C" : "A,C", Items(Dom.Html));
    }

    // A list whose row 9 throws as it is rendered, and whose rows report their cleanup.
    private Node ListWithThrowingRender(Signal<IReadOnlyList<int>> items, List<int> disposed, Func<int, bool> cleanupThrows) =>
        Ul(Each(items, i => i, i =>
        {
            if (i == 9)
            {
                throw new InvalidOperationException("render");
            }

            OnCleanup(() =>
            {
                disposed.Add(i);
                if (cleanupThrows(i))
                {
                    throw new InvalidOperationException("cleanup");
                }
            });
            return Li(i.ToString());
        }));

    [Fact]
    public void A_boundary_around_a_list_shows_its_fallback_when_a_row_left_and_a_new_rows_render_throws()
    {
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        App.Mount(new Host(() => Div(ErrorBoundary(() => ListWithThrowingRender(items, disposed, _ => false), e => Span("failed: " + e.Message)))), "#app");

        items.Value = new[] { 9, 2 };

        Assert.Contains("failed: render", Dom.Html);
        Assert.Equal([1, 2], disposed);
    }

    [Fact]
    public void A_list_whose_change_failed_in_a_rows_render_shows_the_right_rows_after_the_next_change()
    {
        App.OnError = _ => { };
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 0, 1, 2 });
        App.Mount(new Host(() => ListWithThrowingRender(items, disposed, _ => false)), "#app");

        // 1 and 2 leave, then 9 throws. Were their slots released again by the next change, two new rows would share one.
        items.Value = new[] { 9, 0 };
        items.Value = new[] { 11, 12, 13, 14 };
        Assert.Equal("11,12,13,14", Items(Dom.Html));
        Assert.Equal([1, 2, 0], disposed);

        items.Value = new[] { 14, 12 };
        Assert.Equal("14,12", Items(Dom.Html));
        Assert.Equal([1, 2, 0, 11, 13], disposed);
    }

    [Fact]
    public void A_cleanup_error_of_a_change_that_failed_in_a_rows_render_does_not_come_out_as_the_list_goes()
    {
        App.OnError = ex => throw ex;
        var disposed = new List<int>();
        var shown = new Signal<bool>(true);
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        App.Mount(new Host(() => Div(When(() => shown.Value, () => ListWithThrowingRender(items, disposed, i => i == 1)))), "#app");

        Assert.Equal("render", Record.Exception(() => items.Value = new[] { 9, 2 })?.Message);
        Assert.Null(Record.Exception(() => shown.Value = false));
        Assert.Equal([1, 2], disposed);
    }

    [Fact]
    public void A_cleanup_that_throws_as_a_failed_change_is_undone_does_not_stop_the_undo()
    {
        App.OnError = ex => throw ex;
        var disposed = new List<int>();
        var throws = true;
        var items = new Signal<IReadOnlyList<int>>(new[] { 1 });
        App.Mount(new Host(() => ListWithThrowingRender(items, disposed, i => i == 2 && throws)), "#app");

        // 2, 3 and 4 are built, then 9 throws. 2's cleanup throws too, as the three are taken back.
        Assert.Equal("render", Record.Exception(() => items.Value = new[] { 1, 2, 3, 4, 9 })?.Message);
        Assert.Equal([2, 3, 4], disposed);

        // Were 3's key still known, this would report it as a duplicate.
        throws = false;
        items.Value = new[] { 1, 2, 3, 4 };
        Assert.Equal("1,2,3,4", Items(Dom.Html));
    }

    [Theory]
    [InlineData(false)]     // a new row
    [InlineData(true)]      // a row rendered again in place for its new item
    public void A_row_whose_render_and_cleanup_both_throw_reports_the_render(bool inPlace)
    {
        App.OnError = ex => throw ex;
        var items = new Signal<IReadOnlyList<(int Id, string Text)>>(new[] { (1, "a"), (2, "b") });
        App.Mount(new Host(() => Ul(Each(items, i => i.Id, i =>
        {
            if (i.Text == "bad")
            {
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
                throw new InvalidOperationException("render");
            }

            return Li(i.Text);
        }))), "#app");

        Assert.Equal("render", Record.Exception(() => items.Value = new[] { (1, "a"), (inPlace ? 2 : 3, "bad") })?.Message);

        items.Value = new[] { (1, "a"), (2, "B"), (3, "c") };
        Assert.Equal("a,B,c", Items(Dom.Html));
    }

    [Theory]
    [InlineData("1,4")]     // some rows stay
    [InlineData("4,5")]     // none stays
    [InlineData("")]
    public void A_row_cleanup_that_unmounts_the_app_ends_the_change(string next)
    {
        var built = new List<int>();
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Host(() => Ul(Each(items, i => i, i =>
        {
            built.Add(i);
            OnCleanup(() =>
            {
                disposed.Add(i);
                if (i == 2)
                {
                    App.Unmount();
                }
            });
            return Li(i.ToString());
        }))), "#app");
        built.Clear();

        Assert.Null(Record.Exception(() => items.Value = next.Length == 0 ? [] : next.Split(',').Select(int.Parse).ToArray()));
        Assert.Empty(built);
        Assert.Equal([1, 2, 3], disposed.Order());
    }

    [Fact]
    public void A_row_rendered_again_whose_old_cleanup_unmounts_the_app_ends_the_change()
    {
        var built = new List<string>();
        var items = new Signal<IReadOnlyList<(int Id, string Text)>>(new[] { (1, "a"), (2, "b"), (3, "c") });
        App.Mount(new Host(() => Ul(Each(items, i => i.Id, i =>
        {
            built.Add(i.Text);
            OnCleanup(() => { if (i.Id == 2) { App.Unmount(); } });
            return Li(i.Text);
        }))), "#app");
        built.Clear();

        Assert.Null(Record.Exception(() => items.Value = new[] { (1, "A"), (2, "B"), (3, "C") }));
        Assert.Equal(["A"], built);
    }

    [Fact]
    public void With_no_error_handler_a_failed_change_throws_the_renders_error_not_a_cleanups()
    {
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        App.Mount(new Host(() => ListWithThrowingRender(items, disposed, i => i == 5)), "#app");

        // 5 and 7 are built, then 9 throws, and 5's cleanup throws as the two are taken back.
        Assert.Equal("render", Record.Exception(() => items.Value = new[] { 2, 5, 7, 9 })?.Message);
        Assert.Equal([1, 5, 7], disposed);
        Assert.Equal("2", Items(Dom.Html));

        items.Value = new[] { 7, 2, 5 };
        Assert.Equal("7,2,5", Items(Dom.Html));
    }

    [Theory]
    [InlineData(false)]     // a row's own cleanup, whose error never goes to a boundary
    [InlineData(true)]      // the cleanup of an effect in the row, whose error does
    public void A_boundary_around_a_list_shows_the_renders_error_and_a_cleanups_is_thrown(bool inEffect)
    {
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        App.Mount(new Host(() => Div(ErrorBoundary(() => Ul(Each(items, i => i, i =>
        {
            if (i == 9)
            {
                throw new InvalidOperationException("render");
            }

            void Register() => OnCleanup(() => { if (i == 5) { throw new InvalidOperationException("cleanup"); } });
            if (inEffect)
            {
                _ = new Effect(Register);
            }
            else
            {
                Register();
            }

            return Li(i.ToString());
        })), e => Span("failed: " + e.Message)))), "#app");

        var error = Record.Exception(() => items.Value = new[] { 2, 5, 7, 9 });

        Assert.Contains("failed: render", Dom.Html);
        Assert.Equal("cleanup", error?.Message);

        // It was thrown once: the next update has none left.
        Assert.Null(Record.Exception(() => items.Value = new[] { 1 }));
    }

    [Fact]
    public void An_error_handler_gets_the_renders_error_and_the_cleanups()
    {
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        App.Mount(new Host(() => ListWithThrowingRender(items, [], i => i == 5)), "#app");

        items.Value = new[] { 2, 5, 7, 9 };

        Assert.Equal(["cleanup", "render"], errors);
    }

    [Fact]
    public void A_list_that_fails_as_it_is_first_shown_throws_the_renders_error_not_a_cleanups()
    {
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 5, 9 });

        var error = Record.Exception(() => App.Mount(new Host(() => ListWithThrowingRender(items, disposed, i => i == 5)), "#app"));

        Assert.Equal("render", error?.Message);
        Assert.Equal([5], disposed);
    }

    [Theory]
    [InlineData(false)]     // a new row
    [InlineData(true)]      // a row rendered again in place for its new item
    public void With_no_error_handler_a_row_whose_render_and_cleanup_both_throw_reports_the_render(bool inPlace)
    {
        var items = new Signal<IReadOnlyList<(int Id, string Text)>>(new[] { (1, "a"), (2, "b") });
        App.Mount(new Host(() => Ul(Each(items, i => i.Id, i =>
        {
            if (i.Text == "bad")
            {
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
                throw new InvalidOperationException("render");
            }

            return Li(i.Text);
        }))), "#app");

        Assert.Equal("render", Record.Exception(() => items.Value = new[] { (1, "a"), (inPlace ? 2 : 3, "bad") })?.Message);
        Assert.Equal("a", Items(Dom.Html));
    }

    [Fact]
    public void A_key_whose_cleanup_threw_can_come_back_with_a_new_row_before_it()
    {
        App.OnError = ex => throw ex;
        var disposed = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Host(() => ListWithThrowingRender(items, disposed, i => i == 2)), "#app");
        Assert.Equal("cleanup", Record.Exception(() => items.Value = new[] { 1, 3 })?.Message);

        items.Value = new[] { 8, 1, 2, 3 };

        Assert.Equal("8,1,2,3", Items(Dom.Html));
        Assert.Equal([2], disposed);
    }

    [Fact]
    public void Item_level_reactivity_survives_reorder()
    {
        var a = new Signal<string>("a");
        var b = new Signal<string>("b");
        var items = new Signal<IReadOnlyList<Signal<string>>>(new[] { a, b });
        App.Mount(new Lambda(() => Ul(Each(items, s => s, s => Li(Text(() => s.Value))))), "#app");

        items.Value = new[] { b, a };
        a.Value = "A!";

        Assert.Equal("<ul><li>b</li><li>A!</li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void Removed_item_stops_reacting()
    {
        var a = new Signal<string>("a");
        var items = new Signal<IReadOnlyList<Signal<string>>>(new[] { a });
        App.Mount(new Lambda(() => Ul(Each(items, s => s, s => Li(Text(() => s.Value))))), "#app");

        items.Value = Array.Empty<Signal<string>>();
        Dom.Log.Clear();
        a.Value = "changed";

        Assert.Empty(Dom.Log);
    }

    [Fact]
    public void Duplicate_keys_throw()
    {
        var v = new ListView(1, 1);
        Assert.Throws<InvalidOperationException>(() => App.Mount(v, "#app"));
    }

    [Fact]
    public void Duplicate_of_an_unchanged_prefix_key_throws_before_touching_the_dom()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Assert.Throws<InvalidOperationException>(() => Set(v, 1, 2, 1, 3));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "InsertBefore" or "CloneTemplate" or "CreateElement");
    }

    [Fact]
    public void Duplicate_of_a_kept_key_in_a_list_that_replaces_the_rest_throws_before_touching_the_dom()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        // 1 stays where it is, 2 and 3 go and nothing of them survives; the second 1 is the duplicate.
        Assert.Throws<InvalidOperationException>(() => Set(v, 1, 8, 1, 9));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange" or "InsertBefore" or "CloneTemplate" or "CreateElement");
    }

    [Fact]
    public void A_list_replaced_by_new_keys_detaches_the_old_rows_with_one_op_and_builds_the_new_ones()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 7, 8, 9, 10);

        Assert.Equal("7,8,9,10", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "RemoveRange"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "Remove");
    }

    [Fact]
    public void Swapping_two_rows_moves_only_those()
    {
        var v = new ListView(1, 2, 3, 4, 5, 6);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 1, 5, 3, 4, 2, 6);

        Assert.Equal("1,5,3,4,2,6", Items(Dom.Html));
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "InsertBefore"));
    }

    [Fact]
    public void Random_updates_keep_dom_order_in_sync()
    {
        var random = new Random(1234);
        var v = new ListView();
        App.Mount(v, "#app");
        for (var round = 0; round < 300; round++)
        {
            // Mix of keep-prefix, keep-suffix, shuffles, inserts and removals.
            var pool = Enumerable.Range(0, 12).Where(_ => random.Next(3) > 0).ToList();
            var next = random.Next(4) switch
            {
                0 => pool,
                1 => pool.OrderBy(_ => random.Next()).ToList(),
                2 => pool.Take(pool.Count / 2).Concat(pool.Skip(pool.Count / 2).OrderBy(_ => random.Next())).ToList(),
                _ => pool.Skip(pool.Count / 2).OrderBy(_ => random.Next()).Concat(pool.Take(pool.Count / 2)).ToList(),
            };

            Set(v, next.ToArray());

            Assert.Equal(string.Join(",", next), Items(Dom.Html));
        }
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }

    [Fact]
    public void Animated_exit_marks_items_open_and_removes_them_one_by_one()
    {
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(i.ToString())).AnimateExit())), "#app");
        Assert.Equal(3, Dom.Html.Split("data-state=\"open\"").Length - 1);

        Dom.Log.Clear();
        items.Value = new[] { 4, 5 };
        Assert.Equal(3, Dom.Log.Count(l => l.Op == "RemoveAnimated"));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");

        Dom.Log.Clear();
        items.Value = Array.Empty<int>();
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "RemoveAnimated"));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");
        Assert.Equal("<ul><!----></ul>", Dom.Html);
    }

    [Fact]
    public void Animated_exit_on_a_branch_marks_it_open_and_removes_it_with_the_animated_op()
    {
        var visible = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => visible.Value, () => P("x"), () => Span("y")).AnimateExit())), "#app");
        Assert.Contains("<p data-state=\"open\">x</p>", Dom.Html);

        Dom.Log.Clear();
        visible.Value = false;
        Assert.Single(Dom.Log, l => l.Op == "RemoveAnimated");
        Assert.DoesNotContain(Dom.Log, l => l.Op == "Remove");
        Assert.Contains("<span data-state=\"open\">y</span>", Dom.Html);
        Assert.DoesNotContain("<p", Dom.Html);
    }

    [Fact]
    public void Swapping_two_distant_items_moves_those_two_and_touches_nothing_else()
    {
        var v = new ListView(1, 2, 3, 4, 5, 6);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 1, 5, 3, 4, 2, 6);

        Assert.Equal("1,5,3,4,2,6", Items(Dom.Html));
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "InsertBefore"));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange" or "CreateElement" or "Release");
    }

    [Fact]
    public void Swapping_two_neighbours_moves_one()
    {
        var v = new ListView(1, 2, 3, 4);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v, 1, 3, 2, 4);

        Assert.Equal("1,3,2,4", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));
    }

    [Fact]
    public void An_empty_list_detaches_all_items_with_one_op_and_a_later_list_starts_over()
    {
        var v = new ListView(1, 2, 3);
        App.Mount(v, "#app");
        Dom.Log.Clear();

        Set(v);

        Assert.Equal("", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "RemoveRange"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "Remove");

        Set(v, 3, 1);
        Assert.Equal("3,1", Items(Dom.Html));
    }

    [Fact]
    public void The_dom_follows_the_list_through_a_long_sequence_of_changes()
    {
        // The list keeps its keys and lookup tables from one change to the next; a long seeded sequence of
        // inserts, removals, moves, swaps, reversals and clears must leave the DOM equal to the list every time.
        var random = new Random(20261117);
        var items = new List<int>();
        var next = 1;
        var v = new ListView();
        App.Mount(v, "#app");

        for (var step = 0; step < 400; step++)
        {
            switch (random.Next(8))
            {
                case 0:
                case 1:
                    items.Insert(random.Next(items.Count + 1), next++);
                    break;
                case 2 when items.Count > 0:
                    items.RemoveAt(random.Next(items.Count));
                    break;
                case 3 when items.Count > 1:
                {
                    var a = random.Next(items.Count);
                    var b = random.Next(items.Count);
                    (items[a], items[b]) = (items[b], items[a]);
                    break;
                }
                case 4 when items.Count > 1:
                {
                    var from = random.Next(items.Count);
                    var item = items[from];
                    items.RemoveAt(from);
                    items.Insert(random.Next(items.Count + 1), item);
                    break;
                }
                case 5 when items.Count > 2:
                    items.Reverse();
                    break;
                case 6 when random.Next(6) == 0:
                    items.Clear();
                    break;
                default:
                    for (var i = random.Next(4); i >= 0; i--)
                    {
                        items.Add(next++);
                    }

                    break;
            }

            Set(v, items.ToArray());
            Assert.Equal(string.Join(",", items), Items(Dom.Html));
        }
    }

    private sealed class Person
    {
        public Person(int id, string name)
        {
            Id = id;
            Name = name;
        }

        public int Id { get; }
        public string Name { get; }
    }

    private readonly record struct Point(int Id, string Label);

    private static Signal<IReadOnlyList<Person>> MountPeople(params Person[] people)
    {
        var items = new Signal<IReadOnlyList<Person>>(people);
        App.Mount(new Lambda(() => Ul(Each(items, p => p.Id, p => Li(p.Name)))), "#app");
        return items;
    }

    [Fact]
    public void A_key_with_a_new_item_is_rendered_again_in_place_and_the_others_are_kept()
    {
        var ann = new Person(1, "Ann");
        var cid = new Person(3, "Cid");
        var items = MountPeople(ann, new Person(2, "Bo"), cid);
        var kept = Dom.Nodes.Count;
        Dom.Log.Clear();

        items.Value = new[] { ann, new Person(2, "Bob"), cid };

        Assert.Equal("Ann,Bob,Cid", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "CreateElement"));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "Remove"));
        Assert.Equal(kept, Dom.Nodes.Count);
    }

    [Fact]
    public void The_same_items_are_not_rendered_again()
    {
        var people = new[] { new Person(1, "Ann"), new Person(2, "Bo"), new Person(3, "Cid") };
        var items = MountPeople(people);
        Dom.Log.Clear();

        items.Value = new[] { people[2], people[0], people[1] };

        Assert.Equal("Cid,Ann,Bo", Items(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "CreateElement" or "Remove");
    }

    [Fact]
    public void New_items_and_a_new_order_in_one_update()
    {
        var items = MountPeople(new Person(1, "Ann"), new Person(2, "Bo"), new Person(3, "Cid"), new Person(4, "Dag"));

        items.Value = new[] { new Person(4, "Dag!"), new Person(2, "Bo!"), new Person(5, "Eva"), new Person(1, "Ann!") };

        Assert.Equal("Dag!,Bo!,Eva,Ann!", Items(Dom.Html));
    }

    [Fact]
    public void A_replaced_item_stops_reacting()
    {
        var name = new Signal<string>("Ann");
        var first = new Person(1, "Ann");
        var items = new Signal<IReadOnlyList<Person>>(new[] { first });
        App.Mount(new Lambda(() => Ul(Each(items, p => p.Id, p => Li(Text(() => p == first ? name.Value : p.Name))))), "#app");

        items.Value = new[] { new Person(1, "Bo") };
        Dom.Log.Clear();
        name.Value = "changed";

        Assert.Equal("Bo", Items(Dom.Html));
        Assert.Empty(Dom.Log);
    }

    [Fact]
    public void A_value_type_item_is_rendered_again_only_when_its_value_changes()
    {
        var items = new Signal<IReadOnlyList<Point>>(new[] { new Point(1, "a"), new Point(2, "b") });
        App.Mount(new Lambda(() => Ul(Each(items, p => p.Id, p => Li(p.Label)))), "#app");
        Dom.Log.Clear();

        items.Value = new[] { new Point(1, "a"), new Point(2, "b") };
        Assert.DoesNotContain(Dom.Log, l => l.Op == "CreateElement");

        items.Value = new[] { new Point(1, "a"), new Point(2, "B") };
        Assert.Equal("a,B", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "CreateElement"));
    }

    [Fact]
    public void Items_that_are_their_own_keys_are_kept_when_an_equal_item_comes()
    {
        var items = new Signal<IReadOnlyList<string>>(new[] { "a", "b" });
        App.Mount(new Lambda(() => Ul(TemplateRuntime.Each(() => items, s => Li(s)))), "#app");
        Dom.Log.Clear();

        items.Value = new[] { new string('a', 1), new string('b', 1) };

        Assert.Equal("a,b", Items(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "CreateElement" or "Remove");
    }

    // A row that counts its builds and keeps state of its own, which a rebuild would start over.
    private static Node CountingRow(string label, List<string> built)
    {
        built.Add(label);
        var clicks = new Signal<int>(0);
        return Li(Text(() => label + ":" + clicks.Value), On("click", () => clicks.Value++));
    }

    [Fact]
    public void A_keyed_string_item_is_kept_when_an_equal_string_comes()
    {
        var built = new List<string>();
        var items = new Signal<IReadOnlyList<string>>(new[] { "ann", "bo" });
        App.Mount(new Lambda(() => Ul(Each(items, s => s, s => CountingRow(s, built)))), "#app");
        Fire(Dom.QueryAll("li")[1], "click");
        var before = Dom.QueryAll("li");
        built.Clear();
        Dom.Log.Clear();

        // Equal strings that are other objects, as a list built again or fetched again has.
        items.Value = new[] { new string("ann".AsSpan()), string.Concat("b", "o") };

        Assert.Empty(built);
        Assert.Equal(before, Dom.QueryAll("li"));
        Assert.Equal("ann:0,bo:1", Items(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "CreateElement" or "Remove");
    }

    [Fact]
    public void A_key_whose_string_item_changes_is_rendered_again()
    {
        var built = new List<string>();
        var items = new Signal<IReadOnlyList<string>>(new[] { "ann", "bo" });
        // Keyed by the first letter, so "amy" keeps "ann"'s key with another value.
        App.Mount(new Lambda(() => Ul(Each(items, s => s[0], s => CountingRow(s, built)))), "#app");
        var before = Dom.QueryAll("li");
        built.Clear();

        // "bo" stays the very same object, so only the key whose string changed is built again.
        items.Value = new[] { "amy", items.Value[1] };

        Assert.Equal(["amy"], built);
        Assert.Equal("amy:0,bo:0", Items(Dom.Html));
        Assert.NotSame(before[0], Dom.QueryAll("li")[0]);
        Assert.Same(before[1], Dom.QueryAll("li")[1]);
    }

    [Fact]
    public void Strings_in_a_list_of_objects_are_compared_by_value()
    {
        var built = new List<string>();
        var items = new Signal<IReadOnlyList<object>>(new object[] { "ann", 1 });
        App.Mount(new Lambda(() => Ul(Each(items, o => o.ToString()!, o => CountingRow(o.ToString()!, built)))), "#app");
        built.Clear();

        items.Value = new object[] { new string("ann".AsSpan()), 1 };

        // The string is kept; the boxed int is another object, and an object list compares those by reference.
        Assert.Equal(["1"], built);
    }

    [Fact]
    public void Null_items_are_kept_and_a_null_that_becomes_a_string_is_rendered_again()
    {
        var built = new List<string>();
        var names = new Signal<IReadOnlyList<string?>>(new string?[] { null, "bo" });
        // A null item and the string "-" share a key, so the second update gives that key another item.
        App.Mount(new Lambda(() => Ul(Each(names, s => s ?? "-", s => CountingRow(s ?? "-", built)))), "#app");
        built.Clear();

        names.Value = new string?[] { null, new string("bo".AsSpan()) };
        Assert.Empty(built);
        Assert.Equal("-:0,bo:0", Items(Dom.Html));

        names.Value = new string?[] { "-", "bo" };
        Assert.Equal(["-"], built);

        built.Clear();
        names.Value = new string?[] { null, "bo" };
        Assert.Equal(["-"], built);
    }

    // Two objects with the same Id are equal, as many entity classes have it.
    private sealed class Entity(int id, string name) : IEquatable<Entity>
    {
        public int Id { get; } = id;
        public string Name { get; } = name;

        public bool Equals(Entity? other) => other is not null && other.Id == Id;
        public override bool Equals(object? obj) => Equals(obj as Entity);
        public override int GetHashCode() => Id;
    }

    private sealed record Row(int Id, string Name);

    [Fact]
    public void A_class_that_is_equal_by_id_is_still_rendered_again_for_a_new_object()
    {
        var items = new Signal<IReadOnlyList<Entity>>(new[] { new Entity(1, "Ann") });
        App.Mount(new Lambda(() => Ul(Each(items, e => e.Id, e => Li(e.Name)))), "#app");
        Dom.Log.Clear();

        // A refetch with a changed field: Equals says it is the same entity, but the row has to show the new name.
        items.Value = new[] { new Entity(1, "Anna") };

        Assert.Equal("Anna", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "CreateElement"));
    }

    [Fact]
    public void A_record_is_still_rendered_again_for_a_new_instance()
    {
        var items = new Signal<IReadOnlyList<Row>>(new[] { new Row(1, "Ann") });
        App.Mount(new Lambda(() => Ul(Each(items, r => r.Id, r => Li(r.Name)))), "#app");
        Dom.Log.Clear();

        items.Value = new[] { new Row(1, "Ann") };

        Assert.Equal("Ann", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "CreateElement"));
    }
}
