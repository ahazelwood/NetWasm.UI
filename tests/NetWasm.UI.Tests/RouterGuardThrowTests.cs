using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A guard that throws drops the navigation. On a back or forward step the browser has already moved the URL, so
/// it must come back to the page still shown, just as it does when a guard refuses.
/// </summary>
public class RouterGuardThrowTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private readonly List<string> errors = new();

    public RouterGuardThrowTests()
    {
        router = Router.Install(history);
        App.OnError = e => errors.Add(e.Message);
    }

    public override void Dispose()
    {
        App.OnError = null;
        Router.Reset();
        base.Dispose();
    }

    private int Position => ((IBrowserHistory)history).Position;

    /// <summary>"/edit" runs <paramref name="onTraverse"/> when back or forward leaves it, and allows anything else.</summary>
    private void Mount(Func<NavigationRequest, ValueTask<bool>> onTraverse) =>
        App.Mount(new Lambda(() => Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home")),
            Route("/a", () => H1("A")),
            Route("/other", () => H1("Other")),
            Route("/edit", () =>
            {
                router.BeforeLeave(nav => nav.Kind == NavigationKind.Traverse ? onTraverse(nav) : new ValueTask<bool>(true));
                return H1("Edit");
            })))), "#app");

    private void AssertOnEdit(int position)
    {
        Assert.Equal("/edit", history.Path);
        Assert.Equal(position, Position);
        Assert.Equal("/edit", router.Path.Value);
        Assert.Contains("<h1>Edit</h1>", Dom.Html);
    }

    [Fact]
    public void A_guard_that_throws_on_back_puts_the_url_back_and_still_throws()
    {
        Mount(_ => throw new InvalidOperationException("back guard"));
        router.Navigate("/edit");

        var ex = Assert.Throws<InvalidOperationException>(() => history.Back());

        Assert.Equal("back guard", ex.Message);
        AssertOnEdit(1);

        history.Forward();                                      // the history is intact: nothing past /edit
        AssertOnEdit(1);
    }

    [Fact]
    public void A_guard_that_throws_on_forward_puts_the_url_back_and_still_throws()
    {
        Mount(_ => throw new InvalidOperationException("forward guard"));
        router.Navigate("/edit");
        router.Navigate("/a");
        history.Back();                                         // /a has no guard: back to /edit
        AssertOnEdit(1);

        var ex = Assert.Throws<InvalidOperationException>(() => history.Forward());

        Assert.Equal("forward guard", ex.Message);
        AssertOnEdit(1);
    }

    [Fact]
    public void A_guard_whose_completed_result_is_a_fault_on_back_puts_the_url_back()
    {
        Mount(_ => new ValueTask<bool>(Task.FromException<bool>(new InvalidOperationException("faulted"))));
        router.Navigate("/edit");

        Assert.Throws<InvalidOperationException>(() => history.Back());

        AssertOnEdit(1);
    }

    [Fact]
    public void A_guard_that_throws_on_a_link_leaves_the_history_as_it_was()
    {
        Mount(_ => new ValueTask<bool>(true));
        router.Navigate("/edit");
        router.BeforeNavigate(nav => nav.To == "/a" ? throw new InvalidOperationException("push guard") : new ValueTask<bool>(true));

        var ex = Assert.Throws<InvalidOperationException>(() => router.Navigate("/a"));

        Assert.Equal("push guard", ex.Message);
        AssertOnEdit(1);
        history.Back();                                         // no entry was added or replaced
        Assert.Equal("/", router.Path.Value);
        Assert.Equal(0, Position);
    }

    [Fact]
    public void An_async_guard_that_faults_on_back_puts_the_url_back_and_reports_the_error()
    {
        var answer = new TaskCompletionSource<bool>();
        Mount(_ => new ValueTask<bool>(answer.Task));
        router.Navigate("/edit");
        history.Back();
        Assert.Equal("/", history.Path);                        // the browser has moved; the app waits

        answer.SetException(new InvalidOperationException("async guard"));

        Assert.Equal(["async guard"], errors);
        AssertOnEdit(1);
    }

    [Fact]
    public void An_async_guard_that_cancels_itself_on_back_puts_the_url_back_quietly()
    {
        var answer = new TaskCompletionSource<bool>();
        Mount(_ => new ValueTask<bool>(answer.Task));
        router.Navigate("/edit");
        history.Back();

        answer.SetCanceled();                                   // the guard's own dialog was dismissed, say

        Assert.Empty(errors);
        AssertOnEdit(1);
    }

    [Fact]
    public void An_async_guard_that_faults_after_a_newer_link_replaced_its_step_changes_nothing()
    {
        var answer = new TaskCompletionSource<bool>();
        Mount(_ => new ValueTask<bool>(answer.Task));
        router.Navigate("/edit");
        history.Back();

        router.Navigate("/other");                              // replaces the waiting back step
        answer.SetException(new InvalidOperationException("late"));

        Assert.Empty(errors);                                   // the dropped step's fault is not reported
        Assert.Equal("/other", history.Path);
        Assert.Equal("/other", router.Path.Value);
        Assert.Equal(1, Position);
        Assert.Contains("<h1>Other</h1>", Dom.Html);
    }

    [Fact]
    public void A_newer_back_step_whose_guard_faults_steps_forward_over_both()
    {
        var first = new TaskCompletionSource<bool>();
        var second = new TaskCompletionSource<bool>();
        var answers = new Queue<TaskCompletionSource<bool>>([first, second]);
        Mount(_ => new ValueTask<bool>(answers.Dequeue().Task));
        router.Navigate("/a");
        router.Navigate("/edit");
        history.Back();                                         // to /a: waits on the first answer
        history.Back();                                         // to "/": replaces it, waits on the second

        second.SetException(new InvalidOperationException("second"));

        Assert.Equal(["second"], errors);
        AssertOnEdit(2);
        first.SetResult(true);                                  // the replaced step's late answer
        AssertOnEdit(2);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
