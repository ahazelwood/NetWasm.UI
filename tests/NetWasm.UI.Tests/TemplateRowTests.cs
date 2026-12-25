using System.Text.RegularExpressions;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Rows of a keyed list rendered through <c>TemplateRuntime.Rows</c>, written as the template compiler emits them.
/// </summary>
public class TemplateRowTests : RendererTest
{
    private sealed class Item
    {
        public Item(int id, string label)
        {
            Id = id;
            Label = new Signal<string>(label);
        }

        public int Id { get; }

        public Signal<string> Label { get; }
    }

    // Shows the label its item had when it was created, as a component with plain properties does.
    private sealed class Tag : Component
    {
        private readonly Item item;
        private readonly List<string> log;

        public Tag(Item item, List<string> log)
        {
            this.item = item;
            this.log = log;
        }

        protected override Node Build()
        {
            var label = item.Label.Peek();
            log.Add("built " + label);
            OnCleanup(() => log.Add("gone " + label));
            return Span(label);
        }
    }

    private readonly record struct Point(int Id, int X);

    private sealed class Host : Component
    {
        private readonly Func<Node> build;

        public Host(Func<Node> build) => this.build = build;

        protected override Node Build() => build();
    }

    // hole 0: the <li>, hole 1: the id text, hole 2: the <a>, hole 3: the label text.
    private static Template RowTemplate() => new Template("<li><!--$--> <a $><!--$--></a></li>").Listen(2, "click");

    private readonly Signal<IReadOnlyList<Item>> items = new(Array.Empty<Item>());
    private readonly Signal<int> selected = new(0);
    private readonly List<string> clicks = new();

    private void Mount(Template template, Action<TemplateRow, Item>? setup = null)
    {
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id, template, 3,
            setup,
            (row, item) =>
            {
                row.Attr(0, 0, "class", selected.Value == item.Id ? "on" : null);
                row.Text(1, 1, item.Id);
                row.Text(2, 3, item.Label);
            },
            (row, item, slot, e) =>
            {
                switch (slot)
                {
                    case 0: TemplateRuntime.Invoke(() => clicks.Add(item.Label.Value), e); break;
                }
            }))), "#app");
    }

    private FakeDomHost.FakeNode Link(int index) => Dom.QueryAll("a")[index];

    [Theory]
    [InlineData(true)]      // the leaving row's cleanup throws
    [InlineData(false)]     // another effect throws
    public void An_update_whose_error_escapes_shows_the_new_rows(bool cleanup)
    {
        App.OnError = ex => throw ex;
        var (a, b, c) = (new Item(1, "a"), new Item(2, "b"), new Item(3, "c"));
        items.Value = [a, c];
        Mount(RowTemplate(), (_, item) => OnCleanup(() =>
        {
            if (cleanup && item == a)
            {
                throw new InvalidOperationException("escaped");
            }
        }));
        _ = new Effect(() =>
        {
            if (!cleanup && items.Value.Contains(b))
            {
                throw new InvalidOperationException("escaped");
            }
        });

        Assert.Equal("escaped", Record.Exception(() => items.Value = [b, c])?.Message);

        Assert.Equal(["b", "c"], Dom.QueryAll("a").Select(link => Regex.Replace(link.ToHtml(), "<[^>]*>", "")));
    }

    [Fact]
    public void Renders_a_row_per_item_from_the_template()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        Mount(RowTemplate());

        Assert.Equal("<ul><li>1 <a>one</a></li><li>2 <a>two</a></li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void A_row_costs_one_clone_and_its_first_writes_and_no_listener_op()
    {
        Mount(RowTemplate());
        Dom.Log.Clear();

        items.Value = [new Item(1, "one"), new Item(2, "two")];

        Assert.Equal(2, Dom.Log.Count(l => l.Op == "CloneTemplate"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "AddListener");
        // A fresh clone has no class to remove, so the null attribute writes nothing.
        Assert.DoesNotContain(Dom.Log, l => l.Op is "RemoveAttribute" or "SetAttribute");
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "TemplateListener"));
    }

    [Fact]
    public void A_change_reruns_the_row_and_writes_only_what_changed()
    {
        var one = new Item(1, "one");
        items.Value = [one, new Item(2, "two")];
        Mount(RowTemplate());
        Dom.Log.Clear();

        one.Label.Value = "uno";

        Assert.Equal("<ul><li>1 <a>uno</a></li><li>2 <a>two</a></li><!----></ul>", Dom.Html);
        var writes = Dom.Log.Where(l => l.Op is "SetText" or "SetTextInt" or "SetAttribute" or "RemoveAttribute").ToList();
        Assert.Single(writes);
        Assert.Equal("SetText", writes[0].Op);
    }

    [Fact]
    public void An_attribute_is_set_and_removed_as_its_value_changes()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        Mount(RowTemplate());

        selected.Value = 2;
        Assert.Equal("<ul><li>1 <a>one</a></li><li class=\"on\">2 <a>two</a></li><!----></ul>", Dom.Html);

        selected.Value = 1;
        Assert.Equal("<ul><li class=\"on\">1 <a>one</a></li><li>2 <a>two</a></li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void A_template_listener_reaches_the_row_it_fired_in()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        Mount(RowTemplate());

        Dom.RowEvent(Link(1), "click");
        Dom.RowEvent(Link(0), "click");

        Assert.Equal(["two", "one"], clicks);
    }

    [Fact]
    public void The_host_dispatches_a_row_event_to_handler_zero_with_the_row_and_slot_before_the_payload()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        Mount(RowTemplate());
        Fire(Link(1), new DomEvent("click", button: 0, clientX: 3, clientY: 4));

        Assert.Equal(["two"], clicks);
    }

    [Fact]
    public void A_surviving_key_takes_the_new_item_for_its_bindings_and_its_events()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        Mount(RowTemplate());
        var row = Dom.QueryAll("li")[1];
        Dom.Log.Clear();

        // The same keys with new objects, as after a refetch.
        items.Value = [new Item(1, "one"), new Item(2, "zwei")];

        Assert.Equal("<ul><li>1 <a>one</a></li><li>2 <a>zwei</a></li><!----></ul>", Dom.Html);
        Assert.Same(row, Dom.QueryAll("li")[1]);
        Assert.DoesNotContain(Dom.Log, l => l.Op == "CloneTemplate");
        Assert.Single(Dom.Log, l => l.Op == "SetText");

        Dom.RowEvent(Link(1), "click");
        Assert.Equal(["zwei"], clicks);
    }

    [Fact]
    public void A_row_with_setup_content_is_built_again_when_its_key_gets_a_new_item()
    {
        var log = new List<string>();
        var one = new Item(1, "one");
        var three = new Item(3, "three");
        items.Value = [one, new Item(2, "two"), three];
        Mount(RowTemplate(), (row, item) => row.Instance.With(2, new Tag(item, log)));
        var before = Dom.QueryAll("li");
        log.Clear();
        Dom.Log.Clear();

        // The same keys, and a new object for the second one only.
        items.Value = [one, new Item(2, "zwei"), three];

        // The whole row shows the new item: its bindings and the component its setup created.
        Assert.Equal(
            "<ul><li>1 <a>one<span>one</span></a></li><li>2 <a>zwei<span>zwei</span></a></li><li>3 <a>three<span>three</span></a></li><!----></ul>",
            Dom.Html);
        Assert.Equal(["gone two", "built zwei"], log);
        // It is a new row where the old one was; rows whose item is the same object are not touched.
        var after = Dom.QueryAll("li");
        Assert.Same(before[0], after[0]);
        Assert.NotSame(before[1], after[1]);
        Assert.Same(before[2], after[2]);
        Assert.Equal(1, Dom.Log.Count(l => l.Op == "CloneTemplate"));

        Dom.RowEvent(Link(1), "click");
        Assert.Equal(["zwei"], clicks);
    }

    [Fact]
    public void A_row_whose_item_is_the_same_object_keeps_its_setup_content()
    {
        var log = new List<string>();
        var one = new Item(1, "one");
        var two = new Item(2, "two");
        items.Value = [one, two];
        Mount(RowTemplate(), (row, item) => row.Instance.With(2, new Tag(item, log)));
        var before = Dom.QueryAll("li");
        log.Clear();
        Dom.Log.Clear();

        items.Value = [two, one];

        Assert.Empty(log);
        Assert.Equal([before[1], before[0]], Dom.QueryAll("li"));
        Assert.DoesNotContain(Dom.Log, l => l.Op == "CloneTemplate");
    }

    [Fact]
    public void A_value_item_is_compared_by_value()
    {
        var points = new Signal<IReadOnlyList<Point>>([new Point(1, 10), new Point(2, 20)]);
        var template = new Template("<li><!--$--></li>");
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Point>>)points, point => point.Id, template, 1,
            null,
            (row, point) => row.Text(0, 1, point.X)))), "#app");
        Dom.Log.Clear();

        points.Value = [new Point(1, 10), new Point(2, 20)];
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetTextInt");

        points.Value = [new Point(1, 10), new Point(2, 21)];
        Assert.Single(Dom.Log, l => l.Op == "SetTextInt");
        Assert.Equal("<ul><li>10</li><li>21</li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void A_string_item_is_compared_by_value()
    {
        var setups = new List<string>();
        var names = new Signal<IReadOnlyList<string>>(["ann", "bo"]);
        var template = new Template("<li><!--$--><a $></a></li>");
        // The key is the first letter, so a key can get an equal string or another one.
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<string>>)names, name => name[0], template, 1,
            (row, name) =>
            {
                setups.Add(name);
                row.Instance.With(2, Attr("href", "/" + name));
            },
            (row, name) => row.Text(0, 1, name)))), "#app");
        var before = Dom.QueryAll("li");
        setups.Clear();
        Dom.Log.Clear();

        // Equal strings that are other objects: the rows, and what their setup made, stay.
        names.Value = [new string("ann".AsSpan()), string.Concat("b", "o")];
        Assert.Empty(setups);
        Assert.Equal(before, Dom.QueryAll("li"));
        Assert.DoesNotContain(Dom.Log, l => l.Op is "CloneTemplate" or "SetText");

        // Another string for a key that stays: that row is built again for it.
        names.Value = ["amy", "bo"];
        Assert.Equal(["amy"], setups);
        Assert.Equal("<ul><li>amy<a href=\"/amy\"></a></li><li>bo<a href=\"/bo\"></a></li><!----></ul>", Dom.Html);
        Assert.Same(before[1], Dom.QueryAll("li")[1]);
    }

    [Fact]
    public void A_removed_row_releases_its_nodes_and_takes_no_more_events()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        Mount(RowTemplate());
        var listener = Link(1).RowListeners.Single();
        Dom.Log.Clear();

        items.Value = [items.Value[0]];

        // The row's four node ids go with one op.
        Assert.Equal("4", Assert.Single(Dom.Log, l => l.Op == "ReleaseBlock").Detail.Split(' ')[1]);
        Assert.DoesNotContain(Dom.Log, l => l.Op == "Release");
        Renderer.DispatchRow(listener.First, listener.Slot, new DomEvent("click"));
        Assert.Empty(clicks);
    }

    [Fact]
    public void A_cleared_list_releases_the_ids_of_all_its_rows_with_one_op()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two"), new Item(3, "three")];
        Mount(RowTemplate());
        Dom.Log.Clear();

        items.Value = [];

        // The rows got their id blocks one after the other, so the three blocks of four ids are one run.
        Assert.Equal("12", Assert.Single(Dom.Log, l => l.Op == "ReleaseBlock").Detail.Split(' ')[1]);
        Assert.Equal("<ul><!----></ul>", Dom.Html);

        // The ids are free again: the next rows use them, and the host has dropped the old nodes.
        items.Value = [new Item(4, "four"), new Item(5, "five")];
        Assert.Equal("<ul><li>4 <a>four</a></li><li>5 <a>five</a></li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void Setup_content_is_applied_once_when_the_row_is_created()
    {
        var one = new Item(1, "one");
        items.Value = [one];
        var applied = 0;
        Mount(RowTemplate(), (row, item) =>
        {
            applied++;
            row.Instance.With(2, Attr("href", "/item/" + item.Id.ToString()));
        });

        one.Label.Value = "uno";

        Assert.Equal(1, applied);
        Assert.Equal("<ul><li>1 <a href=\"/item/1\">uno</a></li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void A_row_without_listeners_or_slots_is_just_a_clone()
    {
        var plain = new Template("<li>static</li>");
        var values = new Signal<IReadOnlyList<int>>([1, 2]);
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows<int>(() => (IReadOnlySignal<IReadOnlyList<int>>)values, plain, 0, null, null))), "#app");

        Assert.Equal("<ul><li>static</li><li>static</li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void The_host_rejects_a_template_listener_for_an_event_it_does_not_delegate()
    {
        var scroll = new Template("<li>x</li>").Listen(0, "scroll");
        var one = new Signal<IReadOnlyList<int>>([1]);

        Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Host(() => Ul(TemplateRuntime.Rows<int>(() => (IReadOnlySignal<IReadOnlyList<int>>)one, scroll, 0, null, null))), "#app"));
    }

    [Fact]
    public void The_host_the_runtime_and_the_template_compiler_agree_on_the_delegated_events()
    {
        using var stream = typeof(TemplateRowTests).Assembly.GetManifestResourceStream("dom.mjs")!;
        using var reader = new StreamReader(stream);
        var script = reader.ReadToEnd();

        // const DELEGATED = new Set([ "click", ... ]);
        var start = script.IndexOf("const DELEGATED = new Set([", StringComparison.Ordinal);
        Assert.True(start >= 0, "dom.mjs no longer declares DELEGATED as a Set literal.");
        var list = script[start..script.IndexOf("]);", start, StringComparison.Ordinal)];
        var host = Regex.Matches(list, "\"([a-z]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.NotEmpty(host);

        Assert.Equal(host.Order(), NetWasm.UI.Generator.TemplateEmitter.DelegatedEvents.Order());
        // Template.CanListen is a pattern, not a list, so ask it about every name the host script quotes: the
        // delegated events and the ones it handles in other ways.
        foreach (var name in Regex.Matches(script, "\"([a-z]+)\"").Select(m => m.Groups[1].Value).Distinct())
        {
            Assert.True(Template.CanListen(name) == host.Contains(name), name);
        }
    }

    [Fact]
    public void Listen_takes_element_holes_before_the_first_clone()
    {
        var template = new Template("<li><a $><!--$--></a></li>");

        Assert.Throws<ArgumentOutOfRangeException>(() => template.Listen(2, "click"));
        Assert.Throws<ArgumentException>(() => template.Listen(1, "click", ListenerFlags.Capture));
        Assert.Throws<ArgumentException>(() => template.Listen(1, "click", ListenerFlags.Passive));
        Assert.True(Template.CanListen("input"));
        Assert.False(Template.CanListen("mouseenter"));

        template.Listen(1, "click", ListenerFlags.PreventDefault);
        var values = new Signal<IReadOnlyList<int>>([1]);
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows<int>(() => (IReadOnlySignal<IReadOnlyList<int>>)values, template, 0, null, null))), "#app");
        Assert.Throws<InvalidOperationException>(() => template.Listen(1, "input"));
        Assert.Equal((byte)ListenerFlags.PreventDefault, Dom.Query("a")!.RowListeners.Single().Flags);
    }

    // A row without setup content is nothing but its bindings and template listeners, so it has no scope of its own:
    // the list disposes the row itself. These check that such a row still runs in the list's owner (context and
    // errors) and stops when it goes, the same as a row with setup content, which keeps a scope.

    private static readonly Context<string> Theme = new("Theme", "light");

    private static Node Fallback(BoundaryError e) => P("Error: " + e.Message);

    private readonly List<int> runs = new();

    private Node LabelRows(Action<TemplateRow, Item>? setup = null, Action<TemplateRow, Item>? also = null, bool animateExit = false)
    {
        var rows = TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id,
            new Template("<li><!--$--> <a $><!--$--></a></li>"), 3, setup,
            (row, item) =>
            {
                runs.Add(item.Id);
                row.Attr(0, 0, "class", selected.Value == item.Id ? "on" : null);
                row.Text(1, 1, item.Id);
                row.Text(2, 3, item.Label);
                also?.Invoke(row, item);
            });
        return Ul(animateExit ? rows.AnimateExit() : rows);
    }

    // Changes every item's label and the signal all rows read, and returns the rows that ran again (each once).
    private List<int> Poke(params Item[] all)
    {
        runs.Clear();
        foreach (var item in all)
        {
            item.Label.Value += "!";
        }

        selected.Value++;
        return runs.Distinct().Order().ToList();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_row_that_leaves_the_list_stops_running(bool withSetup, bool animateExit)
    {
        var one = new Item(1, "one");
        var two = new Item(2, "two");
        var three = new Item(3, "three");
        var four = new Item(4, "four");
        var five = new Item(5, "five");
        items.Value = [one, two, three];
        App.Mount(new Host(() => LabelRows(withSetup ? (_, _) => { } : null, animateExit: animateExit)), "#app");

        // One row removed: the others go on.
        items.Value = [one, three];
        Assert.Equal([1, 3], Poke(one, two, three));

        // All rows replaced by new keys.
        items.Value = [four];
        Assert.Equal([4], Poke(one, two, three, four));

        // The list cleared.
        items.Value = [];
        Assert.Empty(Poke(one, two, three, four));

        items.Value = [five];
        Assert.Equal([5], Poke(one, two, three, four, five));
        Assert.Equal(animateExit ? "<ul><li data-state=\"open\">5 <a>five!</a></li><!----></ul>" : "<ul><li>5 <a>five!</a></li><!----></ul>", Dom.Html);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void The_rows_of_a_list_that_goes_away_stop_running(bool withSetup, bool animateExit)
    {
        var one = new Item(1, "one");
        var two = new Item(2, "two");
        items.Value = [one, two];
        var show = new Signal<bool>(true);
        App.Mount(new Host(() => Div(When(() => show.Value, () => LabelRows(withSetup ? (_, _) => { } : null, animateExit: animateExit)))), "#app");
        Assert.Equal([1, 2], Poke(one, two));

        show.Value = false;

        Assert.Empty(Poke(one, two));
        Assert.Equal("<div><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_row_reads_context_provided_around_its_list_when_it_runs_again()
    {
        var one = new Item(1, "one");
        items.Value = [one];
        var seen = new List<string>();
        App.Mount(new Host(() =>
        {
            Theme.Provide("dark");
            return LabelRows(also: (_, _) => seen.Add(Theme.Use()));
        }), "#app");

        one.Label.Value = "uno";

        Assert.Equal(["dark", "dark"], seen);
    }

    [Fact]
    public void An_exception_from_a_row_goes_to_the_boundary_around_its_list()
    {
        var one = new Item(1, "one");
        items.Value = [one, new Item(2, "two")];
        string? global = null;
        App.OnError = ex => global = ex.Message;
        App.Mount(new Host(() => Div(ErrorBoundary(() => LabelRows(also: (_, item) =>
        {
            if (item.Label.Value == "bad")
            {
                throw new InvalidOperationException("bad row");
            }
        }), Fallback))), "#app");

        one.Label.Value = "bad";

        Assert.Null(global);
        Assert.Equal("<div><p>Error: bad row</p><!----></div>", Dom.Html);
    }

    // Rows whose binding reads `selected`, then calls `check` with the item: it may throw, or register a cleanup.
    private Node CheckedRows(Action<Item> check, bool withSetup = false, bool withEvents = false)
    {
        var template = new Template("<li><!--$--> <a $><!--$--></a></li>");
        if (withEvents)
        {
            template.Listen(2, "click");
        }

        return Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id, template, 3,
            withSetup ? (_, _) => { } : null,
            (row, item) =>
            {
                row.Attr(0, 0, "class", selected.Value == item.Id ? "on" : null);
                check(item);
                row.Text(1, 1, item.Id);
                row.Text(2, 3, item.Label);
            },
            withEvents ? (_, _, _, _) => { } : null));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Rows_whose_first_run_throws_leave_no_nodes_and_never_run_again(bool withSetup, bool withEvents)
    {
        var one = new Item(1, "one");
        var two = new Item(2, "two");
        items.Value = [one];
        var (bad, runs) = (true, 0);
        App.Mount(new Host(() => CheckedRows(item =>
        {
            if (item == two)
            {
                runs++;
                if (bad)
                {
                    throw new InvalidOperationException("bad row");
                }
            }
        }, withSetup, withEvents)), "#app");
        var nodes = Dom.Nodes.Count;

        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal("bad row", Record.Exception(() => items.Value = [one, two])?.Message);
            Assert.Equal(nodes, Dom.Nodes.Count);
            Assert.Equal(i, runs);
        }

        // Each failed row had read `selected`.
        selected.Value = 2;
        Assert.Equal(3, runs);

        // The same row, once its bindings work.
        bad = false;
        items.Value = [one, two];
        Assert.Equal("<ul><li>1 <a>one</a></li><li class=\"on\">2 <a>two</a></li><!----></ul>", Dom.Html);
        items.Value = [one];
        Assert.Equal(nodes, Dom.Nodes.Count);
    }

    [Fact]
    public void A_row_that_throws_as_the_page_is_first_shown_releases_its_nodes()
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        App.Mount(new Host(() => Div(ErrorBoundary(() => CheckedRows(item =>
        {
            if (item.Id == 2)
            {
                throw new InvalidOperationException("bad row");
            }
        }), Fallback))), "#app");

        Assert.Equal("<div><p>Error: bad row</p><!----></div>", Dom.Html);
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "CloneTemplate"));
        // Four nodes each, whether one op releases both rows or two do.
        Assert.Equal(8, Dom.Log.Where(l => l.Op == "ReleaseBlock").Sum(l => int.Parse(l.Detail.Split(' ')[1])));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_row_that_throws_for_its_new_item_leaves_and_the_others_show_theirs(bool withSetup, bool rethrows)
    {
        var errors = new List<string>();
        App.OnError = ex =>
        {
            errors.Add(ex.Message);
            if (rethrows)
            {
                throw ex;
            }
        };
        var bad = new HashSet<Item>();
        items.Value = [new Item(1, "a"), new Item(2, "b"), new Item(3, "c"), new Item(4, "d")];
        App.Mount(new Host(() => CheckedRows(item =>
        {
            if (bad.Contains(item))
            {
                throw new InvalidOperationException("bad " + item.Id);
            }
        }, withSetup, withEvents: true)), "#app");
        var nodes = Dom.Nodes.Count;
        Item[] next = [new Item(1, "A"), new Item(2, "B"), new Item(5, "E"), new Item(3, "C"), new Item(4, "D")];
        bad.UnionWith([next[1], next[2], next[3]]);

        Assert.Equal(rethrows ? "bad 3" : null, Record.Exception(() => items.Value = next)?.Message);

        // 5 is new, so it is drawn before the rows that stay get their new items.
        Assert.Equal(["bad 5", "bad 2", "bad 3"], errors);

        // (An App.OnError that throws ends the update before its output is sent; it waits for the next one.)
        Renderer.Flush();
        Assert.Equal("<ul><li>1 <a>A</a></li><li>4 <a>D</a></li><!----></ul>", Dom.Html);
        Assert.Equal(nodes - 8, Dom.Nodes.Count);

        // They read `selected` before they threw.
        selected.Value = 2;
        Assert.Equal(3, errors.Count);

        // The same items again.
        bad.Clear();
        items.Value = [.. next];
        Assert.Equal("<ul><li>1 <a>A</a></li><li class=\"on\">2 <a>B</a></li><li>5 <a>E</a></li><li>3 <a>C</a></li><li>4 <a>D</a></li><!----></ul>", Dom.Html);
        Assert.Equal(nodes + 4, Dom.Nodes.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_binding_that_unmounts_the_app_for_its_new_item_ends_the_change(bool throws)
    {
        items.Value = [new Item(1, "a"), new Item(2, "b")];
        var nodes = Dom.Nodes.Count;
        var runs = new List<int>();
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id,
            RowTemplate(), 3, null,
            (row, item) =>
            {
                runs.Add(item.Id);
                row.Text(2, 3, item.Label);
                if (item.Label.Peek() == "X")
                {
                    App.Unmount();
                    if (throws)
                    {
                        throw new InvalidOperationException("bad row");
                    }
                }
            }, (_, _, _, _) => { }))), "#app");
        runs.Clear();

        var error = Record.Exception(() => items.Value = [new Item(1, "X"), new Item(2, "B")]);

        Assert.Equal(throws ? "bad row" : null, error?.Message);
        Assert.Equal([1], runs);
        Assert.Equal(nodes, Dom.Nodes.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]      // App.OnError rethrows, as an app's may
    public void A_cleanup_of_a_row_whose_first_run_throws_does_not_hide_the_rows_error(bool rethrows)
    {
        if (rethrows)
        {
            App.OnError = ex => throw ex;
        }

        var cleanups = 0;
        App.Mount(new Host(() => CheckedRows(_ =>
        {
            OnCleanup(() =>
            {
                cleanups++;
                throw new InvalidOperationException("cleanup");
            });
            throw new InvalidOperationException("bad row");
        })), "#app");

        Assert.Equal("bad row", Record.Exception(() => items.Value = [new Item(1, "one")])?.Message);
        Assert.Equal(1, cleanups);
    }

    [Fact]
    public void A_setup_cleanup_can_use_the_rows_elements_when_the_rows_first_run_throws()
    {
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        var template = new Template("<li><!--$--> <a $><!--$--></a></li>");
        App.Mount(new Host(() => Div(
            Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id, template, 1,
                (row, _) =>
                {
                    var link = row.Instance.Element(2);
                    OnCleanup(() => link.Remove());
                },
                (_, _) => throw new InvalidOperationException("bad row"))),
            Ul(Each(items, item => item.Id, item => Li(item.Id.ToString()))))), "#app");
        var nodes = Dom.Nodes.Count;

        items.Value = [new Item(1, "one")];

        // The other list shows its row: the page applied the whole update.
        Assert.Equal(["bad row"], errors);
        Assert.Equal("<div><ul><!----></ul><ul><li>1</li><!----></ul></div>", Dom.Html);

        items.Value = [];
        Assert.Equal(nodes, Dom.Nodes.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rows_after_one_whose_first_run_and_cleanup_threw_get_nodes_of_their_own(bool withSetup)
    {
        App.OnError = ex => throw ex;
        var bad = true;
        App.Mount(new Host(() => CheckedRows(_ =>
        {
            if (bad)
            {
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
                throw new InvalidOperationException("bad row");
            }
        }, withSetup)), "#app");
        Assert.Equal("bad row", Record.Exception(() => items.Value = [new Item(1, "one")])?.Message);

        // Node ids that were released twice would go to both rows.
        bad = false;
        items.Value = [new Item(2, "two"), new Item(3, "three")];
        Assert.Equal("<ul><li>2 <a>two</a></li><li>3 <a>three</a></li><!----></ul>", Dom.Html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]      // the binding throws for the new item as well
    public void A_cleanup_that_throws_as_a_row_takes_its_new_item_does_not_cost_the_row_its_place(bool throws)
    {
        App.OnError = ex => throw ex;
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        App.Mount(new Host(() => CheckedRows(item =>
        {
            if (item.Label.Peek() == "one")
            {
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
            }
            else if (throws && item.Id == 1)
            {
                throw new InvalidOperationException("bad row");
            }
        })), "#app");

        var error = Record.Exception(() => items.Value = [new Item(1, "uno"), new Item(2, "dos")]);

        Assert.Equal(throws ? "bad row" : "cleanup", error?.Message);
        Renderer.Flush();
        Assert.Equal($"<ul>{(throws ? "" : "<li>1 <a>uno</a></li>")}<li>2 <a>dos</a></li><!----></ul>", Dom.Html);
    }

    [Theory]
    [InlineData("")]
    [InlineData("3")]       // no row stays, but the list is not empty
    public void A_binding_cleanup_that_unmounts_the_app_as_its_row_goes_releases_the_row_once(string next)
    {
        items.Value = [new Item(1, "one"), new Item(2, "two")];
        App.Mount(new Host(() => CheckedRows(item => OnCleanup(() =>
        {
            if (item.Id == 1)
            {
                App.Unmount();
            }
        }))), "#app");
        Dom.Log.Clear();

        items.Value = next.Length == 0 ? [] : [new Item(3, "three")];
        Renderer.Flush();

        // Node ids released twice would go to two rows of the next app. (Four a row; one op may release both rows.)
        var released = Dom.Log.Where(l => l.Op == "ReleaseBlock").Select(l => l.Detail.Split(' ').Select(int.Parse).ToArray())
            .SelectMany(block => Enumerable.Range(block[0], block[1])).ToArray();
        Assert.Equal(8, released.Length);
        Assert.Equal(8, released.Distinct().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_row_whose_first_run_throws_with_its_list_queued_again_does_not_run_again(bool withSetup)
    {
        var one = new Item(1, "one");
        var two = new Item(2, "two");
        items.Value = [one];
        var runs = 0;
        App.Mount(new Host(() => CheckedRows(item =>
        {
            if (item == two && runs++ == 0)
            {
                // Queues the row, which has read it, and then its list, which the row's effect waits for.
                selected.Value = 2;
                items.Value = [one];
                throw new InvalidOperationException("bad row");
            }
        }, withSetup)), "#app");
        var nodes = Dom.Nodes.Count;

        Assert.Equal("bad row", Record.Exception(() => items.Value = [one, two])?.Message);
        Assert.Equal(1, runs);
        Assert.Equal(nodes, Dom.Nodes.Count);
        Assert.Equal("<ul><li>1 <a>one</a></li><!----></ul>", Dom.Html);
        Assert.Equal(0, Scheduler.WaitingDrivers);

        // The list still works.
        items.Value = [one, two];
        Assert.Equal("<ul><li>1 <a>one</a></li><li class=\"on\">2 <a>two</a></li><!----></ul>", Dom.Html);
    }

    [Fact]
    public void A_row_with_setup_content_runs_its_cleanups_when_it_goes()
    {
        var gone = new List<int>();
        items.Value = [new Item(1, "one"), new Item(2, "two"), new Item(3, "three")];
        var show = new Signal<bool>(true);
        App.Mount(new Host(() => Div(When(() => show.Value,
            () => LabelRows((_, item) => OnCleanup(() => gone.Add(item.Id)))))), "#app");

        items.Value = [items.Value[0], items.Value[2]];
        Assert.Equal([2], gone);

        show.Value = false;
        gone.Sort();
        Assert.Equal([1, 2, 3], gone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rows_with_animated_exit_are_marked_open_and_leave_one_by_one(bool withSetup)
    {
        var one = new Item(1, "one");
        var two = new Item(2, "two");
        var three = new Item(3, "three");
        items.Value = [one, two, three];
        App.Mount(new Host(() => LabelRows(withSetup ? (_, _) => { } : null, animateExit: true)), "#app");
        Assert.Equal(3, Dom.Html.Split("data-state=\"open\"").Length - 1);

        Dom.Log.Clear();
        items.Value = [two];
        Assert.Equal(2, Dom.Log.Count(l => l.Op == "RemoveAnimated"));

        Dom.Log.Clear();
        items.Value = [];
        Assert.Single(Dom.Log, l => l.Op == "RemoveAnimated");
        Assert.DoesNotContain(Dom.Log, l => l.Op is "Remove" or "RemoveRange");
        Assert.Equal("<ul><!----></ul>", Dom.Html);
    }

    // What a row's event handler starts (a timer, a channel subscription, a window listener) belongs to the row and goes
    // with it, with or without setup content. A row without setup content gets the scope its handlers run in on its
    // first event, so rows nobody interacts with never allocate one.

    private readonly FakeClock clock = new();

    public override void Dispose()
    {
        Timers.Reset();
        base.Dispose();
    }

    private void MountClickRows(bool withSetup, Action<Item> click, string? theme = null, bool boundary = false)
    {
        App.Mount(new Host(() =>
        {
            if (theme is not null)
            {
                Theme.Provide(theme);
            }

            Node List() => Ul(TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id,
                RowTemplate(), 3,
                withSetup ? (_, _) => { } : null,
                (row, item) => row.Text(2, 3, item.Label),
                (_, item, _, _) => click(item)));
            return boundary ? Div(ErrorBoundary(() => List(), Fallback)) : List();
        }), "#app");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_timer_a_row_handler_started_does_not_fire_once_the_row_is_gone(bool withSetup)
    {
        Timers.Schedule = clock.Schedule;
        var fired = new List<string>();
        var two = new Item(2, "two");
        items.Value = [new Item(1, "one"), two];
        MountClickRows(withSetup, item => After(100, () => fired.Add("after " + item.Id)));
        Fire(Link(0), "click");
        Fire(Link(1), "click");

        items.Value = [two];
        clock.Advance(350);

        Assert.Equal(["after 2"], fired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_channel_subscription_a_row_handler_made_goes_with_the_row(bool withSetup)
    {
        var channel = new EventChannel<int>();
        var got = new List<string>();
        var two = new Item(2, "two");
        items.Value = [new Item(1, "one"), two];
        MountClickRows(withSetup, item => channel.Subscribe(m => got.Add(item.Id + ":" + m)));
        Fire(Link(0), "click");
        Fire(Link(1), "click");
        channel.Publish(1);

        items.Value = [two];
        channel.Publish(2);

        Assert.Equal(["1:1", "2:1", "2:2"], got);
        Assert.True(channel.HasSubscribers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_window_listener_a_row_handler_added_goes_with_the_row(bool withSetup)
    {
        var got = new List<int>();
        var two = new Item(2, "two");
        items.Value = [new Item(1, "one"), two];
        MountClickRows(withSetup, item => OnWindow("keydown", _ => got.Add(item.Id)));
        Fire(Link(0), "click");
        Fire(Link(1), "click");
        Assert.Equal(2, Dom.GlobalListeners.Count);

        items.Value = [two];
        foreach (var handlerId in Dom.GlobalListeners.Keys.ToArray())
        {
            Renderer.Dispatch(handlerId, new DomEvent("keydown", key: "x").Encode());
        }

        Assert.Single(Dom.GlobalListeners);
        Assert.Equal([2], got);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_window_listener_a_row_handler_adds_while_removing_its_own_row_goes_with_the_row(bool withSetup)
    {
        var two = new Item(2, "two");
        items.Value = [new Item(1, "one"), two];
        MountClickRows(withSetup, item =>
        {
            items.Value = [two];
            OnWindow("keydown", _ => { });
        });

        Fire(Link(0), "click");
        Assert.Empty(Dom.GlobalListeners);

        // The row that stays keeps the one its handler adds.
        Fire(Link(0), "click");
        Assert.Single(Dom.GlobalListeners);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void A_window_listener_a_row_handler_adds_runs_in_the_row_and_stays_while_the_row_does(bool withSetup, int afterNewItem)
    {
        var got = new List<string>();
        var one = new Item(1, "one");
        items.Value = [one];
        MountClickRows(withSetup, item =>
        {
            item.Label.Value = "edited";
            OnWindow("keydown", _ => got.Add(Theme.Use() + " " + item.Label.Peek()));
        }, theme: "dark");
        Fire(Link(0), "click");

        foreach (var handlerId in Dom.GlobalListeners.Keys.ToArray())
        {
            Renderer.Dispatch(handlerId, new DomEvent("keydown", key: "x").Encode());
        }

        Assert.Equal(["dark edited"], got);
        Assert.Contains("edited", Dom.Html);

        // Another item for the same key: a row of bindings only is kept and takes it, so its listener stays; a row with
        // setup content is built again, and what its old scope owned goes.
        items.Value = [new Item(1, "uno")];
        Assert.Equal(afterNewItem, Dom.GlobalListeners.Count);

        items.Value = [];
        Assert.Empty(Dom.GlobalListeners);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_row_handler_reads_context_provided_around_its_list(bool withSetup)
    {
        var seen = new List<string>();
        items.Value = [new Item(1, "one")];
        MountClickRows(withSetup, _ => seen.Add(Theme.Use()), theme: "dark");

        Fire(Link(0), "click");
        Fire(Link(0), "click");

        Assert.Equal(["dark", "dark"], seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_exception_from_a_row_handler_goes_to_the_boundary_around_its_list(bool withSetup)
    {
        string? global = null;
        App.OnError = ex => global = ex.Message;
        items.Value = [new Item(1, "one")];
        MountClickRows(withSetup, _ => throw new InvalidOperationException("bad click"), boundary: true);

        Fire(Link(0), "click");

        Assert.Null(global);
        Assert.Equal("<div><p>Error: bad click</p><!----></div>", Dom.Html);
    }

    private sealed class Throwing : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("dispose");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_removed_row_stops_updating_when_something_its_handler_added_throws_as_it_goes(bool withSetup)
    {
        var errors = new List<string>();
        App.OnError = ex => errors.Add(ex.Message);
        var one = new Item(1, "one");
        items.Value = [one];
        MountClickRows(withSetup, _ => Tracker.HandlerOwner!.Register(new Throwing()));
        Fire(Link(0), "click");

        items.Value = [];
        Assert.Equal(["dispose"], errors);

        Dom.Log.Clear();
        one.Label.Value = "edited";
        Assert.DoesNotContain(Dom.Log, l => l.Op == "SetText");
        Assert.Equal(["dispose"], errors);
    }
}
