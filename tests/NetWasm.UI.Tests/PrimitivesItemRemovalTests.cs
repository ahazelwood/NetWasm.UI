using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Items that leave a menu, listbox or command, one by one or all as it closes: the keys go through those left.</summary>
public class PrimitivesItemRemovalTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void Remove_takes_out_that_item_and_keeps_the_order_of_the_others(int index)
    {
        var items = new List<string> { "a", "b", "c", "d", "e" };

        DomOrder.Remove(items, items[index]);

        Assert.Equal(new[] { "a", "b", "c", "d", "e" }.Where((_, i) => i != index), items);
    }

    [Fact]
    public void Remove_goes_by_the_object_and_leaves_a_list_without_it_alone()
    {
        var items = new List<string> { "a", "b" };

        DomOrder.Remove(items, new string('a', 1));   // equal, but not the item

        Assert.Equal(["a", "b"], items);
        DomOrder.Remove(new List<string>(), "a");
    }

    [Fact]
    public void Keys_in_a_command_go_through_the_items_left_after_some_leave()
    {
        var shown = new SignalList<string>(["Apple", "Banana", "Cherry", "Date", "Elder"]);
        var ran = new List<string>();
        using var r = TestRenderer.Render(new Command
        {
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                new CommandList
                {
                    ChildContent = new Slot(() => new Content[]
                    {
                        new CommandGroup
                        {
                            Heading = "Fruit",
                            ChildContent = new Slot(() => Each(() => shown, s => s, s => new CommandItem { Value = s, OnSelect = ran.Add }.Render())),
                        },
                    }),
                },
            }),
        });
        var input = r.Find("input[role=combobox]");
        string[] Highlighted() => r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();

        Assert.Equal(["Apple"], Highlighted());
        shown.Remove("Banana");   // in the middle
        r.KeyDown(input, "ArrowDown");
        Assert.Equal(["Cherry"], Highlighted());
        shown.Remove("Cherry");   // the highlighted one
        Assert.Equal(["Apple"], Highlighted());
        shown.Remove("Apple");    // the first
        shown.Remove("Elder");    // the last
        Assert.Equal(["Date"], Highlighted());
        r.KeyDown(input, "Enter");
        Assert.Equal(["Date"], ran);

        shown.Clear();
        Assert.Empty(Highlighted());
        r.KeyDown(input, "ArrowDown");
        r.KeyDown(input, "Enter");
        Assert.Equal(["Date"], ran);

        shown.Add("Fig");
        Assert.Equal(["Fig"], Highlighted());
    }

    [Fact]
    public void A_command_with_many_items_closes_and_opens_again_with_the_same_items()
    {
        var open = new Signal<bool>(true);
        var names = Enumerable.Range(0, 500).Select(i => "Item " + i).ToArray();
        using var r = TestRenderer.Render(new Command
        {
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                When(() => open.Value, () => new CommandList
                {
                    ChildContent = new Slot(() => names.Select(n => (Content)new CommandItem { Value = n }).ToArray()),
                }.Render()),
            }),
        });

        open.Value = false;
        Assert.Empty(r.FindAll("[role=option]"));
        open.Value = true;

        Assert.Equal(names, r.FindAll("[role=option]").Select(o => o.Text));
        Assert.Equal(["Item 0"], r.FindAll("[role=option][data-highlighted]").Select(o => o.Text));
    }

    [Fact]
    public void Keys_in_an_open_menu_go_through_the_items_left_after_some_leave()
    {
        var shown = new SignalList<string>(["one", "two", "three", "four"]);
        using var r = TestRenderer.Render(new Menu
        {
            ChildContent = new Slot(() => new Content[]
            {
                new MenuTrigger { Attributes = [Class("trigger")], ChildContent = new Slot(() => Text("Open")) },
                new MenuContent
                {
                    ChildContent = new Slot(() => Each(() => shown, v => v, v => new MenuItem
                    {
                        Attributes = [Class(v)],
                        ChildContent = new Slot(() => Text(v)),
                    }.Render())),
                },
            }),
        });
        r.KeyDown(r.Find(".trigger"), "ArrowDown");
        Assert.Equal("one", r.Focused?.GetAttribute("class"));

        shown.Remove("two");
        r.KeyDown(r.Find(".one"), "ArrowDown");
        Assert.Equal("three", r.Focused?.GetAttribute("class"));

        shown.Remove("four");
        r.KeyDown(r.Find(".three"), "ArrowDown");   // wraps
        Assert.Equal("one", r.Focused?.GetAttribute("class"));

        shown.Remove("one");   // the one with the focus
        Assert.Empty(r.FindAll("[role=menuitem][data-highlighted]"));
        r.KeyDown(r.Find("[role=menu]"), "ArrowDown");
        Assert.Equal("three", r.Focused?.GetAttribute("class"));
    }

    [Fact]
    public void Keys_in_a_select_go_through_the_options_left_after_some_leave()
    {
        var shown = new SignalList<string>(["one", "two", "three", "four"]);
        var changes = new List<string?>();
        using var r = TestRenderer.Render(new Select
        {
            OnValueChange = changes.Add,
            ChildContent = new Slot(() => new Content[]
            {
                new SelectTrigger(),
                new SelectContent { ChildContent = new Slot(() => Each(() => shown, v => v, v => new SelectItem { Value = v }.Render())) },
            }),
        });
        var trigger = r.Find("[role=combobox]");
        string[] Highlighted() => r.FindAll("[role=option][data-highlighted]").Select(o => o.Text).ToArray();
        TestElement Option(string text) => r.FindAll("[role=option]").Single(o => o.Text == text);
        r.KeyDown(trigger, "ArrowDown");   // opens the list, which gets the keys from then on
        Assert.Equal(["one"], Highlighted());

        shown.Remove("two");
        r.KeyDown(Option("one"), "ArrowDown");
        Assert.Equal(["three"], Highlighted());

        shown.Remove("three");   // the highlighted one: the first is next to get the focus
        Assert.Equal(["one"], Highlighted());
        r.KeyDown(Option("one"), "End");
        Assert.Equal(["four"], Highlighted());
        r.KeyDown(Option("four"), "Enter");
        Assert.Equal(["four"], changes);
    }
}
