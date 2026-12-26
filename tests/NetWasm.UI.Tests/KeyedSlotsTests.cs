using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// KeyedList keeps each item's entry in a slot that is released when the item goes and reused by the next new item.
/// These tests drive long seeded sequences of list changes (inserts, removals, moves, swaps, reversals, shuffles,
/// replaced items, clears) through For and check after every step that the DOM shows the list, that every item
/// rendered is cleaned up exactly once, and that a slot is never shared by two live items.
/// </summary>
public class KeyedSlotsTests : RendererTest
{
    private sealed record Item(int Id, int Version);

    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private static string Text(string html) =>
        html.Replace("<ul>", "").Replace("</ul>", "").Replace("<!---->", "").Replace("<li>", "").Replace("</li>", ",").TrimEnd(',');

    private static string Expected(List<Item> list) => string.Join(",", list.Select(x => $"{x.Id}:{x.Version}"));

    // Live renders by item, and how many times each render was cleaned up.
    private sealed class Tracking
    {
        public readonly Dictionary<Item, int> Live = new(ReferenceEqualityComparer.Instance);
        public int Built;
        public int Cleaned;
    }

    private static Node Row(Item x, Tracking t)
    {
        t.Built++;
        // A key that stays with a different item is rendered again, so the same Item is never live twice.
        Assert.True(t.Live.TryAdd(x, 1), $"{x} rendered while already live");
        OnCleanup(() =>
        {
            t.Cleaned++;
            Assert.True(t.Live.Remove(x), $"{x} cleaned up twice or never rendered");
        });
        return Li($"{x.Id}:{x.Version}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Random_changes_keep_the_dom_in_list_order_and_clean_up_each_item_once(int seed)
    {
        var random = new Random(seed);
        var t = new Tracking();
        var list = new List<Item>();
        var nextId = 1;
        var items = new Signal<IReadOnlyList<Item>>(list.ToArray());
        App.Mount(new Host(() => Ul(Each(items, x => x.Id, x => Row(x, t)))), "#app");

        for (var step = 0; step < 1500; step++)
        {
            switch (random.Next(10))
            {
                case 0 or 1:
                    for (var n = random.Next(1, 6); n > 0 && list.Count < 60; n--)
                    {
                        list.Insert(random.Next(list.Count + 1), new Item(nextId++, 0));
                    }

                    break;
                case 2 or 3:
                    for (var n = random.Next(1, 4); n > 0 && list.Count > 0; n--)
                    {
                        list.RemoveAt(random.Next(list.Count));
                    }

                    break;
                case 4:
                    if (list.Count > 1)
                    {
                        var from = random.Next(list.Count);
                        var x = list[from];
                        list.RemoveAt(from);
                        list.Insert(random.Next(list.Count + 1), x);
                    }

                    break;
                case 5:
                    if (list.Count > 1)
                    {
                        var a = random.Next(list.Count);
                        var b = random.Next(list.Count);
                        (list[a], list[b]) = (list[b], list[a]);
                    }

                    break;
                case 6:
                    list.Reverse();
                    break;
                case 7:
                    for (var i = list.Count - 1; i > 0; i--)
                    {
                        var j = random.Next(i + 1);
                        (list[i], list[j]) = (list[j], list[i]);
                    }

                    break;
                case 8:
                    // Same key, new item: rendered again in place.
                    for (var n = random.Next(1, 4); n > 0 && list.Count > 0; n--)
                    {
                        var i = random.Next(list.Count);
                        list[i] = list[i] with { Version = list[i].Version + 1 };
                    }

                    break;
                default:
                    if (random.Next(4) == 0)
                    {
                        list.Clear();
                    }
                    else
                    {
                        // Replace the whole list with new keys, keeping a few old ones.
                        var kept = list.Where(_ => random.Next(5) == 0).ToList();
                        list.Clear();
                        list.AddRange(kept);
                        for (var n = random.Next(0, 20); n > 0; n--)
                        {
                            list.Insert(random.Next(list.Count + 1), new Item(nextId++, 0));
                        }
                    }

                    break;
            }

            items.Value = list.ToArray();
            Assert.Equal(Expected(list), Text(Dom.Html));
            Assert.Equal(list.Count, t.Live.Count);
        }

        App.Unmount();
        Assert.Empty(t.Live);
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void Slots_released_by_removed_items_are_reused_by_new_ones()
    {
        // Thousands of items come and go while at most a few are live: the list must not keep growing.
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<Item>>(Array.Empty<Item>());
        App.Mount(new Host(() => Ul(Each(items, x => x.Id, x => Row(x, t)))), "#app");

        var list = new List<Item>();
        for (var id = 1; id <= 5000; id++)
        {
            list.Add(new Item(id, 0));
            if (list.Count > 3)
            {
                list.RemoveAt(id % 3);
            }

            items.Value = list.ToArray();
            Assert.Equal(Expected(list), Text(Dom.Html));
        }

        Assert.Equal(3, t.Live.Count);
        Assert.Equal(t.Built - 3, t.Cleaned);
    }

    [Fact]
    public void A_duplicate_key_leaves_the_list_as_it_was_and_later_changes_still_render()
    {
        var t = new Tracking();
        var a = new Item(1, 0);
        var b = new Item(2, 0);
        var c = new Item(3, 0);
        var items = new Signal<IReadOnlyList<Item>>(new[] { a, b, c });
        App.Mount(new Host(() => Ul(Each(items, x => x.Id, x => Row(x, t)))), "#app");

        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { c, new Item(9, 0), c });
        Assert.Equal("1:0,2:0,3:0", Text(Dom.Html));

        items.Value = new[] { c, new Item(4, 0), a };
        Assert.Equal("3:0,4:0,1:0", Text(Dom.Html));
        Assert.Equal(3, t.Live.Count);
    }

    [Fact]
    public void Clearing_and_refilling_starts_from_empty_slots()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<Item>>(Enumerable.Range(1, 50).Select(i => new Item(i, 0)).ToArray());
        App.Mount(new Host(() => Ul(Each(items, x => x.Id, x => Row(x, t)))), "#app");

        for (var round = 0; round < 5; round++)
        {
            items.Value = Array.Empty<Item>();
            Assert.Equal(string.Empty, Text(Dom.Html));
            Assert.Empty(t.Live);

            var next = Enumerable.Range(1, 10 + round * 20).Select(i => new Item(i, round)).ToArray();
            items.Value = next;
            Assert.Equal(Expected(next.ToList()), Text(Dom.Html));
        }

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }
    // A row whose render throws: the change stops part way, after the rows that left were already cleaned up.
    private static Node RowOrThrow(Item x, Tracking t) =>
        // Invariant: some cultures (sv-SE) write a negative number with another minus sign.
        x.Id < 0 ? throw new InvalidOperationException(FormattableString.Invariant($"row {x.Id}")) : Row(x, t);

    [Fact]
    public void A_row_that_throws_while_others_leave_lets_the_error_boundary_show_its_fallback()
    {
        var t = new Tracking();
        var a = new Item(1, 0);
        var items = new Signal<IReadOnlyList<Item>>(new[] { a });
        App.Mount(new Host(() => Div(ErrorBoundary(
            () => Ul(Each(items, x => x.Id, x => RowOrThrow(x, t))),
            e => P("Error: " + e.Message)))), "#app");
        Assert.Equal("<div><ul><li>1:0</li><!----></ul><!----></div>", Dom.Html);

        // Row 1 leaves (its slot is released), then the new row's render throws. The boundary disposes the list,
        // which must skip the released slot and let the boundary build its fallback.
        items.Value = new[] { new Item(-1, 0) };

        Assert.Equal("<div><p>Error: row -1</p><!----></div>", Dom.Html);
        Assert.Equal(1, t.Built);
        Assert.Equal(1, t.Cleaned);
    }

    [Fact]
    public void After_a_change_that_failed_part_way_the_next_change_renders_and_releases_each_slot_once()
    {
        var t = new Tracking();
        var a = new Item(1, 0);
        var items = new Signal<IReadOnlyList<Item>>(new[] { a });
        App.Mount(new Host(() => Ul(Each(items, x => x.Id, x => RowOrThrow(x, t)))), "#app");

        // Row 1 leaves and its slot is released, then the new row's render throws; nothing catches it here.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { new Item(-1, 0) });
        Assert.Equal(1, t.Cleaned);

        // The next change still lists row 1, which is gone: its slot must not be released a second time, or two of
        // the new rows below would share it.
        var b = new Item(2, 0);
        var c = new Item(3, 0);
        items.Value = new[] { b };
        items.Value = new[] { b, c };
        Assert.Equal("2:0,3:0", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    // Keyed by the item itself; rows 9 and below 0 throw while rendering, after registering a cleanup, so a row that
    // threw must be cleaned up too. Built and Cleaned then match after unmount when nothing was left behind.
    private static Node IntRow(int x, Tracking t)
    {
        t.Built++;
        OnCleanup(() => t.Cleaned++);
        return x == 9 || x < 0 ? throw new InvalidOperationException("row " + x) : Li(x.ToString());
    }

    [Fact]
    public void After_a_new_row_threw_the_list_still_renders_every_row_of_later_changes()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Host(() => Ul(Each(items, x => x, x => IntRow(x, t)))), "#app");

        // 2 leaves, then 9 is new and throws: the list must hold 1 and 3, as the page does.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { 1, 3, 9 });
        Assert.Equal("1,3", Text(Dom.Html));

        items.Value = new[] { 1, 2, 3, 4 };
        Assert.Equal("1,2,3,4", Text(Dom.Html));
        items.Value = new[] { 1, 3, 4 };
        Assert.Equal("1,3,4", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void After_a_new_row_threw_a_change_with_no_survivors_renders()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Host(() => Ul(Each(items, x => x, x => IntRow(x, t)))), "#app");

        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { 1, 3, -1 });

        // Nothing of the middle survives: the range removed must start at a row that is on the page.
        items.Value = new[] { 1, 7 };
        Assert.Equal("1,7", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void After_a_new_row_threw_a_row_built_before_it_stays_and_can_be_listed_again()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2, 3 });
        App.Mount(new Host(() => Ul(Each(items, x => x, x => IntRow(x, t)))), "#app");

        // 8 is built, then -1 throws: only -1 is left out.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { 1, 3, 8, -1 });
        Assert.Equal("1,3,8", Text(Dom.Html));

        items.Value = new[] { 1, 8 };
        Assert.Equal("1,8", Text(Dom.Html));
        items.Value = new[] { 1 };
        Assert.Equal("1", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void A_row_rendered_again_for_a_new_item_that_throws_leaves_the_list_usable()
    {
        var t = new Tracking();
        var a = new Item(1, 0);
        var b = new Item(2, 0);
        var items = new Signal<IReadOnlyList<Item>>(new[] { a, b });
        // A negative version stands in for an item whose content can't be rendered.
        Node Render(Item x) => x.Version < 0 ? throw new InvalidOperationException("item " + x) : Row(x, t);
        App.Mount(new Host(() => Ul(Each(items, x => x.Id, Render))), "#app");

        // Key 2 stays with a new item, so its row is rendered again in place, and that render throws: the old row
        // is already gone, so the list must drop key 2 rather than keep a slot that holds nothing.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { a, new Item(2, -1) });
        Assert.Equal("1:0", Text(Dom.Html));

        var c = new Item(3, 0);
        items.Value = new[] { a, b, c };
        Assert.Equal("1:0,2:0,3:0", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Theory]
    [InlineData(false)] // a new row's render unmounts the app, then throws
    [InlineData(true)]  // a row rendered again in place for a new item does
    public void A_render_that_unmounts_the_app_and_throws_keeps_its_own_error(bool inPlace)
    {
        var t = new Tracking();
        var a = new Item(1, 0);
        var items = new Signal<IReadOnlyList<Item>>(new[] { a });
        // A negative version: unmount (which disposes the list), then throw.
        Node Render(Item x)
        {
            if (x.Version < 0)
            {
                App.Unmount();
                throw new InvalidOperationException("unmounted, then threw");
            }

            return Row(x, t);
        }

        App.Mount(new Host(() => Ul(Each(items, x => x.Id, Render))), "#app");

        var next = inPlace ? new[] { new Item(1, -1) } : new[] { a, new Item(2, -1) };
        var error = Assert.Throws<InvalidOperationException>(() => items.Value = next);
        Assert.Equal("unmounted, then threw", error.Message);
        Assert.Equal(t.Built, t.Cleaned);
    }

    // The sequences from the review of the slots change: each starts a change whose row throws, with nothing catching
    // it, then keeps using the list. The list must stay as the page shows it: no row left on the page without an
    // entry, no entry without its row, and every row rendered cleaned up once.

    [Theory]
    [InlineData(false)] // the item then gets a value that renders
    [InlineData(true)]  // the item is removed instead
    public void A_failed_re_render_never_lets_a_later_change_remove_another_node(bool removeInstead)
    {
        var t = new Tracking();
        var shown = new Signal<bool>(false);
        var items = new Signal<IReadOnlyList<Item>>(new[] { new Item(1, 0) });
        // A negative version stands in for an item whose content can't be rendered.
        Node Render(Item x) => x.Version < 0 ? throw new InvalidOperationException("item " + x) : Row(x, t);
        App.Mount(new Host(() => Div(Ul(Each(items, x => x.Id, Render)), new Show(() => shown.Value, () => P("p")))), "#app");

        // Key 1 is rendered again for a new item and that render throws: the old row is gone from the page. Then the
        // Show adds a node, which may take the id the old row's node had.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { new Item(1, -1) });
        shown.Value = true;
        Assert.Contains("<p>p</p>", Dom.Html);

        items.Value = removeInstead ? Array.Empty<Item>() : new[] { new Item(1, 1) };
        Assert.Contains("<p>p</p>", Dom.Html);
        Assert.Equal(removeInstead ? "" : "1:1", Text(System.Text.RegularExpressions.Regex.Match(Dom.Html, "<ul>.*?</ul>").Value));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void A_list_whose_only_new_row_threw_takes_that_key_again()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1 });
        App.Mount(new Host(() => Ul(Each(items, x => x, x => IntRow(x, t)))), "#app");

        // [1] -> [bad] -> [1]
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { -1 });
        Assert.Equal("", Text(Dom.Html));
        items.Value = new[] { 1 };
        Assert.Equal("1", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void A_row_that_left_before_a_throw_does_not_come_back_or_stay_behind()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<int>>(new[] { 1, 2 });
        App.Mount(new Host(() => Ul(Each(items, x => x, x => IntRow(x, t)))), "#app");

        // [1,2] -> [3,bad,2] -> [1,2] -> [2] -> [2,4]: 1 leaves, 3 is built and stays, then bad throws.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { 3, -1, 2 });
        Assert.Equal("3,2", Text(Dom.Html));
        items.Value = new[] { 1, 2 };
        Assert.Equal("1,2", Text(Dom.Html));
        items.Value = new[] { 2 };
        Assert.Equal("2", Text(Dom.Html));
        items.Value = new[] { 2, 4 };
        Assert.Equal("2,4", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }

    [Fact]
    public void After_a_throw_a_new_row_is_kept_and_a_row_that_left_is_built_again()
    {
        var t = new Tracking();
        var items = new Signal<IReadOnlyList<int>>(new[] { 2, 1 });
        App.Mount(new Host(() => Ul(Each(items, x => x, x => IntRow(x, t)))), "#app");

        // [2,1] -> [2,bad] -> [3,2,1]: 1 leaves, then bad throws.
        Assert.Throws<InvalidOperationException>(() => items.Value = new[] { 2, -1 });
        Assert.Equal("2", Text(Dom.Html));
        items.Value = new[] { 3, 2, 1 };
        Assert.Equal("3,2,1", Text(Dom.Html));

        App.Unmount();
        Assert.Equal(t.Built, t.Cleaned);
    }
}
