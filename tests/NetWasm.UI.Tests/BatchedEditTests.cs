using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

[Reactive]
public partial class BatchShelf
{
    public partial string Name { get; set; }

    public partial IList<ScenarioCard> Books { get; set; }

    public partial IDictionary<string, string> Labels { get; }
}

/// <summary>Many edits in one batch (Scheduler.Batch, or an event handler, which is one batch): one render, every row right.</summary>
public sealed class BatchedEditTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private string Items() =>
        string.Join(",", Dom.QueryAll("li").Select(li => System.Text.RegularExpressions.Regex.Replace(li.ToHtml(), "<[^>]*>", string.Empty)));

    private int builds;

    private void MountList(IList<int> list) =>
        App.Mount(new Host(() => Ul(Each(() => list, i => i, i => { builds++; return Li(i.ToString()); }))), "#app");

    [Fact]
    public void Several_adds_in_one_batch_render_once_and_build_only_the_new_rows()
    {
        var list = new SignalList<int>([1, 2]);
        MountList(list);
        var batches = Dom.BatchCount;
        builds = 0;

        Scheduler.Batch(() =>
        {
            list.Add(3);
            list.Add(4);
            list.Add(5);
        });

        Assert.Equal("1,2,3,4,5", Items());
        Assert.Equal(1, Dom.BatchCount - batches);
        Assert.Equal(3, builds);
    }

    [Fact]
    public void Mixed_edits_in_one_batch_are_applied_in_order()
    {
        var list = new SignalList<int>([1, 2, 3, 4]);
        MountList(list);
        var batches = Dom.BatchCount;
        builds = 0;

        Scheduler.Batch(() =>
        {
            list.Add(5);          // 1 2 3 4 5
            list.Insert(0, 0);    // 0 1 2 3 4 5
            list.RemoveAt(2);     // 0 1 3 4 5
            list.Move(0, 4);      // 1 3 4 5 0
            list[1] = 9;          // 1 9 4 5 0
            list.Add(6);          // 1 9 4 5 0 6
            list.Remove(4);       // 1 9 5 0 6
        });

        Assert.Equal("1,9,5,0,6", Items());
        Assert.Equal(1, Dom.BatchCount - batches);
        Assert.Equal(4, builds);   // only the keys that are new to the list: 5, 0, 9 and 6
    }

    [Fact]
    public void A_batch_larger_than_the_change_log_falls_back_to_the_diff_and_is_still_right()
    {
        var list = new SignalList<int>([1, 2]);
        MountList(list);
        builds = 0;

        Scheduler.Batch(() =>
        {
            for (var i = 3; i <= 100; i++)
            {
                list.Add(i);
            }

            list.RemoveAt(0);
            list.Move(0, 50);
        });

        var expected = new List<int>(Enumerable.Range(2, 99));
        var moved = expected[0];
        expected.RemoveAt(0);
        expected.Insert(50, moved);
        Assert.Equal(string.Join(",", expected), Items());
        Assert.Equal(98, builds);   // the new rows only: the diff keeps every row whose key stayed
    }

    [Fact]
    public void Adding_rows_in_an_event_handler_is_one_batch()
    {
        var list = new SignalList<int>();
        App.Mount(new Host(() => Div(
            Button("add", OnClick(() =>
            {
                for (var i = 0; i < 3; i++)
                {
                    list.Add(list.Count);
                }
            })),
            Ul(Each(() => (IReadOnlyList<int>)list, i => i, i => Li(i.ToString()))))), "#app");
        var batches = Dom.BatchCount;

        Fire(Dom.Query("button")!, "click");
        Fire(Dom.Query("button")!, "click");

        Assert.Equal("0,1,2,3,4,5", Items());
        Assert.Equal(2, Dom.BatchCount - batches);
    }

    [Fact]
    public void A_reactive_class_list_takes_batched_adds_an_assignment_and_item_edits()
    {
        var shelf = new BatchShelf { Name = "fiction" };
        App.Mount(new Host(() => Div(
            H2(Text(() => shelf.Name + " (" + shelf.Books.Count.ToString() + ")")),
            Ul(Each(() => shelf.Books, b => b.Id, b => Li(Text(() => b.Title)))))), "#app");
        var batches = Dom.BatchCount;

        Scheduler.Batch(() =>
        {
            shelf.Books.Add(new ScenarioCard(1, "a"));
            shelf.Books.Add(new ScenarioCard(2, "b"));
            shelf.Name = "novels";
        });
        Assert.Equal("a,b", Items());
        Assert.Contains("novels (2)", Dom.Html);
        Assert.Equal(1, Dom.BatchCount - batches);

        // A fetched List<T> assigned whole: copied in, diffed once by key.
        var keep = shelf.Books[1];
        shelf.Books = new List<ScenarioCard> { keep, new(3, "c"), new(4, "d") };
        Assert.Equal("b,c,d", Items());
        Assert.Contains("novels (3)", Dom.Html);

        Scheduler.Batch(() =>
        {
            keep.Title = "B";
            shelf.Books[1].Title = "C";
            shelf.Books.RemoveAt(2);
        });
        Assert.Equal("B,C", Items());
    }

    [Fact]
    public void Many_dictionary_writes_in_one_batch_rerun_each_key_reader_once()
    {
        var shelf = new BatchShelf();
        var runs = new Dictionary<string, int> { ["a"] = 0, ["b"] = 0, ["count"] = 0 };
        _ = new Effect(() => { _ = shelf.Labels.TryGetValue("a", out _); runs["a"]++; });
        _ = new Effect(() => { _ = shelf.Labels.TryGetValue("b", out _); runs["b"]++; });
        _ = new Effect(() => { _ = shelf.Labels.Count; runs["count"]++; });

        Scheduler.Batch(() =>
        {
            shelf.Labels["a"] = "1";
            shelf.Labels["a"] = "2";
            shelf.Labels["b"] = "x";
            shelf.Labels["c"] = "y";
            shelf.Labels.Remove("c");
        });

        Assert.Equal((2, 2, 2), (runs["a"], runs["b"], runs["count"]));
        Assert.Equal("2", shelf.Labels["a"]);
        Assert.False(shelf.Labels.ContainsKey("c"));
    }

    [Fact]
    public void A_template_loops_over_a_dictionarys_keys_and_updates_rows_by_key()
    {
        var view = new DictionaryRows();
        App.Mount(view, "#app");

        Scheduler.Batch(() =>
        {
            view.Settings["theme"] = "dark";
            view.Settings["lang"] = "fr";
            view.Settings["size"] = "m";
        });
        Assert.Equal("theme=dark,lang=fr,size=m", Items());

        var themeRow = Dom.QueryAll("li")[0];
        view.Settings["theme"] = "light";   // one key: that row's text only
        Assert.Equal("theme=light,lang=fr,size=m", Items());
        Assert.Same(themeRow, Dom.QueryAll("li")[0]);

        Scheduler.Batch(() =>
        {
            view.Settings.Remove("lang");
            view.Settings["zoom"] = "2";
        });

        // The rows follow the dictionary's order, which .NET doesn't define once a key was removed (a new key can
        // take the removed one's slot), so compare them as a set; docs/reactivity.md says to sort the keys for a fixed order.
        Assert.Equal(new[] { "size=m", "theme=light", "zoom=2" }, Items().Split(',').OrderBy(r => r, StringComparer.Ordinal));
    }

    [Fact]
    public void Removing_in_a_batch_drops_exactly_those_rows()
    {
        var list = new SignalList<int>(Enumerable.Range(1, 10));
        MountList(list);
        var kept = Dom.QueryAll("li")[1];   // the row of 2
        var batches = Dom.BatchCount;
        var logged = Dom.Log.Count;
        builds = 0;

        Scheduler.Batch(() =>
        {
            list.RemoveAt(0);                     // 2..10
            list.Remove(5);                       // 2 3 4 6 7 8 9 10
            list.RemoveAll(i => i % 3 == 0);      // 2 4 7 8 10
        });

        Assert.Equal("2,4,7,8,10", Items());
        Assert.Equal(1, Dom.BatchCount - batches);
        Assert.Equal(0, builds);
        Assert.Same(kept, Dom.QueryAll("li")[0]);
        Assert.DoesNotContain(Dom.Log.Skip(logged), e => e.Op == "InsertBefore");
    }

    [Fact]
    public void Removing_from_a_reactive_class_list_in_a_handler_and_clearing_it_update_the_rows()
    {
        var shelf = new BatchShelf();
        for (var i = 1; i <= 5; i++)
        {
            shelf.Books.Add(new ScenarioCard(i, "b" + i.ToString()));
        }

        App.Mount(new Host(() => Div(
            Button("drop", OnClick(() =>
            {
                shelf.Books.RemoveAt(4);
                shelf.Books.Remove(shelf.Books[0]);
            })),
            P(Text(() => shelf.Books.Count.ToString() + " books")),
            Ul(Each(() => shelf.Books, b => b.Id, b => Li(Text(() => b.Title)))))), "#app");

        Fire(Dom.Query("button")!, "click");
        Assert.Equal("b2,b3,b4", Items());
        Assert.Contains("3 books", Dom.Html);

        shelf.Books.Clear();
        Assert.Equal("", Items());
        Assert.Contains("0 books", Dom.Html);

        shelf.Books.Add(new ScenarioCard(9, "again"));
        Assert.Equal("again", Items());
    }

    [Fact]
    public void Removing_and_clearing_dictionary_keys_updates_a_keyed_loop_and_their_readers()
    {
        var view = new DictionaryRows();
        App.Mount(view, "#app");
        Scheduler.Batch(() =>
        {
            foreach (var k in new[] { "a", "b", "c", "d" })
            {
                view.Settings[k] = k.ToUpperInvariant();
            }
        });
        var bRuns = 0;
        _ = new Effect(() => { _ = view.Settings.TryGetValue("b", out _); bRuns++; });

        Scheduler.Batch(() =>
        {
            view.Settings.Remove("a");
            view.Settings.Remove("c");
        });
        Assert.Equal("b=B,d=D", Items());
        Assert.Equal(1, bRuns);   // b itself didn't change

        view.Settings.Clear();
        Assert.Equal("", Items());
        Assert.Equal(2, bRuns);
        Assert.Equal(0, view.Settings.Count);
    }

    [Fact]
    public void A_key_changed_and_removed_in_one_batch_is_safe_when_the_row_reads_it_with_TryGetValue()
    {
        var settings = new SignalDictionary<string, string> { ["a"] = "A", ["b"] = "B" };
        App.Mount(new Host(() => Ul(Each(
            () => settings.Keys.ToList(),
            k => k,
            k => Li(Text(() => k + "=" + (settings.TryGetValue(k, out var v) ? v : "")))))), "#app");

        Scheduler.Batch(() =>
        {
            settings["a"] = "changed";   // queues the row's binding first
            settings.Remove("a");        // then the loop, which drops the row
        });

        Assert.Equal("b=B", Items());
    }
}
