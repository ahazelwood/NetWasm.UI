using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Many <see cref="SignalDictionary{TKey, TValue}"/> writes in one batch (Scheduler.Batch, or an event handler, which is
/// one batch): each key's readers re-run once, and a loop over the keys (<c>DictionaryRows.nwui</c>) renders once with
/// every row right.
/// </summary>
public sealed class DictionaryBatchTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private string Items() =>
        string.Join(",", Dom.QueryAll("li").Select(li => System.Text.RegularExpressions.Regex.Replace(li.ToHtml(), "<[^>]*>", string.Empty)));

    [Fact]
    public void Many_dictionary_writes_in_one_batch_rerun_each_key_reader_once()
    {
        var labels = new SignalDictionary<string, string>();
        var runs = new Dictionary<string, int> { ["a"] = 0, ["b"] = 0, ["count"] = 0 };
        _ = new Effect(() => { _ = labels.TryGetValue("a", out _); runs["a"]++; });
        _ = new Effect(() => { _ = labels.TryGetValue("b", out _); runs["b"]++; });
        _ = new Effect(() => { _ = labels.Count; runs["count"]++; });

        Scheduler.Batch(() =>
        {
            labels["a"] = "1";
            labels["a"] = "2";
            labels["b"] = "x";
            labels["c"] = "y";
            labels.Remove("c");
        });

        Assert.Equal((2, 2, 2), (runs["a"], runs["b"], runs["count"]));
        Assert.Equal("2", labels["a"]);
        Assert.False(labels.ContainsKey("c"));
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
    public void Replace_all_that_removes_and_adds_keys_updates_a_keyed_loop_that_reads_with_the_indexer()
    {
        // The row reads its key with the indexer, which throws for a key that is gone: the loop must drop the row
        // before the row's binding would run.
        var view = new DictionaryRows();
        App.Mount(view, "#app");
        Scheduler.Batch(() =>
        {
            view.Settings["a"] = "A";
            view.Settings["b"] = "B";
            view.Settings["c"] = "C";
        });

        view.Settings.ReplaceAll(new Dictionary<string, string> { ["a"] = "A2", ["d"] = "D" });

        Assert.Equal(new[] { "a=A2", "d=D" }, Items().Split(',').OrderBy(r => r, StringComparer.Ordinal));

        view.Settings.ReplaceAll(new Dictionary<string, string>());
        Assert.Equal("", Items());
    }

    [Fact]
    public void A_value_change_updates_its_row_without_running_the_loop_over_the_keys_again()
    {
        var settings = new SignalDictionary<string, string> { ["a"] = "A", ["b"] = "B" };
        var loops = 0;
        App.Mount(new Host(() => Ul(Each(
            () => { loops++; return settings.Keys.ToList(); },
            k => k,
            k => Li(Text(() => k + "=" + settings[k]))))), "#app");
        var rows = Dom.QueryAll("li");

        settings["a"] = "A2";
        settings.Touch("b");

        Assert.Equal(1, loops);
        Assert.Equal("a=A2,b=B", Items());
        Assert.Same(rows[0], Dom.QueryAll("li")[0]);

        settings["c"] = "C";
        Assert.Equal(2, loops);
        Assert.Equal("a=A2,b=B,c=C", Items());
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
