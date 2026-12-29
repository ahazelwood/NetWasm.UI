using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using NetWasm.UI;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasmBench;

/// <summary>
/// The "scaling" cases, shared by WasmBench (Wasmtime, no DOM) and ScalingBench (a browser, real DOM): work that apps do
/// and the table benchmark doesn't time, each at sizes ten apart, so a cost that grows faster than the count shows.
/// </summary>
public static class ScalingCases
{
    private static readonly Signal<Func<Node>?> Shown = new(null);
    private static Action<string> print = Console.WriteLine;
    private static Func<long> batchBytes = static () => 0;
    private static string filter = string.Empty;
    private static int runs;

    /// <summary>The element the cases show their views in.</summary>
    public static Node View() => Div(Id("case"), When(() => Shown.Value is not null, () => Div(Shown.Peek()!())));

    /// <summary>
    /// Runs the cases whose name contains <paramref name="only"/>. A line is the size, the case, the median and the
    /// fastest time in microseconds, the bytes allocated, the collections and the bytes of render batch, and WRONG when
    /// the case didn't leave what it should.
    /// </summary>
    public static void Run(string only, int count, int[] sizes, int[] menuSizes, Action<string> write, Func<long>? batch = null)
    {
        filter = only;
        runs = count;
        print = write;
        batchBytes = batch ?? (static () => 0);
        foreach (var n in sizes)
        {
            Subscribers(n);
            Channel(n);
            List(n);
            Memory(n);
        }

        foreach (var n in menuSizes)
        {
            Menus(n);
            MenuItems(n);
        }
    }

    /// <summary>Shows a command menu of n items for the cases timed from the page's own events; 0 takes it away.</summary>
    public static void ShowMenu(int n) => Do(() => Shown.Value = n == 0 ? null : MenuView(new Signal<string>(""), n));

    // One signal that n effects read.
    private static void Subscribers(int n)
    {
        var source = new Signal<int>(0);
        var ran = 0;
        Scope? scope = null;
        Measure("subscribers: one write", n, () =>
        {
            scope?.Dispose();
            scope = new Scope(null);
            scope.Run(() =>
            {
                for (var i = 0; i < n; i++)
                {
                    _ = new Effect(() =>
                    {
                        _ = source.Value;
                        ran++;
                    });
                }
            });
            ran = 0;
        }, () => source.Value++, () => ran == n);
        scope?.Dispose();
    }

    // n components that each subscribe to one channel, as rows that listen for messages do.
    private static void Channel(int n)
    {
        var channel = new EventChannel<int>();
        var got = 0;
        Scope? scope = null;
        void Subscribe()
        {
            scope = new Scope(null);
            for (var i = 0; i < n; i++)
            {
                new Scope(scope).Run(() => { _ = channel.Subscribe(m => got += m); });
            }
        }

        void Leave()
        {
            scope?.Dispose();
            scope = null;
            got = 0;
        }

        Measure("channel: subscribe", n, Leave, Subscribe, () => channel.HasSubscribers);
        Measure("channel: publish", n, () =>
        {
            Leave();
            Subscribe();
        }, () => channel.Publish(1), () => got == n);
        Measure("channel: unsubscribe", n, () =>
        {
            Leave();
            Subscribe();
        }, () => scope!.Dispose(), () => !channel.HasSubscribers);
        Leave();
    }

    /// <summary>What the list of the last "list" case holds: the texts its rows must show.</summary>
    public static Func<IEnumerable<string>> ListTitles { get; private set; } = static () => [];

    // Changes of many rows of a keyed list in one update.
    private static void List(int n)
    {
        var rows = new SignalList<ModelItem>();
        ListTitles = () => rows.Peek().Select(r => r.Title);
        Func<Node> view = () => Ul(Each(rows, r => r.Id, r => Li(Text(r.Title))));
        static ModelItem[] Items(int from, int count)
        {
            var items = new ModelItem[count];
            for (var i = 0; i < count; i++)
            {
                items[i] = new ModelItem(from + i, "row " + Number(from + i));
            }

            return items;
        }

        void Fill()
        {
            Do(() => Shown.Value = null);
            rows.ReplaceAll(Items(0, n));
            Do(() => Shown.Value = view);
        }

        Measure("list: sort", n, () =>
        {
            Fill();
            Do(() => rows.Sort((a, b) => Mix(a.Id).CompareTo(Mix(b.Id))));
        }, () => Do(() => rows.Sort((a, b) => a.Id.CompareTo(b.Id))), () => rows.Peek(1).Id == 1);
        Measure("list: reverse", n, Fill, () => Do(() => rows.Sort((a, b) => b.Id.CompareTo(a.Id))), () => rows.Peek(0).Id == n - 1);
        Measure("list: shuffle", n, Fill, () => Do(() => rows.Sort((a, b) => Mix(a.Id).CompareTo(Mix(b.Id)))), () => rows.Peek().Count == n);
        Measure("list: filter to 1 in 10", n, Fill, () => Do(() => rows.ReplaceAll(OneIn(10, Items(0, n)))), () => rows.Peek().Count == n / 10);
        Measure("list: end the filter", n, () =>
        {
            Fill();
            Do(() => rows.ReplaceAll(OneIn(10, Items(0, n))));
        }, () => Do(() => rows.ReplaceAll(Items(0, n))), () => rows.Peek().Count == n);
        foreach (var every in new[] { 2, 10 })
        {
            Measure("list: remove 1 in " + Number(every), n, Fill, () => Do(() => rows.RemoveAll(r => r.Id % every == 0)), () => rows.Peek().Count == n - n / every);
        }

        foreach (var count in new[] { 10, n / 10 })
        {
            Measure("list: insert " + Number(count) + " in front", n, Fill, () => Do(() =>
            {
                foreach (var item in Items(n, count))
                {
                    rows.Insert(0, item);
                }
            }), () => rows.Peek().Count == n + count);
        }

        Do(() => Shown.Value = null);
    }

    private static List<ModelItem> OneIn(int every, ModelItem[] items)
    {
        var kept = new List<ModelItem>();
        foreach (var item in items)
        {
            if (item.Id % every == 0)
            {
                kept.Add(item);
            }
        }

        return kept;
    }

    // A fixed shuffle: each id goes to one place, far from its neighbours.
    private static uint Mix(int id) => (uint)id * 2654435761u;

    // What is still held after the rows were shown and taken away over and over: it must not grow with the rounds.
    private static void Memory(int n)
    {
        const string name = "memory: after 20 rounds of create and clear";
        if (name.IndexOf(filter, StringComparison.Ordinal) < 0)
        {
            return;
        }

        var rows = new SignalList<ModelItem>();
        Do(() => Shown.Value = () => Ul(Each(rows, r => r.Id, r => Li(Text(r.Title)))));
        void Rounds(int count)
        {
            for (var round = 0; round < count; round++)
            {
                Do(() =>
                {
                    for (var i = 0; i < n; i++)
                    {
                        rows.Add(new ModelItem(i, "row"));
                    }
                });
                Do(rows.Clear);
            }
        }

        // The first rounds size the buffers and pools that the app keeps.
        Rounds(5);
        var before = GC.GetTotalMemory(forceFullCollection: true);
        Rounds(20);
        var after = GC.GetTotalMemory(forceFullCollection: true);
        Do(() => Shown.Value = null);
        print(string.Join("\t", new[] { Number(n), name, Number(before) + " bytes held", Number(after) + " bytes held" }));
    }

    private static Func<Node> MenuView(Signal<string> search, int n) => () => Div(new Command
    {
        Search = search,
        Label = "Commands",
        ChildContent = new Slot(() => new Content[]
        {
            new CommandInput(),
            new CommandList
            {
                ChildContent = new Slot(() =>
                {
                    var items = new Content[n];
                    for (var i = 0; i < n; i++)
                    {
                        items[i] = new CommandItem { Value = (i % 7 == 0 ? "open file " : "close tab ") + Number(i) };
                    }

                    return items;
                }),
            },
        }),
    });

    // A command menu of n items: shown, filtered as someone types, and taken away.
    private static void Menus(int n)
    {
        var search = new Signal<string>("");
        var view = MenuView(search, n);
        void Hide()
        {
            Do(() => Shown.Value = null);
            search.Value = "";
        }

        void Open()
        {
            Hide();
            Do(() => Shown.Value = view);
        }

        Measure("menu: open", n, Hide, () => Do(() => Shown.Value = view), () => Shown.Peek() is not null);
        Measure("menu: type a word that 1 in 7 match", n, Open, () => Do(() => search.Value = "open"), () => search.Peek() == "open");
        Measure("menu: close", n, Open, () => Do(() => Shown.Value = null), () => Shown.Peek() is null);
        Hide();

        // The items of a dropdown menu and the options of a select go another way than a command's.
        foreach (var (kind, other) in new (string, Func<Node>)[] { ("dropdown", () => Dropdown(n)), ("select", () => Options(n)) })
        {
            Measure("menu: close a " + kind, n, () =>
            {
                Do(() => Shown.Value = null);
                Do(() => Shown.Value = other);
            }, () => Do(() => Shown.Value = null), () => Shown.Peek() is null);
            Do(() => Shown.Value = null);
        }
    }

    // The items of an open menu, all replaced by others: these go first to last, where closing takes them last first.
    private static void MenuItems(int n)
    {
        var from = new Signal<int>(0);
        IReadOnlyList<int> Ids()
        {
            var ids = new int[n];
            for (var i = 0; i < n; i++)
            {
                ids[i] = from.Value + i;
            }

            return ids;
        }

        Func<Node> view = () => Div(new Command
        {
            Label = "Commands",
            ChildContent = new Slot(() => new Content[]
            {
                new CommandInput(),
                new CommandList { ChildContent = new Slot(() => Each(() => Ids(), id => id, id => new CommandItem { Value = "item " + Number(id) }.Render())) },
            }),
        });
        Measure("menu: replace the items", n, () =>
        {
            Do(() => Shown.Value = null);
            from.Value = 0;
            Do(() => Shown.Value = view);
        }, () => Do(() => from.Value = n), () => from.Peek() == n);
        Do(() => Shown.Value = null);
    }

    private static Node Dropdown(int n) => Div(new Menu
    {
        ChildContent = new Slot(() => new Content[]
        {
            new MenuTrigger(),
            new MenuContent { ChildContent = new Slot(() => Of(n, i => new MenuItem { TextValue = Number(i) })) },
        }),
    });

    private static Node Options(int n) => Div(new Select
    {
        ChildContent = new Slot(() => new Content[]
        {
            new SelectTrigger(),
            new SelectContent { ChildContent = new Slot(() => Of(n, i => new SelectItem { Value = Number(i) })) },
        }),
    });

    private static Content[] Of(int n, Func<int, Component> item)
    {
        var items = new Content[n];
        for (var i = 0; i < n; i++)
        {
            items[i] = item(i);
        }

        return items;
    }

    // One user action: its effects run and its render batch is flushed before the next one.
    private static void Do(Action action) => Scheduler.Batch(action);

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Measure(string name, int n, Action prepare, Action measured, Func<bool> right)
    {
        if (name.IndexOf(filter, StringComparison.Ordinal) < 0)
        {
            return;
        }

        // A slow case stops early: after three runs, or two seconds of them.
        var times = new List<long>();
        long allocated = 0, batch = 0, total = 0;
        var collections = 0;
        var wrong = false;
        for (var i = 0; i < runs && (i < 3 || total < 2 * Stopwatch.Frequency); i++)
        {
            prepare();
            GC.Collect();
            var bytesBefore = GC.GetTotalAllocatedBytes();
            var collectionsBefore = GC.CollectionCount(0);
            var batchBefore = batchBytes();
            var start = Stopwatch.GetTimestamp();
            measured();
            var elapsed = Stopwatch.GetTimestamp() - start;
            allocated = GC.GetTotalAllocatedBytes() - bytesBefore;
            collections = GC.CollectionCount(0) - collectionsBefore;
            batch = batchBytes() - batchBefore;
            times.Add(elapsed);
            total += elapsed;
            wrong |= !right();
        }

        times.Sort();
        print(string.Join("\t", new[]
        {
            Number(n), name, Microseconds(times[times.Count / 2]), Microseconds(times[0]),
            Number(allocated), Number(collections), Number(batch) + (wrong ? "\tWRONG" : ""),
        }));
    }

    private static string Microseconds(long ticks) => Number(ticks * 1_000_000 / Stopwatch.Frequency);
}
