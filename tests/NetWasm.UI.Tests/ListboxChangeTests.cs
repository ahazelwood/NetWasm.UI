using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>What follows the options of a Select, Combobox or MultiCombobox when they come and go, alone or by the thousand.</summary>
public class ListboxChangeTests
{
    private static ListboxItem Option(string value) => new(value, "Text of " + value, false);

    private static Select SelectOver(SignalList<string> shown, Signal<string?>? value = null) => new()
    {
        Value = value,
        DefaultOpen = true,
        ChildContent = new Slot(() => new Content[]
        {
            new SelectTrigger { ChildContent = new Slot(() => new SelectValue { Placeholder = "None" }) },
            new SelectContent { ChildContent = new Slot(() => Each(() => shown, s => s, s => new SelectItem { Value = s, TextValue = "The " + s }.Render())) },
        }),
    };

    [Fact]
    public void Closing_a_select_with_many_options_does_not_tell_those_left_about_each_one_that_goes()
    {
        // Each telling copied the list of who follows the options: 1,000 options, two followers each, took megabytes.
        var lowest = long.MaxValue;
        for (var run = 0; run < 3; run++)
        {
            var open = new Signal<bool>(true);
            using var r = TestRenderer.Render(new Select
            {
                ChildContent = new Slot(() => new Show(() => open.Value, () => Div(
                    Enumerable.Range(0, 1_000).Select(i => (Content)new SelectItem { Value = "v" + i }).ToArray()))),
            });
            Assert.Equal(1_000, r.FindAll("[role=option]").Count);

            var before = GC.GetAllocatedBytesForCurrentThread();
            open.Value = false;
            lowest = Math.Min(lowest, GC.GetAllocatedBytesForCurrentThread() - before);

            Assert.Empty(r.FindAll("[role=option]"));
        }

        Assert.InRange(lowest, 0, 1_000_000);
    }

    [Fact]
    public void Options_that_leave_and_come_back_one_by_one_and_together_are_followed()
    {
        var value = new Signal<string?>("cherry");
        var shown = new SignalList<string>(["apple", "banana", "cherry", "date"]);
        using var r = TestRenderer.Render(SelectOver(shown, value));
        string Trigger() => r.Find("[role=combobox]").Text;
        string[] Highlighted() => r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();
        string[] Tabbable() => r.FindAll("[role=option][tabindex='0']").Select(o => o.Text).ToArray();
        void Shows(string trigger, params string[] active)
        {
            Assert.Equal(trigger, Trigger());
            Assert.Equal(active, Highlighted());
            Assert.Equal(active, Tabbable());
        }

        Shows("The cherry", "The cherry");

        shown.Remove("apple");
        Shows("The cherry", "The cherry");

        shown.Remove("cherry");   // the selected one: the first one left is where the keys start
        var gone = Trigger();
        Shows(gone, "The banana");
        Assert.DoesNotContain("The cherry", gone);

        Scheduler.Batch(() =>
        {
            shown.Remove("banana");
            shown.Remove("date");
            shown.Add("elder");
            shown.Add("cherry");
        });
        Shows("The cherry", "The cherry");

        shown.Clear();
        Shows(gone);

        shown.Add("fig");
        Shows(gone, "The fig");
    }

    [Fact]
    public void Many_changes_in_one_update_run_a_follower_once_with_the_last_state()
    {
        var list = new Listbox();
        var items = Enumerable.Range(0, 100).Select(i => Option("v" + i)).ToArray();
        var seen = new List<int>();
        _ = new Effect(() => seen.Add(list.TrackedCount()));

        Scheduler.Batch(() =>
        {
            foreach (var item in items)
            {
                list.Register(item);
            }
        });
        Assert.Equal([0, 100], seen);

        Scheduler.Batch(() =>
        {
            foreach (var item in items)
            {
                list.Unregister(item);
            }
        });
        Assert.Equal([0, 100, 0], seen);

        list.Register(items[0]);   // each on its own
        list.Register(items[1]);
        list.Unregister(items[0]);
        Assert.Equal([0, 100, 0, 1, 2, 1], seen);
    }

    [Fact]
    public void A_follower_that_reads_between_two_changes_of_an_update_sees_both()
    {
        var list = new Listbox();
        var (a, b) = (Option("a"), Option("b"));
        var found = new Computed<string?>(() => list.Find("a")?.Value);
        var count = new Computed<int>(() => list.TrackedCount());
        var shown = "";
        _ = new Effect(() => shown = found.Value + count.Value);

        Scheduler.Batch(() =>
        {
            list.Register(a);
            Assert.Equal("a", found.Value);
            Assert.Equal(1, count.Value);
            list.Register(b);
            Assert.Equal(2, count.Value);
            list.Unregister(a);
            Assert.Null(found.Value);
            Assert.Equal(1, count.Value);
        });

        Assert.Equal("1", shown);
    }

    [Fact]
    public void A_follower_that_changes_the_options_as_it_runs_ends_with_the_last_state()
    {
        var list = new Listbox();
        var seen = new List<int>();
        _ = new Effect(() =>
        {
            var count = list.TrackedCount();
            seen.Add(count);
            if (count is > 0 and < 4)
            {
                list.Register(Option("v" + count));
            }
        });

        list.Register(Option("v0"));

        Assert.Equal(4, list.Count);
        Assert.Equal(4, seen[^1]);
    }

    [Fact]
    public void A_follower_that_threw_or_stopped_reading_does_not_keep_the_others_from_the_next_change()
    {
        var list = new Listbox();
        var reads = new Signal<bool>(true);
        var fails = false;
        var some = -1;
        var all = -1;
        _ = new Effect(() => some = reads.Value ? list.TrackedCount() : -1);
        _ = new Effect(() =>
        {
            all = list.TrackedCount();
            if (fails)
            {
                throw new InvalidOperationException("expected");
            }
        });

        reads.Value = false;
        list.Register(Option("a"));
        Assert.Equal((-1, 1), (some, all));

        fails = true;
        Assert.Throws<InvalidOperationException>(() => list.Register(Option("b")));
        fails = false;
        list.Register(Option("c"));
        Assert.Equal((-1, 3), (some, all));

        reads.Value = true;
        list.Register(Option("d"));
        Assert.Equal((4, 4), (some, all));
    }

    [Fact]
    public void Randomized_changes_leave_every_follower_with_what_the_list_has()
    {
        var random = new Random(20261229);
        var list = new Listbox();
        var here = new List<ListboxItem>();
        var selected = new Signal<string?>("v0");
        var reads = new Signal<bool>(true);
        var (count, active, found, sometimes) = (0, (string?)null, (string?)null, 0);
        var first = new Computed<string?>(() => list.Active(selected.Value)?.Value);
        _ = new Effect(() => count = list.TrackedCount());
        _ = new Effect(() => active = first.Value);
        _ = new Effect(() => found = list.Find(selected.Value)?.Value);
        _ = new Effect(() => sometimes = reads.Value ? list.TrackedCount() : -1);

        for (var round = 0; round < 500; round++)
        {
            Scheduler.Batch(() =>
            {
                for (var c = random.Next(1, 6); c > 0; c--)
                {
                    switch (random.Next(6))
                    {
                        case 0 or 1:
                            var item = Option("v" + random.Next(12));
                            here.Add(item);
                            list.Register(item);
                            break;
                        case 2 or 3 when here.Count > 0:
                            var gone = here[random.Next(here.Count)];
                            here.Remove(gone);
                            list.Unregister(gone);
                            break;
                        case 4:
                            selected.Value = "v" + random.Next(12);
                            break;
                        case 5:
                            reads.Value = !reads.Peek();
                            _ = random.Next(2) == 0 ? first.Value : null;
                            break;
                    }
                }
            });

            var wanted = here.Find(i => i.Value == selected.Peek());
            Assert.Equal(here.Count, count);
            Assert.Equal(wanted?.Value, found);
            Assert.Equal((wanted ?? here.FirstOrDefault())?.Value, active);
            Assert.Equal(reads.Peek() ? here.Count : -1, sometimes);
        }
    }
}
