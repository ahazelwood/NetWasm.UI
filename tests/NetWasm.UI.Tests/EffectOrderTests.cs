using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// What decides whether content stays (a condition, a list, a chosen component) runs before the effects in that
/// content, so a binding never runs against the state that removes it (#299).
/// </summary>
public class EffectOrderTests : RendererTest
{
    private sealed class Host(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private static Node Texts(params Func<string>[] texts) =>
        Div(Array.ConvertAll(texts, t => (Content)Span(Text(t))));

    [Fact]
    public void A_null_guard_goes_before_the_bindings_it_guards()
    {
        var name = new Signal<string?>("ann");
        App.Mount(new Host(() => Div(new Show(() => name.Value != null,
            () => Texts(() => name.Value!.Length.ToString(), () => name.Value!.ToUpperInvariant())))), "#app");

        name.Value = "bob";
        name.Value = null;
        name.Value = "carol";
        name.Value = "dave";
        name.Value = null;
    }

    [Fact]
    public void A_nested_guard_goes_after_the_outer_one()
    {
        var name = new Signal<string?>("ann");
        App.Mount(new Host(() => Div(new Show(() => name.Value != null,
            () => Div(
                new Show(() => name.Value!.Length > 1, () => Texts(() => name.Value![1].ToString(), () => name.Value![0].ToString())),
                Span(Text(() => name.Value!)))))), "#app");

        name.Value = "bob";
        name.Value = "x";
        name.Value = "dave";
        name.Value = "eve";
        name.Value = null;
    }

    [Fact]
    public void In_a_batch_the_order_of_the_writes_does_not_matter()
    {
        var name = new Signal<string?>("ann");
        var count = new Signal<int>(0);
        App.Mount(new Host(() => Div(new Show(() => name.Value != null,
            () => Texts(() => count.Value + name.Value!.ToUpperInvariant())))), "#app");

        Scheduler.Batch(() =>
        {
            count.Value = 1;
            name.Value = null;
        });
    }

    [Fact]
    public void A_guard_that_reads_a_computed_goes_first_too()
    {
        var name = new Signal<string?>("ann");
        var known = new Computed<bool>(() => name.Value != null);
        var runs = 0;
        App.Mount(new Host(() => Div(new Show(() => known.Value,
            () => Texts(() => { runs++; return name.Value!.ToUpperInvariant(); }, () => name.Value!.Length.ToString())))), "#app");

        name.Value = "bob";
        Assert.Equal(2, runs);
        name.Value = null;
        Assert.Equal(2, runs);
    }

    [Fact]
    public void A_row_that_reads_its_key_and_the_count_goes_with_its_key()
    {
        var d = new SignalDictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        App.Mount(new Host(() => Div(new For<string, string>(() => new List<string>(d.Keys), k => k,
            k => Span(Text(() => d[k] + "/" + d.Count))))), "#app");

        d["b"] = 20;
        d.Remove("b");
        d.Add("e", 5);
        d.Remove("a");
        d.Clear();
        d.Add("f", 6);
        d.ReplaceAll(new Dictionary<string, int> { ["g"] = 7 });
    }

    [Fact]
    public void Effects_beside_a_waiting_branch_keep_their_order()
    {
        var s = new Signal<int>(0);
        var log = new List<string>();
        App.Mount(new Host(() =>
        {
            _ = new Effect(() => log.Add("before" + s.Value));
            return Div(
                new Show(() => { log.Add("show" + s.Value); return s.Value < 2; }, () => { _ = new Effect(() => log.Add("in" + s.Value)); return Div(); }),
                Span(Text(() => { log.Add("after" + s.Value); return ""; })));
        }), "#app");

        log.Clear();
        s.Value = 1;
        Assert.Equal(["before1", "after1", "show1", "in1"], log);
    }

    [Fact]
    public void A_branch_that_queues_itself_on_its_first_run_settles()
    {
        var n = new Signal<int>(0);
        var name = new Signal<string?>("ann");
        App.Mount(new Host(() => Div(
            new Show(() =>
            {
                if (n.Value < 3)
                {
                    n.Value++;
                }

                return true;
            }, () => Div()),
            new Show(() => name.Value != null, () => Texts(() => name.Value!.Length.ToString(), () => name.Value!)))), "#app");

        Assert.Equal(3, n.Value);
        name.Value = "bob";
        name.Value = null;
        Assert.Equal(0, Scheduler.WaitingDrivers);
    }

    [Fact]
    public void A_branch_stopped_as_a_cycle_leaves_nothing_waiting()
    {
        var n = new Signal<int>(0);
        Assert.Throws<InvalidOperationException>(() => App.Mount(new Host(() => Div(new Show(
            () => { n.Value++; return true; },
            () => Texts(() => n.Value.ToString())))), "#app"));

        Assert.Equal(0, Scheduler.WaitingDrivers);
        n.Value = -5;
    }

    [Fact]
    public void Many_waiting_effects_are_not_taken_for_a_cycle()
    {
        var s = new Signal<int>(0);
        var runs = 0;
        App.Mount(new Host(() => Div(new Show(() => s.Value < 2, () =>
        {
            for (var i = 0; i < 60_000; i++)
            {
                _ = new Effect(() => { runs++; _ = s.Value; });
            }

            return Div();
        }))), "#app");

        s.Value = 1;
        s.Value = 0;
        Assert.Equal(180_000, runs);
        s.Value = 2;
        Assert.Equal(180_000, runs);
    }

    private sealed record Person(int Id, string Name);

    // One text hole, as the compiler emits for <li>@text</li>.
    private static readonly Template PersonRow = new("<li><!--$--></li>");

    [Fact]
    public void A_row_shows_its_new_item_when_the_computed_it_reads_did_not_change()
    {
        var people = new Signal<IReadOnlyList<Person>>([new(1, "a"), new(2, "b")]);
        var count = new Computed<int>(() => people.Value.Count);
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows<Person, int>(() => people.Value, p => p.Id, PersonRow, 1, null,
            (row, p) => row.Text(0, 1, p.Name + "/" + count.Value)))), "#app");

        people.Value = [new(1, "A"), new(2, "B")];
        Assert.Equal("<ul><li>A/2</li><li>B/2</li><!----></ul>", Dom.Query("ul", _ => true)!.ToHtml());
        people.Value = [new(1, "c"), new(2, "d")];
        Assert.Equal("<ul><li>c/2</li><li>d/2</li><!----></ul>", Dom.Query("ul", _ => true)!.ToHtml());
    }

    [Fact]
    public void A_row_shows_its_new_item_when_an_unrelated_computed_settles_in_the_same_batch()
    {
        var people = new Signal<IReadOnlyList<Person>>([new(1, "a")]);
        var n = new Signal<int>(1);
        var positive = new Computed<bool>(() => n.Value > 0);
        App.Mount(new Host(() => Ul(TemplateRuntime.Rows<Person, int>(() => people.Value, p => p.Id, PersonRow, 1, null,
            (row, p) => row.Text(0, 1, p.Name + "/" + (positive.Value ? "yes" : "no"))))), "#app");

        Scheduler.Batch(() =>
        {
            n.Value = 2;
            people.Value = [new(1, "A")];
        });
        Assert.Equal("<ul><li>A/yes</li><!----></ul>", Dom.Query("ul", _ => true)!.ToHtml());
    }
}
