using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// SignalList: tracking, every change kind, and a keyed list over it that applies each change to its one row
/// (no key walk), checked against the DOM, the op log and a randomized run against a plain list.
/// </summary>
public class SignalListTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed record Item(int Id, string Title);

    private static string Items(string html) =>
        html.Replace("<ul>", "").Replace("</ul>", "").Replace("<!---->", "").Replace("<li>", "").Replace("</li>", ",").TrimEnd(',');

    private (SignalList<int> List, Func<int> KeyCalls, Func<int> Builds) MountInts(params int[] items)
    {
        var list = new SignalList<int>(items);
        var keys = 0;
        var builds = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => { keys++; return i; }, i => { builds++; return Li(i.ToString()); }))), "#app");
        return (list, () => keys, () => builds);
    }

    // --- Tracking -----------------------------------------------------------------------------------------------

    [Fact]
    public void Reads_track_and_every_change_kind_re_runs_readers()
    {
        var list = new SignalList<int>([1, 2, 3]);
        var runs = 0;
        _ = new Effect(() => { runs++; _ = list.Count; });

        list.Add(4);
        list.Insert(0, 0);
        list.RemoveAt(0);
        list[0] = 9;
        list.Move(0, 2);
        list.Touch(1);
        list.Sort((a, b) => a.CompareTo(b));
        list.ReplaceAll([7, 8]);
        Assert.True(list.Remove(7));
        Assert.False(list.Remove(42));
        list.Clear();

        Assert.Equal(11, runs);
        Assert.Empty(list);
    }

    [Fact]
    public void Equal_writes_and_empty_changes_do_not_re_run_readers()
    {
        var list = new SignalList<int>([1, 2]);
        var runs = 0;
        _ = new Effect(() => { runs++; _ = list[0]; });

        list[0] = 1;
        list.Move(1, 1);
        Assert.Equal(0, list.RemoveAll(i => i > 10));
        list.Sort((a, b) => a.CompareTo(b));   // two items: sorted, but still a reorder of the same items
        new SignalList<int>().Clear();

        Assert.Equal(2, runs);   // the first run, and the sort
    }

    [Fact]
    public void Indexer_enumeration_index_of_contains_and_copy_track_and_peek_does_not()
    {
        var list = new SignalList<string>(["a", "b"]);
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(string.Join("", list) + list.IndexOf("b") + list.Contains("a") + list.Value.Count));
        var peeks = 0;
        _ = new Effect(() => { peeks++; _ = list.Peek(0); _ = list.Peek().Count; });

        list.Add("c");

        Assert.Equal(["ab1True2", "abc1True3"], seen);
        Assert.Equal(1, peeks);
        var copy = new string[3];
        list.CopyTo(copy, 0);
        Assert.Equal(["a", "b", "c"], copy);
    }

    [Fact]
    public void A_custom_comparer_decides_whether_a_set_changes_the_index()
    {
        var list = new SignalList<string>(["a"], StringComparer.OrdinalIgnoreCase);
        var runs = 0;
        _ = new Effect(() => { runs++; _ = list[0]; });

        list[0] = "A";

        Assert.Equal(1, runs);
        Assert.Equal("a", list[0]);
    }

    [Fact]
    public void Add_range_and_remove_all_are_one_update()
    {
        var list = new SignalList<int>();
        var runs = 0;
        _ = new Effect(() => { runs++; _ = list.Count; });

        list.AddRange([1, 2, 3, 4, 5, 6]);
        var removed = list.RemoveAll(i => i % 2 == 0);

        Assert.Equal(3, runs);
        Assert.Equal(3, removed);
        Assert.Equal([1, 3, 5], list);
    }

    [Fact]
    public void Arguments_are_checked()
    {
        var list = new SignalList<int>([1]);

        Assert.Throws<ArgumentNullException>(() => list.AddRange(null!));
        Assert.Throws<ArgumentNullException>(() => list.RemoveAll(null!));
        Assert.Throws<ArgumentNullException>(() => list.ReplaceAll(null!));
        Assert.Throws<ArgumentNullException>(() => list.Sort(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Move(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Move(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Touch(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.RemoveAt(3));
    }

    [Fact]
    public void The_log_is_emptied_after_each_flush_so_removed_items_are_not_kept()
    {
        var list = new SignalList<object>([new object(), new object()]);
        _ = new Effect(() => _ = list.Count);

        Scheduler.Batch(() =>
        {
            list.RemoveAt(0);
            list.Add(new object());
            Assert.Equal(2, list.LoggedChanges);
        });

        Assert.Equal(0, list.LoggedChanges);
    }

    [Fact]
    public void As_a_collection_it_is_writable_and_enumerates_as_a_plain_list()
    {
        var list = new SignalList<int>([1, 2]);

        Assert.False(((ICollection<int>)list).IsReadOnly);
        Assert.Equal(new object[] { 1, 2 }, ((System.Collections.IEnumerable)list).Cast<object>());
        Assert.Equal([1, 2], ((IEnumerable<int>)list).ToArray());
    }

    [Fact]
    public void A_change_outside_a_batch_is_still_in_the_log_when_its_readers_run()
    {
        // The log is emptied after the flush that runs the readers, not before: a change made outside any batch (a
        // timer, a test) flushes as it is made, and a list must still find the change to replay.
        var list = new SignalList<int>([1]);
        var logged = -1;
        _ = new Effect(() =>
        {
            _ = list.Count;
            logged = list.LoggedChanges;
        });

        list.Add(2);

        Assert.Equal(1, logged);
        Assert.Equal(0, list.LoggedChanges);
    }

    // --- A keyed list over it: one row per change -------------------------------------------------------------

    [Fact]
    public void Adding_to_a_long_list_touches_one_row_and_asks_one_key()
    {
        var (list, keyCalls, builds) = MountInts(Enumerable.Range(0, 1_000).ToArray());
        var keysBefore = keyCalls();
        var buildsBefore = builds();
        Dom.Log.Clear();

        list.Add(1_000);

        Assert.Equal(1, keyCalls() - keysBefore);   // a signal of a list asks all 1,001 keys
        Assert.Equal(1, builds() - buildsBefore);
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");
        Assert.EndsWith("998,999,1000", Items(Dom.Html));
    }

    [Fact]
    public void Insert_remove_and_move_in_the_middle_are_one_dom_op_each()
    {
        var (list, keyCalls, builds) = MountInts(1, 2, 3, 4, 5);
        var keys = keyCalls();

        Dom.Log.Clear();
        list.Insert(2, 9);
        Assert.Equal("1,2,9,3,4,5", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));

        Dom.Log.Clear();
        list.RemoveAt(3);
        Assert.Equal("1,2,9,4,5", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "Remove"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "InsertBefore");

        Dom.Log.Clear();
        list.Move(0, 4);
        Assert.Equal("2,9,4,5,1", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));

        Dom.Log.Clear();
        list.Move(4, 0);
        Assert.Equal("1,2,9,4,5", Items(Dom.Html));
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "InsertBefore"));

        Assert.Equal(1, keyCalls() - keys);   // only the inserted item's key
        Assert.Equal(6, builds());
    }

    [Fact]
    public void Setting_an_index_to_another_key_replaces_that_row_only()
    {
        var (list, _, builds) = MountInts(1, 2, 3);
        Dom.Log.Clear();

        list[1] = 7;

        Assert.Equal("1,7,3", Items(Dom.Html));
        Assert.Equal(4, builds());
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "Remove"));
    }

    [Fact]
    public void Setting_an_index_to_a_new_item_with_the_same_key_renders_that_row_again()
    {
        var list = new SignalList<Item>([new(1, "a"), new(2, "b")]);
        var builds = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i => { builds++; return Li(i.Title); }))), "#app");

        list[1] = new Item(2, "B");

        Assert.Equal("a,B", Items(Dom.Html));
        Assert.Equal(3, builds);
    }

    [Fact]
    public void Touch_renders_that_row_again_with_the_edited_item()
    {
        var a = new SignalRowItem(1, "a");
        var list = new SignalList<SignalRowItem>([a, new SignalRowItem(2, "b")]);
        var builds = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i => { builds++; return Li(i.Title); }))), "#app");

        a.Title = "A";
        Assert.Equal("a,b", Items(Dom.Html));   // a plain object: not seen on its own

        list.Touch(0);
        Assert.Equal("A,b", Items(Dom.Html));
        Assert.Equal(3, builds);
    }

    [Fact]
    public void Clear_replace_all_and_sort_diff_once()
    {
        var (list, _, builds) = MountInts(3, 1, 2);

        Dom.Log.Clear();
        list.Sort((x, y) => x.CompareTo(y));
        Assert.Equal("1,2,3", Items(Dom.Html));
        Assert.Equal(3, builds());   // moved, not rebuilt

        list.ReplaceAll([2, 3, 4]);
        Assert.Equal("2,3,4", Items(Dom.Html));
        Assert.Equal(4, builds());

        list.Clear();
        Assert.Equal("", Items(Dom.Html));
    }

    [Fact]
    public void A_duplicate_key_throws_before_touching_the_dom_and_the_list_recovers()
    {
        var (list, _, _) = MountInts(1, 2, 3);
        Dom.Log.Clear();

        Assert.Throws<InvalidOperationException>(() => list.Add(2));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "InsertBefore" or "CreateElement");

        // Fix the list: the rows follow, by a full diff since the failed one never finished.
        list.RemoveAt(3);
        list.Add(4);
        Assert.Equal("1,2,3,4", Items(Dom.Html));
    }

    [Fact]
    public void Two_lists_over_the_same_signal_list_both_follow_it()
    {
        var list = new SignalList<int>([1, 2]);
        App.Mount(new Host(() => Div(Ul(Each(() => list, i => i, i => Li(i.ToString()))), Ol(Each(() => list, i => i, i => Li(i.ToString()))))), "#app");

        list.Insert(1, 5);
        list.Move(0, 2);

        Assert.Equal("<div><ul><li>5</li><li>2</li><li>1</li><!----></ul><ol><li>5</li><li>2</li><li>1</li><!----></ol></div>", Dom.Html);
    }

    [Fact]
    public void A_list_built_after_changes_starts_from_the_current_items()
    {
        var list = new SignalList<int>([1]);
        list.Add(2);
        list.Insert(0, 0);

        App.Mount(new Host(() => Ul(Each(() => list, i => i, i => Li(i.ToString())))), "#app");
        list.Add(3);

        Assert.Equal("0,1,2,3", Items(Dom.Html));
    }

    [Fact]
    public void Swapping_the_list_for_another_signal_list_diffs_once_then_replays_the_new_one()
    {
        var a = new SignalList<int>([1, 2]);
        var b = new SignalList<int>([2, 3]);
        var current = new Signal<SignalList<int>>(a);
        App.Mount(new Host(() => Ul(Each(() => current.Value, i => i, i => Li(i.ToString())))), "#app");

        current.Value = b;
        Assert.Equal("2,3", Items(Dom.Html));

        a.Add(9);   // no longer shown
        b.Add(4);
        Assert.Equal("2,3,4", Items(Dom.Html));
    }

    [Fact]
    public void More_changes_in_one_update_than_rows_fall_back_to_one_diff()
    {
        var (list, _, _) = MountInts(1, 2);

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                list.Add(100 + i);
                list.RemoveAt(0);
            }
        });

        Assert.Equal("138,139", Items(Dom.Html));
    }

    [Fact]
    public void A_touched_row_is_rendered_again_even_when_its_change_was_not_replayable()
    {
        var a = new SignalRowItem(1, "a");
        var list = new SignalList<SignalRowItem>([a, new SignalRowItem(2, "b")]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i => Li(i.Title)))), "#app");

        Scheduler.Batch(() =>
        {
            a.Title = "A";
            list.Touch(0);
            for (var i = 0; i < 20; i++)
            {
                list.Add(new SignalRowItem(10 + i, "x"));   // past the log's cap
            }

            list.RemoveAll(r => r.Id >= 10);
        });

        Assert.Equal("A,b", Items(Dom.Html));
    }

    [Fact]
    public void Removed_rows_animate_out_one_by_one()
    {
        var list = new SignalList<int>([1, 2, 3]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i => Li(i.ToString())).AnimateExit())), "#app");
        Dom.Log.Clear();

        list.RemoveAt(1);

        Assert.Contains(Dom.Log, l => l.Op == "RemoveAnimated");
    }

    [Fact]
    public void Randomized_changes_match_a_plain_list_after_every_update()
    {
        // Every change kind, batched in runs of 1 to 30, against the same changes on a List<T>. Items are records
        // with an id key and a title, so setting an index exercises both a new key and a new item for the same key.
        var random = new Random(20261221);
        var next = 0;
        Item New() => new(next, "t" + next++);
        var expected = Enumerable.Range(0, 8).Select(_ => New()).ToList();
        var list = new SignalList<Item>(expected);
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i => Li(i.Id + ":" + i.Title)))), "#app");

        for (var round = 0; round < 400; round++)
        {
            var changes = random.Next(1, 31);
            Scheduler.Batch(() =>
            {
                for (var c = 0; c < changes; c++)
                {
                    var n = expected.Count;
                    switch (random.Next(n == 0 ? 2 : 10))
                    {
                        case 0:
                            var add = New();
                            expected.Add(add);
                            list.Add(add);
                            break;
                        case 1:
                            var at = random.Next(n + 1);
                            var ins = New();
                            expected.Insert(at, ins);
                            list.Insert(at, ins);
                            break;
                        case 2:
                        case 3:
                            var rm = random.Next(n);
                            expected.RemoveAt(rm);
                            list.RemoveAt(rm);
                            break;
                        case 4:
                            var from = random.Next(n);
                            var to = random.Next(n);
                            var moved = expected[from];
                            expected.RemoveAt(from);
                            expected.Insert(to, moved);
                            list.Move(from, to);
                            break;
                        case 5:
                            var set = random.Next(n);
                            var fresh = New();
                            expected[set] = fresh;
                            list[set] = fresh;
                            break;
                        case 6:
                            var retitle = random.Next(n);
                            var same = expected[retitle] with { Title = "r" + round };
                            expected[retitle] = same;
                            list[retitle] = same;
                            break;
                        case 7:
                            var mod = random.Next(2, 5);
                            expected.RemoveAll(i => i.Id % mod == 0);
                            list.RemoveAll(i => i.Id % mod == 0);
                            break;
                        case 8:
                            if (random.Next(4) == 0)
                            {
                                expected.Sort((x, y) => y.Id.CompareTo(x.Id));
                                list.Sort((x, y) => y.Id.CompareTo(x.Id));
                            }

                            break;
                        default:
                            if (random.Next(10) == 0)
                            {
                                expected.Clear();
                                list.Clear();
                            }

                            break;
                    }
                }
            });

            Assert.Equal(string.Join(",", expected.Select(i => i.Id + ":" + i.Title)), Items(Dom.Html));
        }
    }

    // --- Template rows ------------------------------------------------------------------------------------------

    [Fact]
    public void Template_rows_follow_each_change_and_touch_binds_the_row_again()
    {
        var view = new SignalRows();
        var a = new SignalRowItem(1, "a");
        view.Rows.Add(a);
        view.Rows.Add(new SignalRowItem(2, "b"));
        App.Mount(view, "#app");
        Assert.Equal("a,b", Items(Dom.Html));

        view.Rows.Insert(1, new SignalRowItem(3, "c"));
        view.Rows.Move(0, 2);
        Assert.Equal("c,b,a", Items(Dom.Html));

        a.Title = "A";
        view.Rows.Touch(2);
        Assert.Equal("c,b,A", Items(Dom.Html));

        view.Rows[0] = new SignalRowItem(3, "C");   // same key, new item: the row takes it in place
        Assert.Equal("C,b,A", Items(Dom.Html));

        view.Rows.RemoveAt(1);
        Assert.Equal("C,A", Items(Dom.Html));

        // Another key at an index: template rows bind their item, so the new row is built without a kept item.
        view.Rows[1] = new SignalRowItem(4, "d");
        Assert.Equal("C,d", Items(Dom.Html));
        view.Rows.Touch(1);
        Assert.Equal("C,d", Items(Dom.Html));
    }

    [Fact]
    public void Template_rows_with_setup_content_are_rebuilt_when_given_a_new_item()
    {
        var view = new SignalSetupRows();
        view.Rows.Add(new SignalRowItem(1, "a"));
        view.Rows.Add(new SignalRowItem(2, "b"));
        App.Mount(view, "#app");

        view.Rows[0] = new SignalRowItem(1, "A");
        view.Rows[1] = new SignalRowItem(2, "");

        Assert.Contains("<b>A</b>", Dom.Html);
        Assert.DoesNotContain("<b>b</b>", Dom.Html);
    }

    [Fact]
    public void Template_rows_rebind_every_row_when_a_touched_row_was_not_replayable()
    {
        var view = new SignalRows();
        var a = new SignalRowItem(1, "a");
        view.Rows.Add(a);
        App.Mount(view, "#app");

        Scheduler.Batch(() =>
        {
            a.Title = "A";
            view.Rows.Touch(0);
            view.Rows.ReplaceAll([a]);
        });

        Assert.Equal("A", Items(Dom.Html));
    }

    // --- Effect order: the list's replay runs before the bindings in its rows (#306) -----------------------------

    [Fact]
    public void A_row_binding_never_runs_against_a_key_the_same_change_removes()
    {
        // The rows read the dictionary by their key, which throws for a key that's gone. The list's replay has to run
        // first and dispose the row, whichever of the two writes comes first.
        var d = new SignalDictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        var list = new SignalList<string>(["a", "b", "c"]);
        App.Mount(new Host(() => Ul(Each(() => list, k => k, k => Li(Text(() => d[k] + "/" + d.Count))))), "#app");
        Assert.Equal("1/3,2/3,3/3", Items(Dom.Html));

        Scheduler.Batch(() =>
        {
            d.Remove("b");
            list.Remove("b");
        });
        Assert.Equal("1/2,3/2", Items(Dom.Html));

        Scheduler.Batch(() =>
        {
            list.RemoveAt(0);
            d.Remove("a");
        });
        Assert.Equal("3/1", Items(Dom.Html));

        // A set to another key: the old row goes before its binding could read the old key.
        Scheduler.Batch(() =>
        {
            d.Remove("c");
            d["e"] = 5;
            list[0] = "e";
        });
        Assert.Equal("5/1", Items(Dom.Html));
    }

    private sealed record Person(int Id, string Name);

    private static readonly Template PersonRow = new("<li><!--$--></li>");

    [Fact]
    public void A_template_row_set_to_a_new_item_shows_it_even_when_the_computed_it_reads_did_not_change()
    {
        // Setting an index to a new item with the same key binds the row in place (RefreshAt, then TemplateRow.Take),
        // which must run the binding even though the one computed it reads is unchanged.
        var people = new SignalList<Person>([new(1, "a"), new(2, "b")]);
        var count = new Computed<int>(() => people.Count);
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows<Person, int>(() => people, p => p.Id, PersonRow, 1, null,
            (row, p) => row.Text(0, 1, p.Name + "/" + count.Value)))), "#app");
        Assert.Equal("a/2,b/2", Items(Dom.Html));

        people[0] = new(1, "A");
        Assert.Equal("A/2,b/2", Items(Dom.Html));

        Scheduler.Batch(() =>
        {
            people[0] = new(1, "c");
            people[1] = new(2, "d");
        });
        Assert.Equal("c/2,d/2", Items(Dom.Html));
    }

    // --- The replay hook: what decides between a replay and a diff ----------------------------------------------

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(owner)!;

    [Fact]
    public void A_list_over_anything_else_keeps_its_effect_and_never_replays()
    {
        // A For over a plain list or a signal is built by its old constructors: no replay object, no replay state.
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        For<int, int>? list = null;
        App.Mount(new Host(() => Ul(list = Each(items, i => i, i => Li(i.ToString())))), "#app");
        items.Value = new[] { 1, 2, 3 };

        var keyed = Field<KeyedList>(list!, "keyed");
        Assert.Equal(0, keyed.Replay);
        Assert.Equal("1,2,3", Items(Dom.Html));
    }

    [Fact]
    public void A_signal_list_given_directly_to_each_replays()
    {
        var list = new SignalList<int>([1, 2]);
        var keys = 0;
        App.Mount(new Host(() => Ul(Each(list, i => { keys++; return i; }, i => Li(i.ToString())))), "#app");
        var before = keys;

        list.Add(3);

        Assert.Equal("1,2,3", Items(Dom.Html));
        Assert.Equal(before + 1, keys);
    }

    [Fact]
    public void After_an_insert_whose_render_throws_the_next_change_is_a_full_diff()
    {
        // Option A: a change that throws part way leaves the rows unknown, so the next one diffs; the one after replays.
        var list = new SignalList<int>([1, 2]);
        var keys = 0;
        var throws = true;
        App.Mount(new Host(() => Ul(Each(() => list, i => { keys++; return i; }, i =>
        {
            if (i == 9 && throws)
            {
                throws = false;
                throw new InvalidOperationException("row 9");
            }

            return Li(i.ToString());
        }))), "#app");

        Assert.Throws<InvalidOperationException>(() => list.Add(9));
        Renderer.Flush();
        Assert.Equal("1,2", Items(Dom.Html));

        var before = keys;
        list.Insert(0, 0);
        Assert.Equal("0,1,2,9", Items(Dom.Html));
        Assert.True(keys - before >= 4, "the change after a throw diffs every key");

        before = keys;
        list.Add(3);
        Assert.Equal("0,1,2,9,3", Items(Dom.Html));
        Assert.Equal(before + 1, keys);
    }

    [Fact]
    public void After_a_diff_whose_render_throws_the_next_change_is_not_replayed_on_the_rows_it_left()
    {
        // The failed diff leaves the rows the page shows (1, 2, 3), not the list (1, 2, 3, 9). A removal at the start
        // would fit those rows, and replaying it would lose 9 for good: it must diff instead.
        var list = new SignalList<int>([1, 2, 3]);
        var throws = true;
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            if (i == 9 && throws)
            {
                throws = false;
                throw new InvalidOperationException("row 9");
            }

            return Li(i.ToString());
        }))), "#app");

        Assert.Throws<InvalidOperationException>(() => list.ReplaceAll([1, 2, 3, 9]));
        Renderer.Flush();
        Assert.Equal("1,2,3", Items(Dom.Html));

        list.RemoveAt(0);
        Assert.Equal("2,3,9", Items(Dom.Html));
    }

    [Fact]
    public void A_cleanup_that_throws_during_a_replay_comes_out_once_and_the_next_change_replays()
    {
        App.OnError = ex => throw ex;
        var list = new SignalList<int>([1, 2, 3]);
        var keys = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => { keys++; return i; }, i =>
        {
            OnCleanup(() =>
            {
                if (i == 2)
                {
                    throw new InvalidOperationException("cleanup 2");
                }
            });
            return Li(i.ToString());
        }))), "#app");

        var error = Record.Exception(() => list.RemoveAt(1));
        Assert.Equal("cleanup 2", error?.Message);
        Renderer.Flush();
        Assert.Equal("1,3", Items(Dom.Html));

        // The rows were right when it came out, so this is a replay: one key.
        var before = keys;
        list.Add(4);
        Assert.Equal("1,3,4", Items(Dom.Html));
        Assert.Equal(before + 1, keys);
    }

    // Rows whose cleanup throws for the items in `bad`, with an App.OnError that rethrows. `built` runs as each row is built.
    private (List<int> Cleaned, Func<int> KeyCalls) MountThrowing(SignalList<int> list, int[] bad, Action<int>? built = null)
    {
        App.OnError = ex => throw ex;
        var cleaned = new List<int>();
        var keys = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => { keys++; return i; }, i =>
        {
            built?.Invoke(i);
            OnCleanup(() =>
            {
                cleaned.Add(i);
                if (bad.Contains(i))
                {
                    throw new InvalidOperationException("cleanup " + i);
                }
            });
            return Li(i.ToString());
        }))), "#app");
        return (cleaned, () => keys);
    }

    // The error ends the update before its ops are sent; the flush sends them.
    private static void Throws(string message, Action change)
    {
        Assert.Equal(message, Record.Exception(change)?.Message);
        Renderer.Flush();
    }

    [Fact]
    public void A_cleanup_error_of_a_replay_that_a_render_ended_does_not_come_out_of_a_later_change()
    {
        var list = new SignalList<int>([1, 2, 3]);
        var throws = true;
        var (cleaned, keyCalls) = MountThrowing(list, [2], i =>
        {
            if (i == 9 && throws)
            {
                throws = false;
                throw new InvalidOperationException("row 9");
            }
        });

        // The removal keeps the error of 2's cleanup; the insert's render then ends the replay before it is thrown.
        Throws("row 9", () => Scheduler.Batch(() =>
        {
            list.RemoveAt(1);
            list.Add(9);
        }));
        Assert.Equal("1,3", Items(Dom.Html));

        // Nothing goes wrong here, so nothing may be thrown: not the error 2's cleanup threw then.
        list.Add(4);
        Assert.Equal("1,3,9,4", Items(Dom.Html));
        Assert.Equal([2], cleaned);

        var before = keyCalls();
        list.Add(5);
        Assert.Equal("1,3,9,4,5", Items(Dom.Html));
        Assert.Equal(before + 1, keyCalls());
    }

    [Fact]
    public void A_change_after_a_failed_replay_throws_its_own_cleanup_error()
    {
        var list = new SignalList<int>([1, 2, 3]);
        MountThrowing(list, [1, 2], i =>
        {
            if (i == 9)
            {
                throw new InvalidOperationException("row 9");
            }
        });

        Throws("row 9", () => Scheduler.Batch(() =>
        {
            list.RemoveAt(1);
            list.Add(9);
        }));

        Throws("cleanup 1", () => Scheduler.Batch(() =>
        {
            list.RemoveAt(0);
            list.Remove(9);
        }));
        Assert.Equal("3", Items(Dom.Html));

        list.Add(4);
        Assert.Equal("3,4", Items(Dom.Html));
    }

    [Fact]
    public void Several_cleanups_that_throw_in_one_replay_all_run_and_the_first_error_comes_out_once()
    {
        var list = new SignalList<int>([1, 2, 3, 4]);
        var (cleaned, keyCalls) = MountThrowing(list, [2, 3]);

        Throws("cleanup 3", () => Scheduler.Batch(() =>
        {
            list.Remove(3);
            list.Remove(2);
            list.Add(5);
        }));
        Assert.Equal("1,4,5", Items(Dom.Html));
        Assert.Equal([3, 2], cleaned);

        // The replay ran to the end, so the next change is a replay too, and throws nothing.
        var before = keyCalls();
        list.Add(6);
        Assert.Equal("1,4,5,6", Items(Dom.Html));
        Assert.Equal(before + 1, keyCalls());
    }

    [Fact]
    public void An_on_error_that_does_not_rethrow_hears_every_cleanup_error_of_a_replay()
    {
        var list = new SignalList<int>([1, 2, 3]);
        MountThrowing(list, [1, 2]);
        var heard = new List<string>();
        App.OnError = ex => heard.Add(ex.Message);

        Scheduler.Batch(() =>
        {
            list.RemoveAt(0);
            list.RemoveAt(0);
            list.Add(4);
        });

        Assert.Equal(["cleanup 1", "cleanup 2"], heard);
        Assert.Equal("3,4", Items(Dom.Html));
    }

    [Fact]
    public void A_cleanup_error_of_a_replay_that_goes_on_as_a_diff_still_comes_out()
    {
        var list = new SignalList<int>([1, 2, 3]);
        var (cleaned, keyCalls) = MountThrowing(list, [2]);

        // 3 is there twice for a moment, so the replay stops at the insert, after the removal, and the diff takes over.
        Throws("cleanup 2", () => Scheduler.Batch(() =>
        {
            list.RemoveAt(1);
            list.Insert(0, 3);
            list.RemoveAt(2);
        }));
        Assert.Equal("3,1", Items(Dom.Html));
        Assert.Equal([2], cleaned);

        var before = keyCalls();
        list.Add(4);
        Assert.Equal("3,1,4", Items(Dom.Html));
        Assert.Equal(before + 1, keyCalls());
    }

    [Fact]
    public void A_cleanup_error_of_a_row_rendered_again_for_a_lost_touch_still_comes_out()
    {
        var list = new SignalList<int>([1, 2]);
        var (cleaned, _) = MountThrowing(list, [1]);

        Throws("cleanup 1", () => Scheduler.Batch(() =>
        {
            list.Touch(0);
            list.Sort((x, y) => y.CompareTo(x));
        }));
        Assert.Equal("2,1", Items(Dom.Html));
        Assert.Equal([1, 2], cleaned);

        list.Add(3);
        Assert.Equal("2,1,3", Items(Dom.Html));
    }

    [Fact]
    public void A_replayed_removal_whose_cleanup_throws_stops_everything_the_row_owned()
    {
        // The row's scope disposes all it owns before it throws, and the replay goes on to the other changes.
        App.OnError = ex => throw ex;
        var list = new SignalList<int>([1, 2]);
        var count = new Signal<int>(0);
        var runs = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            _ = new Effect(() => { _ = count.Value; runs++; });
            OnCleanup(() => throw new InvalidOperationException("cleanup " + i));
            return Li(i.ToString());
        }))), "#app");

        Throws("cleanup 1", () => list.RemoveAt(0));
        Assert.Equal("2", Items(Dom.Html));

        runs = 0;
        count.Value = 1;
        Assert.Equal(1, runs);   // row 2's effect only
    }

    [Fact]
    public void A_branch_that_leaves_with_a_list_whose_cleanups_throw_is_replaced_and_every_row_is_cleaned_up()
    {
        App.OnError = ex => throw ex;
        var list = new SignalList<int>([1, 2, 3]);
        var on = new Signal<bool>(true);
        var cleaned = new List<int>();
        var built = 0;
        App.Mount(new Host(() => Div(When(() => on.Value, () => Ul(Each(() => list, i => i, i =>
        {
            built++;
            OnCleanup(() =>
            {
                cleaned.Add(i);
                throw new InvalidOperationException("cleanup " + i);
            });
            return Li(i.ToString());
        })), () => P("none")))), "#app");

        // Rows go last first, so 3's error is the first.
        Throws("cleanup 3", () => on.Value = false);
        Assert.Equal("<div><p>none</p><!----></div>", Dom.Html);
        Assert.Equal([3, 2, 1], cleaned);

        // The list that went no longer follows the SignalList; a new one starts from its current items.
        list.Add(4);
        Assert.Equal(3, built);
        on.Value = true;
        Assert.Equal(7, built);
        Assert.Contains("<li>1</li><li>2</li><li>3</li><li>4</li>", Dom.Html);
    }

    [Fact]
    public void Remove_all_whose_match_throws_keeps_the_list_and_its_rows_the_same()
    {
        var (list, keyCalls, _) = MountInts(1, 2, 3, 4, 5);
        var before = keyCalls();

        // 1 and 3 are gone when it throws; 4 and 5 were not decided on, so they stay.
        Assert.Throws<InvalidOperationException>(() => list.RemoveAll(i =>
            i == 4 ? throw new InvalidOperationException("match") : i % 2 == 1));
        Assert.Equal([2, 4, 5], list);
        Assert.Equal("2,4,5", Items(Dom.Html));

        list.Add(6);
        Assert.Equal("2,4,5,6", Items(Dom.Html));
        Assert.Equal(before + 1, keyCalls());   // replays throughout: only 6 was asked for its key
    }

    [Fact]
    public void A_cleanup_that_unmounts_the_app_during_a_replay_ends_it_and_every_row_is_cleaned_up_once()
    {
        // Every change after the unmount in the same update finds the list disposed and has nothing to apply to.
        var list = new SignalList<int>([1, 2, 3, 4]);
        var cleaned = new List<int>();
        var built = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            built++;
            OnCleanup(() =>
            {
                cleaned.Add(i);
                if (i == 1)
                {
                    App.Unmount();
                }
            });
            return Li(i.ToString());
        }))), "#app");

        Scheduler.Batch(() =>
        {
            list.RemoveAt(0);
            list.Add(5);
            list.RemoveAt(0);
            list.Move(0, 1);
            list[0] = 7;
            list.Touch(0);
        });

        Assert.Equal(4, built);
        Assert.Equal([1, 2, 3, 4], cleaned.Order());
    }

    [Fact]
    public void Changes_after_a_cleanup_unmounts_the_app_in_the_same_update_build_no_rows()
    {
        // As above with no Touch in the update: nothing then makes the list a diff on its own, so each change has to
        // see the list is gone. A diff of a disposed list would build rows that nothing cleans up.
        var list = new SignalList<int>([1, 2, 3]);
        var cleaned = new List<int>();
        var built = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            built++;
            OnCleanup(() =>
            {
                cleaned.Add(i);
                if (i == 1)
                {
                    App.Unmount();
                }
            });
            return Li(i.ToString());
        }))), "#app");

        Scheduler.Batch(() =>
        {
            list.RemoveAt(0);
            list.Add(5);
            list.Move(0, 1);
            list[0] = 7;
            list.RemoveAt(0);
        });

        Assert.Equal(3, built);
        Assert.Equal([1, 2, 3], cleaned.Order());
    }

    [Fact]
    public void Setting_an_index_to_another_key_whose_old_row_unmounts_the_app_builds_nothing()
    {
        var list = new SignalList<int>([1, 2]);
        var cleaned = new List<int>();
        var built = new List<int>();
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            built.Add(i);
            OnCleanup(() =>
            {
                cleaned.Add(i);
                if (i == 1)
                {
                    App.Unmount();
                }
            });
            return Li(i.ToString());
        }))), "#app");

        list[0] = 5;

        Assert.Equal([1, 2], built);
        Assert.Equal([1, 2], cleaned.Order());
    }

    [Fact]
    public void Setting_an_index_to_a_key_already_in_the_list_throws_and_the_list_recovers()
    {
        var (list, _, _) = MountInts(1, 2, 3);
        Dom.Log.Clear();

        Assert.Throws<InvalidOperationException>(() => list[0] = 2);
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "InsertBefore" or "CreateElement");

        list[0] = 1;
        Assert.Equal("1,2,3", Items(Dom.Html));
    }

    [Fact]
    public void Items_that_are_their_own_keys_follow_each_change_and_a_set_to_an_equal_key_keeps_the_row()
    {
        // A comparer that calls no two items equal: setting an index to the same int still records a change, whose
        // key is the one there, so the row stays as it is.
        var list = new SignalList<int>([1, 2], new NeverEqual());
        var builds = 0;
        App.Mount(new Host(() => Ul(TemplateRuntime.Each(() => list, i => { builds++; return Li(i.ToString()); }))), "#app");

        list.Add(3);
        list.Move(2, 0);
        Assert.Equal("3,1,2", Items(Dom.Html));
        var before = builds;

        list[1] = 1;
        Assert.Equal("3,1,2", Items(Dom.Html));
        Assert.Equal(before, builds);

        // An int list's Touch renders that row again, with no item kept.
        list.Touch(1);
        Assert.Equal(before + 1, builds);
        Assert.Equal("3,1,2", Items(Dom.Html));
    }

    [Fact]
    public void A_lost_touch_renders_every_row_again_also_for_items_that_are_their_own_keys()
    {
        var list = new SignalList<int>([1, 2]);
        var builds = 0;
        App.Mount(new Host(() => Ul(TemplateRuntime.Each(() => list, i => { builds++; return Li(i.ToString()); }))), "#app");
        var before = builds;

        Scheduler.Batch(() =>
        {
            list.Touch(0);
            list.Sort((x, y) => y.CompareTo(x));
        });

        Assert.Equal("2,1", Items(Dom.Html));
        Assert.Equal(before + 2, builds);
    }

    [Fact]
    public void A_lost_touch_whose_render_again_unmounts_the_app_stops_there()
    {
        var list = new SignalList<int>([1, 2, 3]);
        var cleaned = new List<int>();
        var built = 0;
        App.Mount(new Host(() => Ul(TemplateRuntime.Each(() => list, i => i, i =>
        {
            built++;
            OnCleanup(() =>
            {
                cleaned.Add(i);
                if (i == 1)
                {
                    App.Unmount();
                }
            });
            return Li(i.ToString());
        }))), "#app");

        Scheduler.Batch(() =>
        {
            list.Touch(0);
            list.ReplaceAll([1, 2, 3]);
        });

        // Nothing is built into the disposed list, and every row is cleaned up once.
        Assert.Equal(3, built);
        Assert.Equal([1, 2, 3], cleaned.Order());
    }

    [Fact]
    public void Template_rows_without_a_key_follow_each_change()
    {
        var list = new SignalList<string>(["a", "b"]);
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows(() => list, new Template("<li><!--$--></li>"), 2, null,
            (row, x) => row.Text(1, 1, x)))), "#app");

        list.Insert(1, "c");
        list.Move(0, 2);
        list.RemoveAt(0);
        Assert.Equal("b,a", Items(Dom.Html));
    }

    // --- The list changes while its rows are updated ------------------------------------------------------------

    [Theory]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("insert")]
    [InlineData("set")]
    [InlineData("replace all")]
    public void A_change_made_by_a_cleanup_during_a_replay_is_applied_once(string change)
    {
        var list = new SignalList<int>([1, 2, 3, 4, 5]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            OnCleanup(() =>
            {
                if (i == 3)
                {
                    Change(list, change);
                }
            });
            return Li(i.ToString());
        }))), "#app");

        list.RemoveAt(2);

        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
        list.Add(6);
        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("insert")]
    [InlineData("set")]
    [InlineData("replace all")]
    public void A_change_made_by_a_render_during_a_replay_is_applied_once(string change)
    {
        var list = new SignalList<int>([1, 2, 3, 4, 5]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            if (i == 6)
            {
                Change(list, change);
            }

            return Li(i.ToString());
        }))), "#app");

        list.Add(6);

        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
        list.Add(7);
        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("insert")]
    [InlineData("set")]
    [InlineData("replace all")]
    public void A_change_made_by_a_cleanup_during_a_diff_is_applied_after_it(string change)
    {
        var list = new SignalList<int>([1, 2, 3, 4, 5]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            OnCleanup(() =>
            {
                if (i == 3)
                {
                    Change(list, change);
                }
            });
            return Li(i.ToString());
        }))), "#app");

        list.ReplaceAll([1, 2, 4, 5]);

        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
        list.Add(6);
        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("insert")]
    [InlineData("set")]
    [InlineData("replace all")]
    public void A_change_made_by_a_render_during_a_diff_is_applied_after_it(string change)
    {
        var list = new SignalList<int>([1, 2, 3]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            if (i == 6)
            {
                Change(list, change);
            }

            return Li(i.ToString());
        }))), "#app");

        list.ReplaceAll([6, 7, 8]);

        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
        list.Add(10);
        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
    }

    [Fact]
    public void A_cleanup_that_empties_the_log_part_way_through_a_replay_makes_the_rest_a_diff()
    {
        var list = new SignalList<int>([1, 2, 3, 4, 5]);
        var built = new List<int>();
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            built.Add(i);
            OnCleanup(() =>
            {
                if (i == 3)
                {
                    list.ReplaceAll([5, 9, 1]);
                }
            });
            return Li(i.ToString());
        }))), "#app");
        built.Clear();

        Scheduler.Batch(() =>
        {
            list.RemoveAt(2);
            list.Add(6);
            list.Add(7);
        });

        Assert.Equal("5,9,1", Items(Dom.Html));
        Assert.Equal([9], built);   // 6 and 7 were gone before their turn came
        list.Add(8);
        Assert.Equal("5,9,1,8", Items(Dom.Html));
    }

    [Fact]
    public void A_change_made_as_the_list_is_first_shown_is_applied_after_it()
    {
        var list = new SignalList<int>([1, 2, 3]);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
        {
            if (i == 1)
            {
                list.RemoveAt(2);
            }

            return Li(i.ToString());
        }))), "#app");
        Renderer.Flush();

        Assert.Equal("1,2", Items(Dom.Html));
        list.Add(4);
        Assert.Equal("1,2,4", Items(Dom.Html));
    }

    // Changes the list once more from inside its own update. 9 is a key no test uses otherwise.
    private static void Change(SignalList<int> list, string change)
    {
        switch (change)
        {
            case "remove":
                list.RemoveAt(0);
                break;
            case "move":
                list.Move(0, 2);
                break;
            case "insert":
                list.Insert(1, 9);
                break;
            case "set":
                list[1] = 9;
                break;
            default:
                // Empties the log the replay is reading.
                list.ReplaceAll([9, 2, 5]);
                break;
        }
    }

    // --- Rows that throw ----------------------------------------------------------------------------------------

    // Mounts a list whose rows throw while their item is in `bad`; every error App.OnError gets is in the result.
    private List<string> MountBad(SignalList<int> list, HashSet<int> bad)
    {
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
            bad.Contains(i) ? throw new InvalidOperationException("row " + i) : Li(i.ToString())))), "#app");
        return errors;
    }

    [Fact]
    public void A_row_that_throws_in_a_replay_is_skipped_and_the_rest_of_the_change_is_shown()
    {
        var list = new SignalList<int>([1, 2]);
        var bad = new HashSet<int> { 9 };
        var errors = MountBad(list, bad);

        list.AddRange([9, 3]);
        Assert.Equal("1,2,3", Items(Dom.Html));
        Assert.Equal(["row 9"], errors);

        // The next change tries it again, at its place.
        bad.Clear();
        list.RemoveAt(0);
        Assert.Equal("2,9,3", Items(Dom.Html));
        Assert.Equal(["row 9"], errors);
    }

    [Fact]
    public void Changes_after_a_row_that_threw_in_the_same_update_find_their_rows()
    {
        var list = new SignalList<int>([1, 2, 3]);
        var bad = new HashSet<int> { 8, 9 };
        var errors = MountBad(list, bad);

        Scheduler.Batch(() =>
        {
            list.Insert(1, 9);      // 1 9 2 3
            list.Insert(1, 8);      // 1 8 9 2 3
            list.Move(2, 4);        // 1 8 2 3 9
            list.Insert(5, 4);      // 1 8 2 3 9 4
            list.Move(2, 0);        // 2 1 8 3 9 4
            list.RemoveAt(2);       // 2 1 3 9 4
            list.Add(5);            // 2 1 3 9 4 5
        });

        Assert.Equal("2,1,3,4,5", Items(Dom.Html));
        Assert.Equal(["row 8", "row 9"], errors.Order());

        bad.Clear();
        list.Add(6);
        Assert.Equal("2,1,3,9,4,5,6", Items(Dom.Html));
    }

    [Fact]
    public void An_index_whose_row_threw_shows_the_item_set_there_later_in_the_same_update()
    {
        var list = new SignalList<Item>([new(1, "a")]);
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i =>
            i.Title == "bad" ? throw new InvalidOperationException("row " + i.Id) : Li(i.Title)))), "#app");

        Scheduler.Batch(() =>
        {
            list.Add(new(2, "bad"));
            list[1] = new(2, "b");
            list.Add(new(3, "bad"));
            list[2] = new(4, "d");
        });

        Assert.Equal("a,b,d", Items(Dom.Html));
        Assert.Equal(["row 2", "row 3"], errors);
    }

    [Fact]
    public void An_index_whose_row_threw_is_drawn_again_by_a_touch_later_in_the_same_update()
    {
        var item = new SignalRowItem(2, "bad");
        var list = new SignalList<SignalRowItem>([new(1, "a")]);
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        var draws = 0;
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i =>
            i.Id == 2 && draws++ == 0 ? throw new InvalidOperationException("row 2") : Li(i.Title)))), "#app");

        Scheduler.Batch(() =>
        {
            list.Add(item);
            item.Title = "b";
            list.Touch(1);
        });

        Assert.Equal("a,b", Items(Dom.Html));
        Assert.Equal(["row 2"], errors);
    }

    [Fact]
    public void A_replay_that_goes_on_as_a_diff_after_a_row_threw_still_reports_it()
    {
        // The set of a key that is already there stops the replay, and by the end of the update the list is right again.
        var list = new SignalList<int>([1, 2, 3]);
        var draws = 0;
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i =>
            i == 9 && draws++ == 0 ? throw new InvalidOperationException("row 9") : Li(i.ToString())))), "#app");

        Scheduler.Batch(() =>
        {
            list.Add(9);
            list[0] = 2;
            list[1] = 1;
        });

        Assert.Equal("2,1,3,9", Items(Dom.Html));
        Assert.Equal(["row 9"], errors);
    }

    [Fact]
    public void A_replay_that_a_lost_touch_ends_after_a_row_threw_renders_the_rows_there_are()
    {
        var list = new SignalList<SignalRowItem>([new(1, "a"), new(2, "b"), new(3, "c")]);
        var draws = 0;
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i =>
            i.Id == 9 && draws++ == 0 ? throw new InvalidOperationException("row 9") : Li(i.Title)))), "#app");

        Scheduler.Batch(() =>
        {
            var (first, second) = (list.Peek(0), list.Peek(1));
            list.Insert(0, new(9, "i"));
            list[1] = second;
            list[2] = first;
            first.Title = "A";
            list.Touch(2);
        });

        Assert.Equal("i,b,A,c", Items(Dom.Html));
        Assert.Equal(["row 9"], errors);
    }

    // --- Remove all and add range -------------------------------------------------------------------------------

    [Fact]
    public void Remove_all_whose_match_reads_the_list_sees_it_whole_and_leaves_no_stale_value()
    {
        var list = new SignalList<int>([1, 2, 3, 4]);
        var sum = new Computed<int>(() => list.Sum());
        var sums = new List<int>();

        Assert.Equal(1, list.RemoveAll(i =>
        {
            sums.Add(sum.Value);
            return i == 1;
        }));

        Assert.Equal([10, 10, 10, 10], sums);
        Assert.Equal(9, sum.Value);
    }

    [Fact]
    public void Remove_all_whose_match_changes_the_list_throws_and_removes_nothing()
    {
        var list = new SignalList<int>([1, 2, 3]);

        Assert.Throws<InvalidOperationException>(() => list.RemoveAll(i =>
        {
            if (i == 2)
            {
                list.Add(4);
            }

            return true;
        }));

        Assert.Equal([1, 2, 3, 4], list);
    }

    [Fact]
    public void A_list_can_add_its_own_items_and_a_query_over_them()
    {
        var list = new SignalList<int>([1, 2]);
        var runs = 0;
        _ = new Effect(() => { runs++; _ = list.Count; });

        list.AddRange(list);
        list.AddRange(list.Where(i => i == 2));
        list.AddRange(list.Peek());

        Assert.Equal([1, 2, 1, 2, 2, 2, 1, 2, 1, 2, 2, 2], list);
        Assert.Equal(4, runs);
    }

    private sealed class NeverEqual : IEqualityComparer<int>
    {
        public bool Equals(int x, int y) => false;

        public int GetHashCode(int obj) => obj;
    }

    // --- Many changes far from the end in one update ------------------------------------------------------------

    private static void InsertInFront(SignalList<int> list, int from, int count) => Scheduler.Batch(() =>
    {
        for (var i = 0; i < count; i++)
        {
            list.Insert(0, from + i);
        }
    });

    [Fact]
    public void A_few_inserts_in_front_of_a_long_list_are_applied_one_by_one()
    {
        var (list, keys, builds) = MountInts([.. Enumerable.Range(0, 2_000)]);
        var (keysBefore, buildsBefore) = (keys(), builds());

        InsertInFront(list, 10_000, 15);

        Assert.Equal(15, keys() - keysBefore);
        Assert.Equal(15, builds() - buildsBefore);
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Fact]
    public void Many_inserts_in_front_of_a_long_list_are_one_diff_that_builds_only_the_new_rows()
    {
        // Applied one by one, each would shift the 2,000 rows after it.
        var (list, keys, builds) = MountInts([.. Enumerable.Range(0, 2_000)]);
        var (keysBefore, buildsBefore) = (keys(), builds());

        InsertInFront(list, 10_000, 200);

        Assert.Equal(2_400, keys() - keysBefore);   // the 200 inserted ones are looked up first
        Assert.Equal(200, builds() - buildsBefore);
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Fact]
    public void Many_adds_at_the_end_of_a_long_list_are_applied_one_by_one()
    {
        var (list, keys, _) = MountInts([.. Enumerable.Range(0, 2_000)]);
        var before = keys();

        list.AddRange([.. Enumerable.Range(10_000, 1_000)]);

        Assert.Equal(1_000, keys() - before);
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(2, true)]
    public void Removing_one_in_ten_of_a_long_list_is_applied_and_one_in_two_is_one_diff(int oneIn, bool diff)
    {
        var (list, keys, builds) = MountInts([.. Enumerable.Range(0, 4_000)]);
        var (keysBefore, buildsBefore) = (keys(), builds());

        list.RemoveAll(i => i % oneIn == 0);

        Assert.Equal(diff ? list.Count : 0, keys() - keysBefore);
        Assert.Equal(buildsBefore, builds());
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Theory]
    [InlineData(5_000, true)]    // the last half: each removal shifts the ones after it that are still to go
    [InlineData(9_000, false)]
    public void Removing_the_end_of_a_long_list_is_one_diff_when_applying_it_would_shift_more(int from, bool diff)
    {
        var (list, keys, builds) = MountInts([.. Enumerable.Range(0, 10_000)]);
        var (keysBefore, buildsBefore) = (keys(), builds());

        list.RemoveAll(i => i >= from);

        Assert.Equal(diff ? from : 0, keys() - keysBefore);
        Assert.Equal(buildsBefore, builds());
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Fact]
    public void A_change_that_an_effect_makes_after_a_diff_is_applied_by_itself()
    {
        // The log still has the 200 inserts then, which the list has already shown.
        var (list, keys, builds) = MountInts([.. Enumerable.Range(0, 2_000)]);
        _ = new Effect(() =>
        {
            if (list.Count is > 2_000 and < 2_205)
            {
                list.Add(50_000 + list.Peek().Count);
            }
        });
        var (keysBefore, buildsBefore) = (keys(), builds());

        InsertInFront(list, 10_000, 200);

        Assert.Equal(2_205, list.Peek().Count);
        Assert.Equal(205, builds() - buildsBefore);
        Assert.InRange(keys() - keysBefore, 2_400, 2_410);   // one diff, not one for each item the effect adds
        Assert.Equal(string.Join(",", list.Peek()), Items(Dom.Html));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_touch_among_many_changes_renders_its_row_again_and_no_other(bool touchFirst)
    {
        // A diff can't tell which row was touched, and would render all 2,000 again.
        var (list, _, builds) = MountInts([.. Enumerable.Range(0, 2_000)]);
        var before = builds();

        Scheduler.Batch(() =>
        {
            if (touchFirst)
            {
                list.Touch(1_999);
            }

            InsertInFront(list, 10_000, 200);
            if (!touchFirst)
            {
                list.Touch(2_199);
            }
        });

        Assert.Equal(201, builds() - before);
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Fact]
    public void After_an_update_with_many_changes_the_next_one_is_applied_one_by_one_again()
    {
        var (list, keys, _) = MountInts([.. Enumerable.Range(0, 2_000)]);
        InsertInFront(list, 10_000, 200);
        var before = keys();

        InsertInFront(list, 20_000, 16);

        Assert.Equal(16, keys() - before);
        Assert.Equal(0, list.LoggedChanges);
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Fact]
    public void Many_moves_across_a_long_list_show_the_items_in_order()
    {
        var (list, _, builds) = MountInts([.. Enumerable.Range(0, 1_000)]);
        var before = builds();

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < 900; i++)
            {
                list.Move(0, 999);
                list.Move(998, 1);
            }
        });

        Assert.Equal(before, builds());
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Theory]
    [InlineData(0, 1, false)]      // each shifts one row
    [InlineData(1, 0, false)]
    [InlineData(0, 999, true)]     // each shifts all of them
    [InlineData(999, 0, true)]
    public void Many_moves_are_one_diff_only_when_they_go_far(int from, int to, bool diff)
    {
        var (list, keys, builds) = MountInts([.. Enumerable.Range(0, 1_000)]);
        var (keysBefore, buildsBefore) = (keys(), builds());

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < 901; i++)
            {
                list.Move(from, to);
            }
        });

        Assert.Equal(diff ? 1_000 : 0, keys() - keysBefore);
        Assert.Equal(buildsBefore, builds());
        Assert.Equal(string.Join(",", list), Items(Dom.Html));
    }

    [Fact]
    public void Randomized_bulk_changes_to_a_long_list_match_a_plain_list()
    {
        // Up to 400 changes in an update, mostly near the front, so some updates are applied and others are a diff.
        var random = new Random(20261228);
        var next = 1_000;
        var expected = Enumerable.Range(0, 300).Select(i => new Item(i, "t" + i)).ToList();
        var list = new SignalList<Item>(expected);
        App.Mount(new Host(() => Ul(Each(() => list, i => i.Id, i => Li(i.Id + ":" + i.Title)))), "#app");

        for (var round = 0; round < 60; round++)
        {
            Scheduler.Batch(() =>
            {
                var shrink = expected.Count > 600;
                for (var c = random.Next(400); c > 0; c--)
                {
                    var at = expected.Count == 0 ? 0 : random.Next(Math.Min(20, expected.Count));
                    var kind = expected.Count < 2 ? 0 : random.Next(shrink ? 3 : 0, 7);
                    if (kind < 4)
                    {
                        var item = new Item(next, "t" + next++);
                        expected.Insert(at, item);
                        list.Insert(at, item);
                    }
                    else if (kind == 4 || shrink)
                    {
                        expected.RemoveAt(at);
                        list.RemoveAt(at);
                    }
                    else if (kind == 5)
                    {
                        var to = random.Next(expected.Count);
                        var item = expected[at];
                        expected.RemoveAt(at);
                        expected.Insert(to, item);
                        list.Move(at, to);
                    }
                    else
                    {
                        var item = expected[at] with { Title = "r" + round };
                        expected[at] = item;
                        list[at] = item;
                    }
                }
            });

            Assert.Equal(string.Join(",", expected.Select(i => i.Id + ":" + i.Title)), Items(Dom.Html));
        }
    }

    [Theory]
    [InlineData(15)]    // applied one by one
    [InlineData(200)]   // one diff
    public void Lists_over_one_signal_list_all_follow_it_also_one_that_was_showing_another(int inserts)
    {
        var list = new SignalList<int>(Enumerable.Range(0, 2_000));
        var other = new SignalList<int>([-1, -2]);
        var away = new Signal<bool>(false);
        App.Mount(new Host(() => Div(
            Ul(Each(() => list, i => i, i => Li(i.ToString()))),
            Ul(Each(() => list, i => i, i => Li(i.ToString()))),
            Ul(Each(() => away.Value ? other : list, i => i, i => Li(i.ToString()))))), "#app");

        away.Value = true;
        InsertInFront(list, 10_000, inserts);
        list.RemoveAt(5);
        away.Value = false;   // its rows are of a version whose changes are no longer kept
        InsertInFront(list, 20_000, inserts);

        var rows = string.Concat(list.Select(i => $"<li>{i}</li>"));
        Assert.Equal(3, Dom.Html.Split("<ul>" + rows).Length - 1);
    }

    // --- Items removed and inserted again among many changes ----------------------------------------------------

    // Takes `count` items out from `from` on, changes each in place and puts it in front, as entries that were updated
    // move to the top of a list.
    private static void MoveChangedToFront(SignalList<SignalRowItem> list, int from, int count) => Scheduler.Batch(() =>
    {
        for (var i = 0; i < count; i++)
        {
            var item = list.Peek(from + i);
            list.RemoveAt(from + i);
            item.Title = "new" + item.Id;
            list.Insert(0, item);
        }
    });

    private static List<SignalRowItem> RowItems(int count) => [.. Enumerable.Range(0, count).Select(i => new SignalRowItem(i, "old" + i))];

    [Theory]
    [InlineData(1_000, 920, 15)]     // applied one by one
    [InlineData(1_000, 920, 80)]     // enough shifted rows for one diff, but the items are back
    [InlineData(10_000, 9_900, 80)]
    [InlineData(10_000, 5_000, 64)]
    [InlineData(10_000, 5_000, 100)]
    public void Items_changed_and_moved_to_the_front_show_the_change(int rows, int from, int count)
    {
        var list = new SignalList<SignalRowItem>(RowItems(rows));
        var builds = 0;
        App.Mount(new Host(() => Ul(Each(() => list, x => x.Id, x => { builds++; return Li(x.Title); }))), "#app");
        var before = builds;

        MoveChangedToFront(list, from, count);

        Assert.Equal(string.Join(",", list.Select(x => x.Title)), Items(Dom.Html));
        Assert.Equal(count, builds - before);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(66)]
    [InlineData(80)]
    public void Template_rows_of_items_changed_and_moved_to_the_front_show_the_change(int count)
    {
        var view = new SignalRows();
        view.Rows.AddRange(RowItems(1_000));
        App.Mount(view, "#app");

        MoveChangedToFront(view.Rows, 900, count);

        Assert.Equal(string.Join(",", view.Rows.Select(x => x.Title)), Items(Dom.Html));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(80)]
    public void Template_rows_with_setup_content_show_a_change_of_an_item_moved_to_the_front(int count)
    {
        var view = new SignalSetupRows();
        view.Rows.AddRange(RowItems(1_000));
        App.Mount(view, "#app");

        MoveChangedToFront(view.Rows, 900, count);

        Assert.Equal(count, Dom.Html.Split("<b>new").Length - 1);
        Assert.Contains("<b>new" + (900 + count - 1) + "</b>", Dom.Html);
        Assert.DoesNotContain("<b>old900</b>", Dom.Html);
    }

    // Equal by Id only, as a record whose other data is not part of its equality.
    private sealed class ById(int id, string title) : IEquatable<ById>
    {
        public int Id => id;

        public string Title => title;

        public bool Equals(ById? other) => other?.Id == id;

        public override bool Equals(object? obj) => Equals(obj as ById);

        public override int GetHashCode() => id;
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(80, false)]
    [InlineData(15, true)]
    [InlineData(80, true)]
    public void Without_a_key_an_equal_item_that_takes_the_place_of_a_removed_one_is_shown(int count, bool template)
    {
        var list = new SignalList<ById>(Enumerable.Range(0, 1_000).Select(i => new ById(i, "old" + i)));
        App.Mount(new Host(() => Ul(template
            ? TemplateRuntime.Rows(() => list, new Template("<li><!--$--></li>"), 2, null, (row, x) => row.Text(1, 1, x.Title))
            : TemplateRuntime.Each(() => list, x => Li(x.Title)))), "#app");

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < count; i++)
            {
                list.RemoveAt(i);
                list.Insert(i, new ById(i, "new" + i));
            }
        });
        Assert.Equal(string.Join(",", list.Select(x => x.Title)), Items(Dom.Html));

        // Every row is drawn again here, from what the list keeps of its items.
        Scheduler.Batch(() =>
        {
            list.Touch(0);
            list.ReplaceAll([.. list.Peek()]);
        });
        Assert.Equal(string.Join(",", list.Select(x => x.Title)), Items(Dom.Html));
    }

    [Fact]
    public void An_item_that_a_set_takes_out_or_puts_back_among_many_changes_shows_its_change()
    {
        var list = new SignalList<SignalRowItem>(RowItems(1_000));
        App.Mount(new Host(() => Ul(Each(() => list, x => x.Id, x => Li(x.Title)))), "#app");

        Scheduler.Batch(() =>
        {
            // Taken out by a set, back by an insert.
            var a = list.Peek(500);
            list[500] = new SignalRowItem(5_000, "x");
            a.Title = "new500";
            list.Insert(0, a);

            // Taken out by a removal, back by a set.
            var b = list.Peek(700);
            list.RemoveAt(700);
            b.Title = "new699";
            list[300] = b;

            for (var i = 0; i < 100; i++)
            {
                list.Insert(0, new SignalRowItem(10_000 + i, "front" + i));
            }
        });

        Assert.Equal(string.Join(",", list.Select(x => x.Title)), Items(Dom.Html));
        Assert.Contains("<li>new500</li>", Dom.Html);
        Assert.Contains("<li>new699</li>", Dom.Html);
    }

    [Fact]
    public void Among_many_changes_an_item_shows_its_last_state_and_one_only_taken_out_is_not_drawn()
    {
        var list = new SignalList<SignalRowItem>(RowItems(1_000));
        var drawn = new List<string>();
        App.Mount(new Host(() => Ul(Each(() => list, x => x.Id, x => { drawn.Add(x.Title); return Li(x.Title); }))), "#app");
        drawn.Clear();

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                list.Insert(0, new SignalRowItem(10_000 + i, "front" + i));
            }

            // Back twice, the second time as another object with the same key.
            var a = list.Peek(600);
            list.RemoveAt(600);
            list.Insert(0, a);
            list.RemoveAt(0);
            list.Insert(0, new SignalRowItem(a.Id, "last"));

            // Out only, and moved by an insert that comes before the removal.
            list.RemoveAt(650);
            list.Insert(0, list.Peek(700));
            list.RemoveAt(701);
        });

        Assert.Equal(string.Join(",", list.Select(x => x.Title)), Items(Dom.Html));
        Assert.Contains("last", drawn);
        Assert.DoesNotContain("old650", drawn);
        Assert.InRange(drawn.Count, 101, 110);   // the new rows and those put back, not the 1,000 that stayed
    }

    [Fact]
    public void A_key_selector_that_clears_the_list_during_many_changes_leaves_it_empty()
    {
        var list = new SignalList<SignalRowItem>(RowItems(1_000));
        var clear = false;
        App.Mount(new Host(() => Ul(Each(() => list, x =>
        {
            if (clear)
            {
                clear = false;
                list.Clear();
            }

            return x.Id;
        }, x => Li(x.Title)))), "#app");

        clear = true;
        MoveChangedToFront(list, 900, 80);

        Assert.Empty(list);
        Assert.Equal("", Items(Dom.Html));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(1_000)]
    [InlineData(4_000)]
    public void Randomized_moves_of_changed_items_match_a_plain_list(int size)
    {
        var random = new Random(20261229);
        var next = size;
        var list = new SignalList<SignalRowItem>(RowItems(size));
        var view = new SignalRows { Rows = list };
        App.Mount(new Host(() => Div(view, Ul(Each(() => list, x => x.Id, x => Li(x.Title))))), "#app");

        for (var round = 0; round < 12; round++)
        {
            Scheduler.Batch(() =>
            {
                // Two changes each, and never more in one update than the list has items: that is a plain diff.
                for (var c = random.Next(Math.Min(150, size / 2)); c > 0; c--)
                {
                    var from = random.Next(list.Peek().Count);
                    var item = list.Peek(from);
                    list.RemoveAt(from);
                    if (random.Next(4) == 0)
                    {
                        item = new SignalRowItem(next, "t" + next++);
                    }
                    else
                    {
                        item.Title = "r" + round + "-" + c;
                    }

                    list.Insert(random.Next(Math.Min(50, list.Peek().Count)), item);
                }
            });

            var rows = string.Concat(list.Select(x => $"<li>{x.Title}</li>"));
            Assert.Equal(2, Dom.Html.Split("<ul>" + rows).Length - 1);
        }
    }

    private record struct Pair(int Id, string Title);

    [Theory]
    [InlineData(15)]
    [InlineData(80)]
    public void Value_type_items_changed_and_moved_to_the_front_show_the_change(int count)
    {
        var list = new SignalList<Pair>(Enumerable.Range(0, 1_000).Select(i => new Pair(i, "old" + i)));
        App.Mount(new Host(() => Div(
            Ul(Each(() => list, x => x.Id, x => Li(x.Title))),
            Ul(TemplateRuntime.Each(() => list, x => Li(x.Title))))), "#app");

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < count; i++)
            {
                var item = list.Peek(900 + i);
                list.RemoveAt(900 + i);
                list.Insert(0, item with { Title = "new" + item.Id });
            }
        });

        var rows = string.Concat(list.Select(x => $"<li>{x.Title}</li>"));
        Assert.Equal(2, Dom.Html.Split("<ul>" + rows).Length - 1);
    }

    [Fact]
    public void Lists_that_have_seen_part_of_the_changes_apply_the_rest_one_by_one()
    {
        // The effect's changes are few, but the log still has those of the first update, which each list has shown.
        var list = new SignalList<SignalRowItem>(RowItems(1_000));
        var keys = 0;
        Node Rows() => Ul(Each(() => list, x => { keys++; return x.Id; }, x => Li(x.Title)));
        App.Mount(new Host(() => Div(Rows(), Rows())), "#app");
        void AddInFront(int id, int count) => Scheduler.Batch(() =>
        {
            for (var i = 0; i < count; i++)
            {
                list.Insert(0, new SignalRowItem(id + i, "new" + (id + i)));
            }
        });
        var added = false;
        _ = new Effect(() =>
        {
            if (list[0].Id != 0 && !added)
            {
                added = true;
                AddInFront(20_000, 20);
            }
        });
        keys = 0;

        AddInFront(10_000, 100);

        var rows = string.Concat(list.Peek().Select(x => $"<li>{x.Title}</li>"));
        Assert.Equal(2, Dom.Html.Split("<ul>" + rows).Length - 1);
        // For each list, one diff of 1,100 rows and a look at the changes; a second diff would read 1,120 more keys.
        Assert.InRange(keys, 2_200, 2_700);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removed_items_are_not_held_after_the_update(bool shown)
    {
        var list = new SignalList<SignalRowItem>();
        if (shown)
        {
            App.Mount(new Host(() => Ul(Each(() => list, x => x.Id, x => Li(x.Title)))), "#app");
        }

        var gone = RemoveSome(list);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal(0, list.LoggedChanges);
        Assert.All(gone, item => Assert.False(item.TryGetTarget(out _)));
        Assert.Equal(1_998, list.Count);
    }

    // In a method of its own, so that no local keeps an item.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<SignalRowItem>[] RemoveSome(SignalList<SignalRowItem> list)
    {
        list.AddRange(RowItems(4_000));
        WeakReference<SignalRowItem>[] gone = [new(list.Peek(0)), new(list.Peek(2)), new(list.Peek(1)), new(list.Peek(3))];
        list.RemoveAll(x => x.Id % 2 == 0);
        list.RemoveAt(0);
        list[0] = new SignalRowItem(5_000, "x");
        list.RemoveAt(0);
        return gone;
    }
}
