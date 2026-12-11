using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A timer or channel subscription an event handler starts belongs to the handler's component (or list row), as a
/// document listener does: a handler that hides its own branch keeps it, and it then runs in the component. One started
/// from <c>OnMount</c> belongs to the scope that called it.
/// </summary>
public class HandlerWorkLifetimeTests : RendererTest
{
    private static readonly Context<string> Theme = new("Theme", "light");

    private readonly Signal<bool> mounted = new(true);
    private readonly Signal<bool> editing = new(false);
    private readonly EventChannel<int> channel = new();
    private readonly FakeClock clock = new();
    private readonly List<string> seen = new();

    public HandlerWorkLifetimeTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        base.Dispose();
    }

    private void Click(int index = 0) => Fire(Dom.QueryAll("button")[index], "click");

    // A component (in a When, so it can go) providing "component", whose "Edit" button, in a branch providing "branch",
    // hides that branch and runs `start`.
    private void MountEditor(Action start, Func<BoundaryError, Node>? boundary = null)
    {
        Node Editor() => new Lambda(() =>
        {
            Provide(Theme, "component");
            return Div(When(() => !editing.Value, () => Provide(Theme, "branch", () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                start();
            })))));
        }).Render();

        App.Mount(new Lambda(() => Div(When(() => mounted.Value, () =>
            boundary is null ? Editor() : Div(ErrorBoundary(Editor, boundary))))), "#app");
    }

    // ---- timers ----

    [Fact]
    public void A_timer_a_handler_starts_while_hiding_its_own_branch_fires_in_its_component()
    {
        MountEditor(() => After(100, () => seen.Add("fired " + Use(Theme))));
        Click();

        clock.Advance(100);

        Assert.Equal(["fired component"], seen);
    }

    [Fact]
    public void A_timer_a_handler_starts_is_skipped_once_its_component_is_gone()
    {
        MountEditor(() => After(100, () => seen.Add("fired")));
        Click();

        mounted.Value = false;
        clock.Advance(100);

        Assert.Empty(seen);
    }

    [Fact]
    public void A_timer_started_by_a_timer_whose_branch_is_gone_also_belongs_to_the_component()
    {
        MountEditor(() => After(100, () => After(100, () => seen.Add("second " + Use(Theme)))));
        Click();

        clock.Advance(100);
        clock.Advance(100);
        Assert.Equal(["second component"], seen);

        // The second one, started and then left waiting when the component goes, is skipped.
        seen.Clear();
        editing.Value = false;
        Click();
        clock.Advance(100);
        mounted.Value = false;
        clock.Advance(100);
        Assert.Empty(seen);
    }

    [Fact]
    public void A_timer_whose_branch_is_gone_reports_its_error_to_the_boundary_around_its_component()
    {
        MountEditor(() => After(100, () => throw new InvalidOperationException("late")), e =>
        {
            seen.Add(e.Message);
            return P(e.Message);
        });
        Click();

        clock.Advance(100);

        Assert.Equal(["late"], seen);
        Assert.Contains("<p>late</p>", Dom.Html);
    }

    [Fact]
    public void A_timer_a_handler_starts_while_its_branch_stays_runs_in_that_branch()
    {
        App.Mount(new Lambda(() =>
        {
            Provide(Theme, "component");
            return Div(When(() => !editing.Value, () => Provide(Theme, "branch", () =>
                Button("go", OnClick(() => After(100, () => seen.Add(Use(Theme))))))));
        }), "#app");

        Click();
        clock.Advance(100);

        Assert.Equal(["branch"], seen);
    }

    [Fact]
    public void Disposing_a_timer_that_outlived_its_branch_still_cancels_it()
    {
        IDisposable? timer = null;
        MountEditor(() => timer = After(100, () => seen.Add("fired")));
        Click();

        Scheduler.Batch(() => timer!.Dispose());
        clock.Advance(100);

        Assert.Empty(seen);
    }

    [Fact]
    public void A_timer_a_handler_of_an_inner_component_starts_goes_with_that_component()
    {
        var inner = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => inner.Value, () => new Lambda(() => Div(When(() => !editing.Value,
            () => Button("edit", OnClick(() =>
            {
                editing.Value = true;
                After(100, () => seen.Add("fired"));
            }))))).Render()))), "#app");
        Click();

        inner.Value = false;
        clock.Advance(100);

        Assert.Empty(seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_timer_OnMount_starts_in_a_branch_goes_with_that_branch(bool hide)
    {
        App.Mount(new Lambda(() => Div(When(() => !editing.Value, () =>
        {
            OnMount(() => After(100, () => seen.Add("fired")));
            return Span("box");
        }))), "#app");

        editing.Value = hide;
        clock.Advance(100);

        Assert.Equal(hide ? [] : ["fired"], seen);
    }

    [Fact]
    public void In_a_list_row_a_timer_outlives_the_rows_branch_and_goes_with_the_row()
    {
        var items = new Signal<IReadOnlyList<int>>([1, 2]);
        var open = new Signal<int>(0);
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(When(() => open.Value != i, () => Button("edit " + i,
            OnClick(() =>
            {
                open.Value = i;
                After(100, () => seen.Add("row " + i));
            }))))))), "#app");

        Click(0);
        clock.Advance(100);
        Assert.Equal(["row 1"], seen);

        // Row 2 (now the only button) hides its branch and starts one, then goes before it fires.
        seen.Clear();
        Click(0);
        items.Value = [1];
        clock.Advance(100);
        Assert.Empty(seen);
    }

    [Fact]
    public void A_debounced_write_still_waiting_when_its_component_stays_but_its_input_goes_is_not_made()
    {
        // The pending write belongs to the input, not to the component: as before, it is dropped with the input's
        // branch even though timers a handler starts now belong to the component.
        var name = new Signal<string>("");
        App.Mount(new Lambda(() => Div(When(() => !editing.Value, () =>
            Input(Spread(Bind(name, new BindOptions { Debounce = 300 })))))), "#app");

        var input = Dom.Query("input")!;
        Fire(input, "input", "Ada");
        editing.Value = true;
        clock.Advance(300);

        Assert.Equal("", name.Value);
    }

    // ---- channel subscriptions ----

    [Fact]
    public void A_subscription_a_handler_makes_while_hiding_its_own_branch_receives_in_its_component()
    {
        MountEditor(() => channel.Subscribe(m => seen.Add(m + " " + Use(Theme))));
        Click();

        channel.Publish(1);

        Assert.Equal(["1 component"], seen);
        Assert.True(channel.HasSubscribers);
    }

    [Fact]
    public void A_subscription_a_handler_makes_ends_when_its_component_goes()
    {
        MountEditor(() => channel.Subscribe(m => seen.Add("got " + m)));
        Click();

        mounted.Value = false;
        channel.Publish(1);

        Assert.Empty(seen);
        Assert.False(channel.HasSubscribers);
    }

    [Fact]
    public void A_subscription_whose_branch_is_gone_reports_its_error_to_the_boundary_around_its_component()
    {
        MountEditor(() => channel.Subscribe(_ => throw new InvalidOperationException("bad message")), e =>
        {
            seen.Add(e.Message);
            return P(e.Message);
        });
        Click();

        channel.Publish(1);

        Assert.Equal(["bad message"], seen);
    }

    [Fact]
    public void A_subscription_a_handler_makes_while_its_branch_stays_runs_in_that_branch()
    {
        App.Mount(new Lambda(() =>
        {
            Provide(Theme, "component");
            return Div(When(() => !editing.Value, () => Provide(Theme, "branch", () =>
                Button("go", OnClick(() => channel.Subscribe(_ => seen.Add(Use(Theme))))))));
        }), "#app");

        Click();
        channel.Publish(1);
        editing.Value = true;
        channel.Publish(2);

        Assert.Equal(["branch", "component"], seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_subscription_OnMount_makes_in_a_branch_goes_with_that_branch(bool hide)
    {
        App.Mount(new Lambda(() => Div(When(() => !editing.Value, () =>
        {
            OnMount(() => channel.Subscribe(m => seen.Add("got " + m)));
            return Span("box");
        }))), "#app");

        editing.Value = hide;
        channel.Publish(1);

        Assert.Equal(hide ? [] : ["got 1"], seen);
        Assert.Equal(!hide, channel.HasSubscribers);
    }

    [Fact]
    public void A_subscription_a_timer_makes_after_its_branch_is_gone_belongs_to_the_component()
    {
        MountEditor(() => After(100, () => channel.Subscribe(m => seen.Add(m + " " + Use(Theme)))));
        Click();
        clock.Advance(100);

        channel.Publish(1);
        mounted.Value = false;
        channel.Publish(2);

        Assert.Equal(["1 component"], seen);
        Assert.False(channel.HasSubscribers);
    }

    [Fact]
    public void In_a_list_row_a_subscription_outlives_the_rows_branch_and_goes_with_the_row()
    {
        var items = new Signal<IReadOnlyList<int>>([1, 2]);
        var open = new Signal<int>(0);
        App.Mount(new Lambda(() => Ul(Each(items, i => i, i => Li(When(() => open.Value != i, () => Button("edit " + i,
            OnClick(() =>
            {
                open.Value = i;
                channel.Subscribe(m => seen.Add(i + ":" + m));
            }))))))), "#app");

        Click(0);
        channel.Publish(1);
        items.Value = [2];
        channel.Publish(2);

        Assert.Equal(["1:1"], seen);
        Assert.False(channel.HasSubscribers);
    }
}

/// <summary><see cref="Scope.LifetimeOwner"/> and <see cref="Scope.Live"/> on their own.</summary>
public class ScopeLifetimeTests
{
    [Fact]
    public void The_lifetime_owner_is_the_nearest_component_or_row_scope_from_this_one_up()
    {
        var root = new Scope((Scope?)null);
        var component = new Scope(root);
        component.OwnHandlerWork();
        var branch = new Scope(component);
        var row = Scope.ForRow(branch);
        var rowBranch = new Scope(row);

        Assert.Same(component, branch.LifetimeOwner);
        Assert.Same(component, component.LifetimeOwner);
        Assert.Same(row, rowBranch.LifetimeOwner);
        Assert.Same(row, row.LifetimeOwner);
    }

    [Fact]
    public void Without_a_component_or_row_scope_the_lifetime_owner_is_the_topmost()
    {
        var root = new Scope((Scope?)null);
        var branch = new Scope(new Scope(root));

        Assert.Same(root, branch.LifetimeOwner);
        Assert.Same(root, root.LifetimeOwner);
    }

    [Fact]
    public void A_row_scope_is_detached_from_its_list()
    {
        var list = new Scope((Scope?)null);
        var row = Scope.ForRow(list);

        list.Dispose();

        Assert.False(row.IsDisposed);
        Assert.Same(list, row.Parent);
    }

    [Fact]
    public void Live_is_the_scope_itself_or_its_nearest_ancestor_not_disposed()
    {
        var root = new Scope((Scope?)null);
        var middle = new Scope(root);
        var leaf = new Scope(middle);

        Assert.Same(leaf, leaf.Live);

        leaf.Dispose();
        Assert.Same(middle, leaf.Live);

        middle.Dispose();
        Assert.Same(root, leaf.Live);

        root.Dispose();
        Assert.Null(leaf.Live);
    }
}
