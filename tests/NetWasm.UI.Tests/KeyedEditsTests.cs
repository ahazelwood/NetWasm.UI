using NetWasm.UI.Dom;
using System.Reflection;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// KeyedList's single-row edits (InsertAt, RemoveAt, MoveTo) and RowBindings.RefreshAt, for a list that reports its
/// changes one at a time instead of handing over a new list to diff. They run on the KeyedList of a mounted For, so
/// rows are built, placed and cleaned up as the list builds them, and after the edits a new list is diffed from the
/// state they left: the edits must keep keys, slots, positions and the DOM in step with each other.
/// </summary>
public class KeyedEditsTests : RendererTest
{
    private sealed record Item(int Id, int Version);

    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private static string Text(string html) =>
        html.Replace("<ul>", "").Replace("</ul>", "").Replace("<!---->", "").Replace("<li>", "").Replace("</li>", ",").TrimEnd(',');

    private static string Expected(IEnumerable<Item> list) => string.Join(",", list.Select(x => $"{x.Id}:{x.Version}"));

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;

    // Live renders by item, and how many times each render was cleaned up.
    private sealed class Tracking
    {
        public readonly Dictionary<Item, int> Live = new(ReferenceEqualityComparer.Instance);
        public int Built;
        public int Cleaned;
    }

    // A row with a negative id throws while it is drawn, so a diff that reaches it stops part way.
    private static Node Row(Item x, Tracking t)
    {
        if (x.Id < 0)
        {
            throw new InvalidOperationException("row " + x.Id);
        }

        t.Built++;
        Assert.True(t.Live.TryAdd(x, 1), $"{x} rendered while already live");
        OnCleanup(() =>
        {
            t.Cleaned++;
            Assert.True(t.Live.Remove(x), $"{x} cleaned up twice or never rendered");
        });
        return Li($"{x.Id}:{x.Version}");
    }

    private sealed class Mounted
    {
        public required Signal<IReadOnlyList<Item>> Items { get; init; }
        public required KeyedList Keyed { get; init; }
        public required Tracking Tracking { get; init; }

        // An insert as the list's owner would make it: the item's key, a render of it, and the item it keeps.
        public bool Insert(int index, Item item) =>
            Keyed.InsertAt(index, item.Id, _ => Row(item, Tracking), _ => item);
    }

    private Mounted Mount(params Item[] initial)
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<Item>>(initial);
        For<Item, int>? list = null;
        App.Mount(new Host(() => Ul(list = Each(items, x => x.Id, x => Row(x, t)))), "#app");
        return new Mounted { Items = items, Keyed = Field<KeyedList>(list!, "keyed"), Tracking = t };
    }

    private static Item[] Items(params int[] ids) => ids.Select(id => new Item(id, 0)).ToArray();

    [Theory]
    [InlineData(0, "9:0,1:0,2:0,3:0")]
    [InlineData(1, "1:0,9:0,2:0,3:0")]
    [InlineData(3, "1:0,2:0,3:0,9:0")]
    public void An_insert_builds_one_row_at_its_index(int index, string expected)
    {
        var m = Mount(Items(1, 2, 3));
        var built = m.Tracking.Built;
        Dom.Log.Clear();

        Assert.True(m.Insert(index, new Item(9, 0)));
        Renderer.Flush();

        Assert.Equal(expected, Text(Dom.Html));
        Assert.Equal(4, m.Keyed.Count);
        Assert.Equal(9, m.Keyed.KeyAt(index));
        Assert.Equal(built + 1, m.Tracking.Built);
        Assert.Single(Dom.Log, l => l.Op == "InsertBefore");
    }

    [Fact]
    public void An_insert_into_an_empty_list_grows_it()
    {
        var m = Mount();

        for (var i = 0; i < 20; i++)
        {
            Assert.True(m.Insert(i, new Item(i, 0)));
        }

        Renderer.Flush();
        Assert.Equal(Expected(Items(Enumerable.Range(0, 20).ToArray())), Text(Dom.Html));
        Assert.Equal(20, m.Keyed.Count);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void An_insert_out_of_range_changes_nothing(int index)
    {
        var m = Mount(Items(1, 2, 3));

        Assert.False(m.Insert(index, new Item(9, 0)));
        Renderer.Flush();

        Assert.Equal("1:0,2:0,3:0", Text(Dom.Html));
        Assert.Equal(3, m.Tracking.Built);
    }

    [Fact]
    public void An_insert_of_a_key_already_here_changes_nothing_and_renders_nothing()
    {
        var m = Mount(Items(1, 2, 3));

        Assert.False(m.Insert(0, new Item(2, 1)));
        Renderer.Flush();

        Assert.Equal("1:0,2:0,3:0", Text(Dom.Html));
        Assert.Equal(3, m.Tracking.Built);
        Assert.Equal(3, m.Keyed.Count);
    }

    [Fact]
    public void An_insert_whose_render_throws_keeps_its_place_until_Finish_which_throws_its_error()
    {
        var m = Mount(Items(1, 2));

        Assert.True(m.Keyed.InsertAt(1, 9, _ => throw new InvalidOperationException("render"), null));
        Assert.Equal(3, m.Keyed.Count);
        Assert.Null(m.Keyed.NodeAt(1));
        Assert.Equal("render", Assert.Throws<InvalidOperationException>(m.Keyed.Finish).Message);
        Renderer.Flush();

        Assert.Equal("1:0,2:0", Text(Dom.Html));
        Assert.Equal(2, m.Keyed.Count);
        Assert.True(m.Insert(1, new Item(9, 0)));
        Renderer.Flush();
        Assert.Equal("1:0,9:0,2:0", Text(Dom.Html));
    }

    [Theory]
    [InlineData(0, "2:0,3:0")]
    [InlineData(1, "1:0,3:0")]
    [InlineData(2, "1:0,2:0")]
    public void A_removal_takes_its_row_off_the_page_and_cleans_it_up_once(int index, string expected)
    {
        var m = Mount(Items(1, 2, 3));
        Dom.Log.Clear();

        Assert.True(m.Keyed.RemoveAt(index));
        Renderer.Flush();

        Assert.Equal(expected, Text(Dom.Html));
        Assert.Equal(2, m.Keyed.Count);
        Assert.Equal(1, m.Tracking.Cleaned);
        Assert.Equal(2, m.Tracking.Live.Count);
        Assert.Single(Dom.Log, l => l.Op == "Remove");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void A_removal_out_of_range_changes_nothing(int index)
    {
        var m = Mount(Items(1, 2, 3));

        Assert.False(m.Keyed.RemoveAt(index));
        Renderer.Flush();

        Assert.Equal("1:0,2:0,3:0", Text(Dom.Html));
        Assert.Equal(0, m.Tracking.Cleaned);
    }

    [Fact]
    public void A_removal_in_a_list_that_animates_exit_lets_the_row_animate_out()
    {
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        For<int, int>? list = null;
        App.Mount(new Host(() => Ul(list = Each(items, i => i, i => Li(i.ToString())).AnimateExit())), "#app");
        var keyed = Field<KeyedList>(list!, "keyed");
        Dom.Log.Clear();

        Assert.True(keyed.RemoveAt(1));
        Renderer.Flush();

        Assert.Single(Dom.Log, l => l.Op == "RemoveAnimated");
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");
        Assert.Equal(2, keyed.Count);
    }

    [Fact]
    public void A_removed_rows_slot_is_reused_so_the_list_does_not_grow()
    {
        var m = Mount(Items(1, 2, 3));
        var slots = Field<Array>(m.Keyed, "slots");

        for (var id = 10; id < 2000; id++)
        {
            Assert.True(m.Keyed.RemoveAt(id % 3));
            Assert.True(m.Insert(id % 3, new Item(id, 0)));
        }

        Assert.Same(slots, Field<Array>(m.Keyed, "slots"));
        Assert.Equal(3, m.Tracking.Live.Count);
    }

    [Fact]
    public void A_cleanup_that_throws_is_kept_for_the_callers_Finish_and_the_list_stays_whole()
    {
        App.OnError = ex => throw ex;
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3, 4 });
        For<int, int>? list = null;
        App.Mount(new Host(() => Ul(list = Each(items, i => i, i =>
        {
            OnCleanup(() =>
            {
                if (i is 2 or 3)
                {
                    throw new InvalidOperationException("cleanup " + i);
                }
            });
            return Li(i.ToString());
        }))), "#app");
        var keyed = Field<KeyedList>(list!, "keyed");

        // Neither removal throws: the caller may have more edits to make, and the list must take them first.
        Assert.True(keyed.RemoveAt(1));
        Assert.True(keyed.RemoveAt(1));
        Renderer.Flush();
        Assert.Equal("1,4", Text(Dom.Html));
        Assert.Equal(2, keyed.Count);

        // The caller's Finish throws the first error once.
        var error = Record.Exception(keyed.Finish);
        Assert.Equal("cleanup 2", error?.Message);
        keyed.Finish();

        // And a diff works from there.
        items.Value = new[] { 4, 5 };
        Assert.Equal("4,5", Text(Dom.Html));
    }

    [Fact]
    public void A_cleanup_that_disposes_the_list_ends_the_removal_and_every_row_is_cleaned_up_once()
    {
        var cleaned = new List<int>();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        For<int, int>? list = null;
        App.Mount(new Host(() => Ul(list = Each(items, i => i, i =>
        {
            OnCleanup(() =>
            {
                cleaned.Add(i);
                if (i == 2)
                {
                    App.Unmount();
                }
            });
            return Li(i.ToString());
        }))), "#app");
        var keyed = Field<KeyedList>(list!, "keyed");

        Assert.True(keyed.RemoveAt(1));
        keyed.Finish();

        Assert.True(keyed.IsDisposed);
        Assert.Equal(0, keyed.Count);
        Assert.Equal([1, 2, 3], cleaned.Order());
    }

    [Fact]
    public void An_insert_whose_render_unmounts_the_app_leaves_the_list_empty_and_cleans_the_new_row_up()
    {
        var m = Mount(Items(1, 2));

        // The render returns normally, but by then the app (and with it the list) is gone.
        Assert.True(m.Keyed.InsertAt(1, 9, _ =>
        {
            var node = Row(new Item(9, 0), m.Tracking);
            App.Unmount();
            return node;
        }, null));
        m.Keyed.Finish();

        Assert.True(m.Keyed.IsDisposed);
        Assert.Equal(0, m.Keyed.Count);
        Assert.Equal(0, Field<int>(m.Keyed, "slotCount"));
        Assert.Empty(m.Tracking.Live);
        Assert.Equal(3, m.Tracking.Cleaned);
    }

    // ---- After a diff in which a row threw: the list holds only the rows on the page, and edits carry on ----

    [Fact]
    public void Edits_after_a_change_whose_new_row_throws_work_on_the_rows_the_page_shows()
    {
        var m = Mount(Items(1, 2, 3));
        // [1, 2, 3] becomes [1, 3, 8, -1]: row 2 leaves, row 8 is built in the slot it left, then row -1 throws and is
        // skipped. The list is [1, 3, 8], as the page shows it, and the slot row -1 had is free again.
        Assert.Throws<InvalidOperationException>(() =>
            m.Items.Value = new[] { m.Items.Peek()[0], m.Items.Peek()[2], new Item(8, 0), new Item(-1, 0) });
        Renderer.Flush();
        Assert.Equal("1:0,3:0,8:0", Text(Dom.Html));
        Assert.Equal(3, m.Keyed.Count);

        // The first insert takes that slot; the key that left can come back as a new row.
        Assert.True(m.Insert(1, new Item(9, 0)));
        Assert.True(m.Insert(0, new Item(2, 1)));
        Renderer.Flush();
        Assert.Equal("2:1,1:0,9:0,3:0,8:0", Text(Dom.Html));

        Assert.True(m.Keyed.MoveTo(0, 3));
        Assert.True(m.Keyed.RemoveAt(1));
        Renderer.Flush();
        Assert.Equal("1:0,3:0,2:1,8:0", Text(Dom.Html));
        Assert.Equal([1, 3, 2, 8], Enumerable.Range(0, m.Keyed.Count).Select(i => (int)m.Keyed.KeyAt(i)));
        Assert.Equal(m.Keyed.Count, m.Tracking.Live.Count);

        // A diff carries on from there, and every row built is cleaned up once.
        m.Items.Value = Items(3, 1, 5);
        Assert.Equal("3:0,1:0,5:0", Text(Dom.Html));
        App.Unmount();
        Assert.Empty(m.Tracking.Live);
        Assert.Equal(m.Tracking.Built, m.Tracking.Cleaned);
    }

    [Fact]
    public void An_insert_whose_render_throws_gives_its_slot_back_and_a_removal_after_it_works()
    {
        var m = Mount(Items(1, 2));

        Assert.True(m.Insert(1, new Item(-1, 0)));
        Assert.Equal(3, Field<int>(m.Keyed, "slotCount"));
        Assert.Throws<InvalidOperationException>(m.Keyed.Finish);
        Assert.Equal(1, Field<int>(m.Keyed, "freeCount"));

        Assert.True(m.Keyed.RemoveAt(1));
        Renderer.Flush();
        Assert.Equal("1:0", Text(Dom.Html));
        Assert.Equal(1, m.Tracking.Cleaned);
        App.Unmount();
        Assert.Equal(m.Tracking.Built, m.Tracking.Cleaned);
    }

    [Fact]
    public void An_insert_into_a_list_whose_key_buffer_is_exactly_full_grows_it()
    {
        // Four rows, then three: positions keep room for four, while the keys now sit in a buffer of exactly three
        // (the order and the spare buffer change places after each diff).
        var m = Mount(Items(1, 2, 3, 4));
        m.Items.Value = Items(1, 2, 3);
        Assert.Equal(3, Field<object[]>(m.Keyed, "order").Length);
        Assert.Equal(4, Field<int[]>(m.Keyed, "at").Length);

        Assert.True(m.Insert(3, new Item(9, 0)));
        Renderer.Flush();

        Assert.Equal("1:0,2:0,3:0,9:0", Text(Dom.Html));
        m.Items.Value = Items(9, 1, 2, 3, 4);
        Assert.Equal("9:0,1:0,2:0,3:0,4:0", Text(Dom.Html));
    }

    [Theory]
    [InlineData(0, 3, "2:0,3:0,4:0,1:0")]
    [InlineData(3, 0, "4:0,1:0,2:0,3:0")]
    [InlineData(1, 2, "1:0,3:0,2:0,4:0")]
    [InlineData(2, 1, "1:0,3:0,2:0,4:0")]
    public void A_move_places_the_row_at_its_new_index_without_building_it_again(int from, int to, string expected)
    {
        var m = Mount(Items(1, 2, 3, 4));
        Dom.Log.Clear();

        Assert.True(m.Keyed.MoveTo(from, to));
        Renderer.Flush();

        Assert.Equal(expected, Text(Dom.Html));
        Assert.Equal(4, m.Tracking.Built);
        Assert.Equal(0, m.Tracking.Cleaned);
        Assert.Single(Dom.Log, l => l.Op == "InsertBefore");
    }

    [Theory]
    [InlineData(2, 2, true)]
    [InlineData(-1, 0, false)]
    [InlineData(0, 4, false)]
    [InlineData(4, 0, false)]
    public void A_move_to_its_own_index_or_out_of_range_changes_nothing(int from, int to, bool fits)
    {
        var m = Mount(Items(1, 2, 3, 4));
        Dom.Log.Clear();

        Assert.Equal(fits, m.Keyed.MoveTo(from, to));
        Renderer.Flush();

        Assert.Equal("1:0,2:0,3:0,4:0", Text(Dom.Html));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "InsertBefore");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Random_edits_keep_the_dom_and_the_list_in_step_and_a_diff_carries_on_from_them(int seed)
    {
        var random = new Random(seed);
        var m = Mount();
        var model = new List<Item>();
        var nextId = 1;

        for (var step = 0; step < 1500; step++)
        {
            switch (random.Next(8))
            {
                case 0 or 1 or 2:
                    if (model.Count < 60)
                    {
                        var item = new Item(nextId++, 0);
                        var at = random.Next(model.Count + 1);
                        Assert.True(m.Insert(at, item));
                        model.Insert(at, item);
                    }

                    break;
                case 3 or 4:
                    if (model.Count > 0)
                    {
                        var at = random.Next(model.Count);
                        Assert.True(m.Keyed.RemoveAt(at));
                        model.RemoveAt(at);
                    }

                    break;
                case 5 or 6:
                    if (model.Count > 0)
                    {
                        var from = random.Next(model.Count);
                        var to = random.Next(model.Count);
                        Assert.True(m.Keyed.MoveTo(from, to));
                        var x = model[from];
                        model.RemoveAt(from);
                        model.Insert(to, x);
                    }

                    break;
                default:
                    // A whole new list, diffed from what the edits left: shuffled, some keys gone, some new.
                    var next = model.Where(_ => random.Next(4) != 0).OrderBy(_ => random.Next()).ToList();
                    for (var n = random.Next(0, 5); n > 0; n--)
                    {
                        next.Insert(random.Next(next.Count + 1), new Item(nextId++, 0));
                    }

                    m.Items.Value = next.ToArray();
                    model = next;
                    break;
            }

            Renderer.Flush();
            Assert.Equal(Expected(model), Text(Dom.Html));
            Assert.Equal(model.Count, m.Keyed.Count);
            Assert.Equal(model.Count, m.Tracking.Live.Count);
            for (var i = 0; i < model.Count; i++)
            {
                Assert.Equal(model[i].Id, m.Keyed.KeyAt(i));
                Assert.Same(model[i], m.Keyed.ItemAt(i));
            }
        }

        App.Unmount();
        Assert.Empty(m.Tracking.Live);
        Assert.Equal(m.Tracking.Built, m.Tracking.Cleaned);
    }

    [Fact]
    public void A_row_an_insert_built_waits_for_its_list_and_never_runs_against_a_key_the_list_drops()
    {
        // The inserted row's binding reads a dictionary by its key, which throws once the key is gone. Its scope is
        // the list's, so when the list's own effect is queued too, the binding waits for it, and the diff disposes the
        // row first (#306), whichever write comes first.
        var m = Mount(Items(1, 2));
        var d = new SignalDictionary<int, string> { [9] = "nine" };
        Assert.True(m.Keyed.InsertAt(1, 9, _ => Li(Html.Text(() => d[9])), _ => new Item(9, 0)));
        Renderer.Flush();
        Assert.Equal("1:0,nine,2:0", Text(Dom.Html));

        Scheduler.Batch(() =>
        {
            d.Remove(9);
            m.Items.Value = Items(1, 2);
        });

        Assert.Equal("1:0,2:0", Text(Dom.Html));
        Assert.Equal(2, m.Keyed.Count);
    }

    // ---- RowBindings.RefreshAt: one template row whose key stays and whose item may have changed ----

    private sealed record Labelled(int Id, string Label);

    private static Template RowTemplate() => new("<li><!--$--></li>");

    // A row labelled "bad" throws as it is bound.
    private (Signal<IReadOnlyList<Labelled>> Items, KeyedList Keyed, RowBindings<Labelled> Rows, List<int> Setups) MountRows(bool withSetup)
    {
        var setups = new List<int>();
        var items = new Signal<IReadOnlyList<Labelled>>(new[] { new Labelled(1, "a"), new Labelled(2, "b") });
        For<Labelled, int>? list = null;
        App.Mount(new Host(() => Ul(list = TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Labelled>>)items,
            x => x.Id, RowTemplate(), 2,
            withSetup ? (row, x) => setups.Add(x.Id) : null,
            (row, x) => row.Text(1, 1, x.Label != "bad" ? x.Label : throw new InvalidOperationException("bad row"))))), "#app");
        return (items, Field<KeyedList>(list!, "keyed"), Field<RowBindings<Labelled>>(list!, "rows"), setups);
    }

    [Fact]
    public void A_row_with_only_bindings_takes_a_changed_item_in_place()
    {
        var (_, keyed, rows, _) = MountRows(withSetup: false);
        var node = keyed.NodeAt(1);
        var item = new Labelled(2, "B");

        rows.RefreshAt(keyed, 1, item, _ => rows.Render(item));
        Renderer.Flush();

        Assert.Equal("a,B", Text(Dom.Html));
        Assert.Same(node, keyed.NodeAt(1));
    }

    [Fact]
    public void A_row_with_setup_content_is_built_again_for_a_changed_item()
    {
        var (_, keyed, rows, setups) = MountRows(withSetup: true);
        var node = keyed.NodeAt(1);
        setups.Clear();
        var item = new Labelled(2, "B");

        rows.RefreshAt(keyed, 1, item, _ => rows.Render(item));
        Renderer.Flush();

        Assert.Equal("a,B", Text(Dom.Html));
        Assert.NotSame(node, keyed.NodeAt(1));
        Assert.Equal([2], setups);
    }

    [Fact]
    public void A_row_whose_item_is_the_same_is_left_alone()
    {
        var (items, keyed, rows, setups) = MountRows(withSetup: true);
        var node = keyed.NodeAt(0);
        setups.Clear();
        Dom.Log.Clear();

        rows.RefreshAt(keyed, 0, items.Peek()[0], _ => throw new InvalidOperationException("not rendered"));
        Renderer.Flush();

        Assert.Same(node, keyed.NodeAt(0));
        Assert.Empty(setups);
        Assert.Empty(Dom.Log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Edits_after_a_row_threw_for_its_new_item_pass_over_the_place_it_keeps_until_Finish(bool withSetup)
    {
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        var (items, keyed, rows, _) = MountRows(withSetup);
        void Refresh(int index, Labelled item) => rows.RefreshAt(keyed, index, item, _ => rows.Render(item));
        void Insert(int index, Labelled item) => Assert.True(keyed.InsertAt(index, item.Id, _ => rows.Render(item), null));

        Refresh(1, new Labelled(2, "bad"));
        Refresh(1, new Labelled(2, "B"));               // it has no row to show it in
        Insert(1, new Labelled(3, "c"));                // goes before it: [1, 3, (2)]
        Assert.True(keyed.MoveTo(2, 0));                // [(2), 1, 3]
        Assert.True(keyed.MoveTo(2, 1));                // [(2), 3, 1]
        Renderer.Flush();
        Assert.Equal("c,a", Text(Dom.Html));

        Refresh(2, new Labelled(1, "bad"));             // [(2), 3, (1)]
        Assert.True(keyed.RemoveAt(2));                 // [(2), 3]
        // The first error went to the handler when the second row threw; Finish throws the last.
        Assert.Equal(["bad row"], errors);
        Assert.Equal("bad row", Record.Exception(keyed.Finish)?.Message);
        Renderer.Flush();
        Assert.Equal("c", Text(Dom.Html));
        Assert.Equal(1, keyed.Count);

        items.Value = new[] { new Labelled(1, "x"), new Labelled(2, "y"), new Labelled(3, "z") };
        Assert.Equal("x,y,z", Text(Dom.Html));
    }
}
