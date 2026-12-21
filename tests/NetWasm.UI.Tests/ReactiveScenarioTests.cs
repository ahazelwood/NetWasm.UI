using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

[Reactive]
public partial class ScenarioCard
{
    public ScenarioCard(int id, string title)
    {
        Id = id;
        Title = title;
    }

    public int Id { get; }

    public partial string Title { get; set; }
}

[Reactive]
public partial class ScenarioLane
{
    public partial string Name { get; set; }

    public partial IList<ScenarioCard> Cards { get; set; }
}

[Reactive]
public partial class ScenarioBoard
{
    public partial IList<ScenarioLane> Lanes { get; }
}

[Reactive]
public partial class ScenarioFolder
{
    public ScenarioFolder(string name) => Name = name;

    public partial string Name { get; set; }

    public partial IList<ScenarioFolder> Children { get; }
}

[Reactive]
public partial class ScenarioLine
{
    public ScenarioLine(int id, decimal price, int qty)
    {
        Id = id;
        Price = price;
        Qty = qty;
    }

    public int Id { get; }

    public partial decimal Price { get; set; }

    public partial int Qty { get; set; }

    public partial string Note { get; set; }
}

[Reactive]
public partial class ScenarioCart
{
    public partial IList<ScenarioLine> Lines { get; }

    public partial IDictionary<string, string> Settings { get; }
}

/// <summary>What a developer is likely to do with reactive models, end to end through the renderer.</summary>
public sealed class ReactiveScenarioTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private string PageText() =>
        System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(Dom.Html, "<[^>]*>", " "), @"\s+", " ").Trim();

    // ---- a todo list written as a .nwui template ----

    private TodoScenario MountTodos(params string[] titles)
    {
        var view = new TodoScenario();
        App.Mount(view, "#app");
        foreach (var t in titles)
        {
            Fire(Dom.Query("input", n => n.Attributes.GetValueOrDefault("id") == "draft")!, "input", t);
            Fire(Dom.Query("button", n => n.Attributes.GetValueOrDefault("id") == "add")!, "click");
        }

        return view;
    }

    private List<FakeDomHost.FakeNode> Rows() => Dom.QueryAll("li");

    [Fact]
    public void Typing_and_adding_builds_one_row_each_and_clears_the_draft()
    {
        var view = MountTodos("milk", "eggs");

        Assert.Equal(2, Rows().Count);
        Assert.Equal("", view.Draft);
        Assert.Contains("milk eggs 2 left of 2", PageText());

        Fire(Dom.Query("button", n => n.Attributes.GetValueOrDefault("id") == "add")!, "click");   // empty draft
        Assert.Equal(2, Rows().Count);
    }

    [Fact]
    public void Checking_a_row_and_editing_its_title_update_that_row_and_the_count()
    {
        var view = MountTodos("milk", "eggs");
        var first = Rows()[0];

        Fire(first.Descendants().First(n => n.Tag == "input" && n.Attributes.GetValueOrDefault("type") == "checkbox"), new DomEvent("change", isChecked: true));
        Fire(first.Descendants().First(n => n.Tag == "input" && n.Attributes.GetValueOrDefault("class") == "title"), "input", "oat milk");

        Assert.True(view.Todos[0].Done);
        Assert.Equal("oat milk", view.Todos[0].Text);
        Assert.Contains("oat milk eggs 1 left of 2", PageText());
        Assert.Same(first, Rows()[0]);   // the row was updated in place, not rebuilt
    }

    [Fact]
    public void Filtering_hides_done_rows_and_unfiltering_brings_them_back()
    {
        var view = MountTodos("milk", "eggs", "bread");
        view.Todos[1].Done = true;

        view.OnlyOpen = true;
        Assert.Contains("milk bread 2 left", PageText());

        view.Todos.Add(new TodoScenario.Todo(9, "tea"));   // seen through the filter too
        Assert.Contains("milk bread tea 3 left", PageText());

        view.OnlyOpen = false;
        Assert.Contains("milk eggs bread tea 3 left of 4", PageText());
    }

    [Fact]
    public void Clear_done_removes_just_those_rows()
    {
        var view = MountTodos("a", "b", "c", "d");
        var kept = Rows()[1];
        view.Todos[0].Done = true;
        view.Todos[2].Done = true;
        Dom.Log.Clear();
        var batches = Dom.BatchCount;

        Fire(Dom.Query("button", n => n.Attributes.GetValueOrDefault("id") == "clear")!, "click");

        Assert.Contains("b d 2 left of 2", PageText());
        Assert.Same(kept, Rows()[0]);
        Assert.Equal(1, Dom.BatchCount - batches);
        Assert.DoesNotContain(Dom.Log, e => e.Op == "InsertBefore");
    }

    // ---- C# models ----

    [Fact]
    public void Moving_a_card_between_lanes_in_one_batch_renders_once()
    {
        var todo = new ScenarioLane { Name = "todo" };
        var done = new ScenarioLane { Name = "done" };
        var card = new ScenarioCard(1, "write tests");
        todo.Cards.Add(card);
        todo.Cards.Add(new ScenarioCard(2, "review"));
        var board = new ScenarioBoard();
        board.Lanes.Add(todo);
        board.Lanes.Add(done);
        App.Mount(new Host(() => Div(Each(() => board.Lanes, l => l.Name, l =>
            Section(H2(Text(() => l.Name)), Ul(Each(() => l.Cards, c => c.Id, c => Li(Text(() => c.Title)))))))), "#app");
        var batches = Dom.BatchCount;

        Scheduler.Batch(() =>
        {
            todo.Cards.Remove(card);
            done.Cards.Insert(0, card);
        });

        Assert.Equal(1, Dom.BatchCount - batches);
        Assert.Equal("todo review done write tests", PageText());

        card.Title = "write more tests";   // still the same object, now shown in the other lane
        Assert.Equal("todo review done write more tests", PageText());
    }

    [Fact]
    public void Editing_a_node_deep_in_a_tree_changes_only_its_text()
    {
        var root = new ScenarioFolder("root");
        var src = new ScenarioFolder("src");
        var leaf = new ScenarioFolder("App.cs");
        root.Children.Add(src);
        src.Children.Add(leaf);
        Node Render(ScenarioFolder f) => Li(Span(Text(() => f.Name)), Ul(Each(() => f.Children, c => c, Render)));
        App.Mount(new Host(() => Ul(Render(root))), "#app");
        Dom.Log.Clear();

        leaf.Name = "Program.cs";

        Assert.Equal("root src Program.cs", PageText());
        Assert.Single(Dom.Log);

        src.Children.Add(new ScenarioFolder("Util.cs"));
        Assert.Equal("root src Program.cs Util.cs", PageText());
    }

    [Fact]
    public async Task Loading_from_an_api_replaces_the_list_and_keeps_the_rows_that_stay()
    {
        var cart = new ScenarioCart();
        var builds = 0;
        App.Mount(new Host(() => Ul(Each(() => cart.Lines, l => l.Id, l => { builds++; return Li(Text(() => l.Qty.ToString())); }))), "#app");

        async Task<List<ScenarioLine>> Fetch(params int[] ids)
        {
            await Task.Yield();
            return ids.Select(id => new ScenarioLine(id, 1m, id)).ToList();
        }

        var first = await Fetch(1, 2, 3);
        Scheduler.Batch(() => { foreach (var l in first) cart.Lines.Add(l); });
        Assert.Equal(3, builds);

        // A refresh: new objects for the same ids are new items (the list diffs by key, so rows 2 and 3 move up and
        // are rebuilt only where the item object changed).
        var second = await Fetch(2, 3, 4);
        var keep2 = cart.Lines[1];
        Scheduler.Batch(() =>
        {
            cart.Lines.RemoveAt(0);
            cart.Lines.Add(second[2]);
        });

        Assert.Equal(4, builds);
        Assert.Same(keep2, cart.Lines[0]);
        Assert.Equal("2 3 4", PageText());
    }

    [Fact]
    public void A_computed_total_follows_item_edits_adds_and_removes_but_not_unrelated_fields()
    {
        var cart = new ScenarioCart();
        var line = new ScenarioLine(1, 2.5m, 2);
        cart.Lines.Add(line);
        var runs = 0;
        var total = new Computed<decimal>(() =>
        {
            runs++;
            return cart.Lines.Sum(l => l.Price * l.Qty);
        });
        App.Mount(new Host(() => P(Text(() => total.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))), "#app");
        Assert.Equal("5.0", PageText());

        line.Qty = 4;
        Assert.Equal("10.0", PageText());

        cart.Lines.Add(new ScenarioLine(2, 1m, 1));
        Assert.Equal("11.0", PageText());

        var before = runs;
        line.Note = "gift";   // not read by the total
        Assert.Equal(before, runs);

        cart.Lines.Clear();
        Assert.Equal("0", PageText());
    }

    [Fact]
    public void The_same_item_in_two_lists_updates_both_rows()
    {
        var all = new SignalList<ScenarioCard>();
        var starred = new SignalList<ScenarioCard>();
        var card = new ScenarioCard(1, "a");
        all.Add(card);
        starred.Add(card);
        App.Mount(new Host(() => Div(
            Ul(Each(() => (IReadOnlyList<ScenarioCard>)all, c => c.Id, c => Li(Text(() => c.Title)))),
            Ol(Each(() => (IReadOnlyList<ScenarioCard>)starred, c => c.Id, c => Li(Text(() => c.Title)))))), "#app");

        card.Title = "b";

        Assert.Equal("b b", PageText());
    }

    [Fact]
    public void Settings_readers_rerun_only_for_their_key_and_drop_their_tracking_when_unmounted()
    {
        var cart = new ScenarioCart();
        cart.Settings["theme"] = "light";
        var themeRuns = 0;
        var langRuns = 0;
        App.Mount(new Host(() => Div(
            P(Text(() => { themeRuns++; return cart.Settings.TryGetValue("theme", out var t) ? t : "-"; })),
            P(Text(() => { langRuns++; return cart.Settings.TryGetValue("lang", out var l) ? l : "-"; })))), "#app");
        var dictionary = (SignalDictionary<string, string>)cart.Settings;
        Assert.Equal(2, dictionary.TrackedKeys);

        cart.Settings["theme"] = "dark";
        Assert.Equal((2, 1), (themeRuns, langRuns));

        cart.Settings["lang"] = "fr";
        Assert.Equal((2, 2), (themeRuns, langRuns));
        Assert.Equal("dark fr", PageText());

        App.Unmount();
        Dom.Log.Clear();
        cart.Settings["theme"] = "blue";

        Assert.Equal(0, dictionary.TrackedKeys);
        Assert.Empty(Dom.Log);
    }

    [Fact]
    public void A_list_edited_after_its_view_is_unmounted_touches_nothing()
    {
        var cart = new ScenarioCart();
        App.Mount(new Host(() => Ul(Each(() => cart.Lines, l => l.Id, l => Li(l.Id.ToString())))), "#app");
        App.Unmount();
        Dom.Log.Clear();

        cart.Lines.Add(new ScenarioLine(1, 1m, 1));
        cart.Lines.Clear();

        Assert.Empty(Dom.Log);
    }

    [Fact]
    public void An_edit_form_over_a_reactive_view_tracks_dirty_state_saves_and_cancels()
    {
        var dto = new ViewOrderDto(1, "new", 10m, new ViewAddressDto("1 Main St", "Springfield"),
            [new ViewLineDto("a", 1)], ["fragile"], new() { ["gift"] = "no" }, new Dictionary<string, ViewLineDto>());
        var order = ViewOrder.From(dto);
        App.Mount(new Host(() => Div(
            P(Text(() => order.Status)),
            P(Text(() => order.Ship?.City ?? "-")),
            P(Text(() => order.IsDirty ? "unsaved" : "saved")))), "#app");
        Assert.Equal("new Springfield saved", PageText());

        order.Ship!.City = "Shelbyville";
        order.Lines[0].Qty = 3;
        Assert.Equal("new Shelbyville unsaved", PageText());
        Assert.Contains("Ship", order.ChangedMembers);
        Assert.Contains("Lines", order.ChangedMembers);

        order.RevertChanges();   // cancel
        Assert.Equal("new Springfield saved", PageText());
        Assert.Equal(1, order.Lines[0].Qty);

        order.Status = "paid";
        var saved = order.ToDto();   // save
        order.AcceptChanges();
        Assert.Equal("paid", saved.Status);
        Assert.Equal("paid Springfield saved", PageText());
    }

    [Fact]
    public void A_server_refresh_while_editing_overwrites_only_what_the_server_changed()
    {
        var dto = new ViewOrderDto(1, "new", 10m, null, [new ViewLineDto("a", 1)], [], new(), new Dictionary<string, ViewLineDto>());
        var order = ViewOrder.From(dto);
        order.Lines[0].Qty = 5;   // the user's unsaved edit

        order.Apply(dto with { Status = "shipped" });   // the server changed the status only...

        Assert.Equal("shipped", order.Status);
        Assert.Equal(1, order.Lines[0].Qty);   // ...but Apply writes the server's whole state: the edit is replaced
    }
}

[Reactive]
public partial record ScenarioPerson
{
    private int visits;

    public partial string Name { get; set; }

    public partial IList<string> Tags { get; }

    public partial IDictionary<string, int> Scores { get; }

    [NotReactive] public partial string? Draft { get; set; }

    [Reactive] public partial int Level { get; set; }

    public int Id { get; init; }

    public string Code { get; } = "x";

    public int Visits => visits;

    public void Visit() => visits++;
}

[Reactive]
public partial record ScenarioEmployee(string Team) : ScenarioPerson
{
    public partial decimal Salary { get; set; }
}

[Reactive]
public sealed partial record ScenarioBox<T>
{
    public partial T Value { get; set; }
}

public sealed class ReactiveRecordCopyTests
{
    [Fact]
    public void A_with_copy_of_a_reactive_record_is_independent_and_keeps_its_other_state()
    {
        var a = new ScenarioPerson { Name = "Ada", Id = 7, Draft = "d", Level = 2 };
        a.Tags.Add("math");
        a.Scores["chess"] = 5;
        a.Visit();
        var readers = 0;
        _ = new Effect(() =>
        {
            _ = a.Name;
            _ = a.Tags.Count;
            _ = a.Level;
            readers++;
        });

        var b = a with { Name = "Grace" };
        b.Tags.Add("navy");
        b.Scores["chess"] = 9;
        b.Level = 3;
        b.Draft = "e";

        Assert.Equal(("Ada", 2, "d"), (a.Name, a.Level, a.Draft));
        Assert.Equal(["math"], a.Tags);
        Assert.Equal(5, a.Scores["chess"]);
        Assert.Equal(1, readers);   // nothing the effect reads on 'a' changed
        Assert.Equal(("Grace", 3, 7, "x", 1), (b.Name, b.Level, b.Id, b.Code, b.Visits));
        Assert.Equal(["math", "navy"], b.Tags);
        Assert.Equal(9, b.Scores["chess"]);
    }

    [Fact]
    public void A_derived_record_copies_its_base_part_too()
    {
        var a = new ScenarioEmployee("ops") { Name = "Ada", Salary = 10 };
        var b = a with { Team = "dev" };

        b.Name = "Grace";
        b.Salary = 20;

        Assert.Equal(("Ada", 10m, "ops"), (a.Name, a.Salary, a.Team));
        Assert.Equal(("Grace", 20m, "dev"), (b.Name, b.Salary, b.Team));
    }

    [Fact]
    public void A_sealed_generic_record_copies()
    {
        var a = new ScenarioBox<int> { Value = 1 };
        var b = a with { };

        b.Value = 2;

        Assert.Equal(1, a.Value);
        Assert.NotSame(a.ValueSignal, b.ValueSignal);
    }

    [Fact]
    public void A_copy_made_inside_an_effect_does_not_subscribe_it_to_the_original()
    {
        var a = new ScenarioPerson { Name = "Ada" };
        a.Scores["x"] = 1;
        var runs = 0;
        _ = new Effect(() =>
        {
            _ = a with { };
            runs++;
        });

        a.Scores["y"] = 2;
        a.Tags.Add("t");
        a.Name = "Grace";

        Assert.Equal(1, runs);
    }

    [Fact]
    public void Every_record_shape_that_can_be_copied_compiles()
    {
        var d = ReactiveClassTests.Run("""
            using System.Collections.Generic;
            using NetWasm.UI.Reactive;
            [Reactive] public partial record A(int Id)
            {
                private readonly List<int> seen = new();
                public event System.Action? Changed;
                public partial string Name { get; set; }
                public partial IList<int> Items { get; set; }
                [NotReactive] public partial int Plain { get; set; }
                [Reactive] public partial IList<int> Own { get; }
                public int Init { get; init; }
                public int Get { get; }
                public int Settable { get => field; set => field = value; }
                public int Computed => Id + 1;
                public void Raise() => Changed?.Invoke();
            }
            [Reactive] public sealed partial record B : A
            {
                public B() : base(1) { }
                public partial int Extra { get; set; }
            }
            [Reactive] public partial record class C<T> { public partial T Value { get; set; } }
            """);

        Assert.Empty(d);
    }

    [Theory]
    [InlineData("public P(P original) { }", "declares its own copy constructor")]
    [InlineData("public int Count { get => field; }", "get-only property 'Count' with a body")]
    public void Record_shapes_the_copy_constructor_cannot_handle_are_errors(string member, string message)
    {
        var d = ReactiveClassTests.Run("using NetWasm.UI.Reactive; [Reactive] public partial record P { public partial int X { get; set; } " + member + " }");

        Assert.Contains(d, x => x.Id == "NWUI020" && x.GetMessage().Contains(message));
    }
}
