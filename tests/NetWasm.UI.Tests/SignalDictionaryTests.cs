using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>SignalDictionary: per-key tracking, whole-dictionary tracking, and cleanup of key nodes.</summary>
public class SignalDictionaryTests : RendererTest
{
    [Fact]
    public void A_reader_of_one_key_re_runs_only_for_that_key()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var runsA = 0;
        _ = new Effect(() => { runsA++; _ = d["a"]; });

        d["b"] = 20;
        d.Add("c", 3);
        d.Remove("c");
        Assert.Equal(1, runsA);

        d["a"] = 10;
        Assert.Equal(2, runsA);

        d["a"] = 10;   // equal value
        Assert.Equal(2, runsA);
    }

    [Fact]
    public void An_absent_key_is_tracked_until_it_appears_and_after_it_goes()
    {
        var d = new SignalDictionary<string, string>();
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(d.TryGetValue("theme", out var v) ? v : "-"));
        var has = new List<bool>();
        _ = new Effect(() => has.Add(d.ContainsKey("theme")));

        d["other"] = "x";
        d["theme"] = "dark";
        d.Remove("theme");

        Assert.Equal(["-", "dark", "-"], seen);
        Assert.Equal([false, true, false], has);
    }

    [Fact]
    public void Count_and_keys_track_keys_added_or_removed_and_not_value_changes()
    {
        var d = new SignalDictionary<int, string>();
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(d.Count + ":" + string.Join(",", d.Keys) + ":" + string.Join(",", ((IDictionary<int, string>)d).Keys)));

        d.Add(1, "x");
        d[2] = "y";
        d[1] = "z";      // a value change: the key set is the same
        d.Touch(2);      // likewise
        d.Remove(1);

        Assert.Equal(["0::", "1:1:1", "2:1,2:1,2", "1:2:2"], seen);
    }

    [Fact]
    public void Values_and_enumeration_track_every_change()
    {
        var d = new SignalDictionary<int, string>();
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(string.Join(",", d.Values) + ":" + d.Sum(p => p.Key)));

        d.Add(1, "x");
        d[2] = "y";
        d[1] = "z";
        d.Remove(2);

        Assert.Equal([":0", "x:1", "x,y:3", "z,y:3", "z:1"], seen);
    }

    [Fact]
    public void Strings_compare_ordinally_by_default_and_a_comparer_can_be_given()
    {
        var ordinal = new SignalDictionary<string, int> { ["a"] = 1 };
        Assert.False(ordinal.ContainsKey("A"));

        var ignoreCase = new SignalDictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 1 };
        Assert.True(ignoreCase.ContainsKey("A"));
    }

    [Fact]
    public void Clear_re_runs_readers_of_present_keys_and_of_the_whole_only()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1 };
        var runsA = 0;
        var runsMissing = 0;
        var runsCount = 0;
        _ = new Effect(() => { runsA++; _ = d.ContainsKey("a"); });
        _ = new Effect(() => { runsMissing++; _ = d.ContainsKey("zzz"); });
        _ = new Effect(() => { runsCount++; _ = d.Count; });

        d.Clear();
        d.Clear();   // already empty: nothing

        Assert.Equal(2, runsA);
        Assert.Equal(1, runsMissing);
        Assert.Equal(2, runsCount);
    }

    [Fact]
    public void Replace_all_re_runs_only_keys_that_went_came_or_changed()
    {
        var d = new SignalDictionary<string, int> { ["same"] = 1, ["gone"] = 2, ["changed"] = 3 };
        var runs = new Dictionary<string, int>();
        foreach (var k in new[] { "same", "gone", "changed", "new" })
        {
            runs[k] = 0;
            _ = new Effect(() => { runs[k]++; _ = d.TryGetValue(k, out _); });
        }

        d.ReplaceAll(new Dictionary<string, int> { ["same"] = 1, ["changed"] = 30, ["new"] = 4 });

        Assert.Equal(1, runs["same"]);
        Assert.Equal(2, runs["gone"]);
        Assert.Equal(2, runs["changed"]);
        Assert.Equal(2, runs["new"]);
        Assert.Equal(3, d.Count);
    }

    [Fact]
    public void Replace_all_with_nothing_changed_re_runs_nobody_and_keeps_keys_and_values()
    {
        // Keys and values that compare equal to the ones there are no change: the dictionary keeps what it has, so
        // the key set its readers saw is still the one it holds.
        var d = new SignalDictionary<string, string>(null, StringComparer.OrdinalIgnoreCase, StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = "x",
            ["b"] = "y",
        };
        var runs = 0;
        _ = new Effect(() => { runs++; _ = d.Count; _ = string.Join(",", d.Values); _ = d.TryGetValue("a", out _); });

        d.ReplaceAll(new Dictionary<string, string> { ["B"] = "Y", ["A"] = "X" });

        Assert.Equal(1, runs);
        Assert.Equal("a,b", string.Join(",", d.Keys));
        Assert.Equal("x", d["A"]);
    }

    [Fact]
    public void Replace_all_with_only_value_changes_leaves_key_set_readers_alone()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        var keyRuns = 0;
        var valueRuns = 0;
        var bRuns = 0;
        _ = new Effect(() => { keyRuns++; _ = d.Keys.ToList(); });
        _ = new Effect(() => { valueRuns++; _ = d.Values.ToList(); });
        _ = new Effect(() => { bRuns++; _ = d["b"]; });

        // Two values change, in one update; "b" keeps its value, so its reader stays put too.
        d.ReplaceAll(new Dictionary<string, int> { ["a"] = 10, ["b"] = 2, ["c"] = 30 });

        Assert.Equal((1, 2, 1), (keyRuns, valueRuns, bRuns));
        Assert.Equal((10, 2, 30), (d["a"], d["b"], d["c"]));
    }

    [Fact]
    public void Replace_all_that_only_adds_keys_re_runs_key_set_readers_once_and_leaves_kept_keys_alone()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1 };
        var keys = new List<string>();
        var aRuns = 0;
        _ = new Effect(() => keys.Add(string.Join(",", d.Keys.Order())));
        _ = new Effect(() => { aRuns++; _ = d["a"]; });

        // The new keys come first, so the first change found is an addition.
        d.ReplaceAll(new Dictionary<string, int> { ["b"] = 2, ["c"] = 3, ["a"] = 1 });

        Assert.Equal(["a", "a,b,c"], keys);
        Assert.Equal(1, aRuns);
        Assert.Equal((2, 3), (d["b"], d["c"]));
    }

    [Fact]
    public void Touch_re_runs_readers_of_a_value_edited_in_place()
    {
        var list = new List<string> { "a" };
        var d = new SignalDictionary<string, List<string>> { ["k"] = list };
        var seen = new List<int>();
        _ = new Effect(() => seen.Add(d["k"].Count));

        list.Add("b");
        d.Touch("k");
        d.Touch("absent");

        Assert.Equal([1, 2], seen);
    }

    [Fact]
    public void Key_nodes_go_when_their_readers_go()
    {
        var d = new SignalDictionary<int, int>();
        var effects = new List<Effect>();
        for (var i = 0; i < 100; i++)
        {
            var k = i;
            effects.Add(new Effect(() => _ = d.ContainsKey(k)));
        }

        Assert.Equal(100, d.TrackedKeys);
        foreach (var e in effects)
        {
            e.Dispose();
        }

        Assert.Equal(0, d.TrackedKeys);

        // Reads outside any computation make no node.
        _ = d.ContainsKey(1);
        Assert.Equal(0, d.TrackedKeys);
    }

    [Fact]
    public void Peeking_does_not_track()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1 };
        var runs = 0;
        _ = new Effect(() => { runs++; _ = d.TryPeek("a", out _); });

        d["a"] = 2;

        Assert.Equal(1, runs);
    }

    [Fact]
    public void Collection_interface_members_work_and_track()
    {
        IDictionary<string, int> d = new SignalDictionary<string, int>(
            [new KeyValuePair<string, int>("a", 1)], null, null);
        var seen = new List<int>();
        _ = new Effect(() => seen.Add(d.Keys.Count + d.Values.Count));

        d.Add(new KeyValuePair<string, int>("b", 2));
        Assert.True(d.Contains(new KeyValuePair<string, int>("b", 2)));
        Assert.False(d.Contains(new KeyValuePair<string, int>("b", 3)));
        Assert.False(d.Contains(new KeyValuePair<string, int>("absent", 2)));
        Assert.False(d.Remove(new KeyValuePair<string, int>("b", 3)));
        Assert.True(d.Remove(new KeyValuePair<string, int>("b", 2)));
        var copy = new KeyValuePair<string, int>[1];
        d.CopyTo(copy, 0);

        Assert.Equal("a", copy[0].Key);
        Assert.Equal([2, 4, 2], seen);
        Assert.False(d.IsReadOnly);
        Assert.Throws<ArgumentNullException>(() => ((SignalDictionary<string, int>)d).ReplaceAll(null!));
    }

    [Fact]
    public void Removing_an_absent_key_returns_false_and_re_runs_nobody()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1 };
        var runs = 0;
        _ = new Effect(() => { runs++; _ = d.Count; _ = d.TryGetValue("x", out _); });

        Assert.False(d.Remove("x"));

        Assert.Equal(1, runs);
        Assert.Single(d);
    }

    [Fact]
    public void The_non_generic_enumerator_sees_every_entry_and_tracks()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var seen = new List<int>();
        _ = new Effect(() =>
        {
            var n = 0;
            foreach (var _ in (System.Collections.IEnumerable)d)
            {
                n++;
            }

            seen.Add(n);
        });

        d["c"] = 3;

        Assert.Equal([2, 3], seen);
    }

    [Fact]
    public void A_copy_of_another_dictionary_made_in_an_effect_does_not_track_the_original()
    {
        var original = new SignalDictionary<string, int> { ["a"] = 1 };
        SignalDictionary<string, int>? copy = null;
        var runs = 0;
        _ = new Effect(() => { runs++; copy = new SignalDictionary<string, int>(original, null, null); });

        original["a"] = 2;
        original["b"] = 3;

        Assert.Equal(1, runs);
        Assert.Equal(1, copy!["a"]);
        Assert.False(copy.ContainsKey("b"));
    }

    [Fact]
    public void A_value_comparer_decides_whether_a_set_changes_the_key()
    {
        var d = new SignalDictionary<string, string>(null, null, StringComparer.OrdinalIgnoreCase) { ["k"] = "a" };
        var runs = 0;
        _ = new Effect(() => { runs++; _ = d["k"]; });

        d["k"] = "A";

        Assert.Equal(1, runs);
    }

    [Fact]
    public void In_a_page_only_the_text_that_reads_the_changed_key_updates()
    {
        var d = new SignalDictionary<string, string> { ["theme"] = "light", ["lang"] = "en" };
        var themeReads = 0;
        var langReads = 0;
        App.Mount(new Lambda(() => Div(
            P(Text(() => { themeReads++; return d["theme"]; })),
            P(Text(() => { langReads++; return d["lang"]; })))), "#app");

        d["theme"] = "dark";

        Assert.Equal("<div><p>dark</p><p>en</p></div>", Dom.Html);
        Assert.Equal(2, themeReads);
        Assert.Equal(1, langReads);
    }
}
