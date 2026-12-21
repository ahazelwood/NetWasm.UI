using System.Collections;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>The edges of SignalList, SignalDictionary and their keyed-list replay that the main tests don't reach.</summary>
public sealed class ReactiveModelEdgeTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    // Never equal, even to itself: every write is logged, as with a comparer that disagrees with the key's Equals.
    private sealed class NeverEqual<T> : IEqualityComparer<T>
    {
        public bool Equals(T? x, T? y) => false;

        public int GetHashCode(T obj) => 0;
    }

    [Fact]
    public void A_signal_list_is_writable_and_its_non_generic_enumerator_tracks()
    {
        var list = new SignalList<int>([1, 2]);
        var runs = 0;
        _ = new Effect(() =>
        {
            foreach (var _ in (IEnumerable)list)
            {
            }

            runs++;
        });

        list.Add(3);

        Assert.False(((ICollection<int>)list).IsReadOnly);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void A_signal_dictionary_non_generic_enumerator_tracks_and_removing_a_missing_key_changes_nothing()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1 };
        var runs = 0;
        _ = new Effect(() =>
        {
            foreach (var _ in (IEnumerable)d)
            {
            }

            runs++;
        });

        Assert.False(d.Remove("missing"));
        Assert.Equal(1, runs);

        d["b"] = 2;
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Setting_an_equal_item_into_a_list_keyed_by_its_items_keeps_the_row()
    {
        var list = new SignalList<string>(["a", "b"], new NeverEqual<string>());
        var builds = 0;
        App.Mount(new Host(() => Ul(TemplateRuntime.Each(() => list, s => { builds++; return Li(s); }))), "#app");
        Dom.Log.Clear();

        list[0] = new string('a', 1);   // a different instance, the same key

        Assert.Equal(2, builds);
        Assert.Empty(Dom.Log);
        Assert.Contains("<li>a</li><li>b</li>", Dom.Html);
    }

    [Fact]
    public void Setting_the_same_item_into_template_rows_rebinds_nothing()
    {
        var a = new SignalRowItem(1, "a");
        var view = new SignalRows { Rows = new SignalList<SignalRowItem>([a], new NeverEqual<SignalRowItem>()) };
        App.Mount(view, "#app");
        a.Title = "edited in place";
        Dom.Log.Clear();

        view.Rows[0] = a;   // logged (the comparer never matches), but the row shows this very item already

        Assert.Empty(Dom.Log);
        Assert.Contains("<li>a</li>", Dom.Html);   // not rebound: in-place edits need Changed
    }

    [Fact]
    public void A_replayed_edit_outside_the_rendered_rows_is_refused_so_the_list_is_diffed()
    {
        var list = new SignalList<int>([1, 2, 3]);
        For<int, int>? each = null;
        App.Mount(new Host(() => Ul(each = Each(() => (IReadOnlyList<int>)list, i => i, i => Li(i.ToString())))), "#app");
        var sink = (IChangeSink)each!;

        Assert.False(sink.Remove(3));
        Assert.False(sink.Remove(-1));
        Assert.False(sink.Move(0, 3));
        Assert.False(sink.Move(3, 0));
        Assert.True(sink.Move(1, 1));
        Assert.False(sink.Insert(4, 9));
        Assert.False(sink.Insert(0, 1));   // key 1 is already there

        Assert.Contains("<li>1</li><li>2</li><li>3</li>", Dom.Html);
    }

    [Fact]
    public void An_ilist_property_loops_with_html_each()
    {
        IList<int> items = new SignalList<int>([1]);
        App.Mount(new Host(() => Ul(Each(() => items, i => i, i => Li(i.ToString())))), "#app");
        Dom.Log.Clear();

        items.Add(2);

        Assert.Equal(1, Dom.Log.Count(e => e.Op == "InsertBefore"));
        Assert.Contains("<li>1</li><li>2</li>", Dom.Html);
    }
}
