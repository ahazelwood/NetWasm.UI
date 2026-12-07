using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class IntervalTests : RendererTest
{
    private readonly FakeClock clock = new();

    public IntervalTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        base.Dispose();
    }

    [Fact]
    public void Ticks_update_the_dom_until_the_component_is_removed()
    {
        App.Mount(new Lambda(() =>
        {
            var count = new Signal<int>(0);
            SetInterval(() => count.Value++, 1000);
            return Div(Text(() => $"Count value is {count.Value}"));
        }), "#app");
        Assert.Equal("<div>Count value is 0</div>", Dom.Html);

        clock.Advance(999);
        Assert.Equal("<div>Count value is 0</div>", Dom.Html);
        clock.Advance(1001);
        Assert.Equal("<div>Count value is 2</div>", Dom.Html);

        App.Unmount();
        clock.Advance(1000);
        Assert.Equal(0, clock.Pending);
    }

    [Fact]
    public void Disposing_the_handle_stops_the_timer()
    {
        var ticks = 0;
        IDisposable timer = null!;
        App.Mount(new Lambda(() =>
        {
            timer = SetInterval(() => ticks++, 10);
            return P("x");
        }), "#app");

        clock.Advance(10);
        timer.Dispose();
        clock.Advance(100);

        Assert.Equal(1, ticks);
        Assert.Equal(0, clock.Pending);
    }

    [Fact]
    public void Tick_errors_go_to_the_nearest_error_boundary()
    {
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () =>
            {
                SetInterval(() => throw new InvalidOperationException("tick"), 10);
                return Span("ok");
            },
            e => P("Error: " + e.Message)))), "#app");

        clock.Advance(10);

        Assert.Equal("<div><p>Error: tick</p><!----></div>", Dom.Html);
        Assert.Equal(0, clock.Pending);
    }

    [Fact]
    public void Invalid_arguments_and_missing_owner_are_rejected()
    {
        Assert.Throws<InvalidOperationException>(() => SetInterval(() => { }, 10));
        App.Mount(new Lambda(() =>
        {
            Assert.Throws<ArgumentNullException>(() => SetInterval(null!, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => SetInterval(() => { }, 0));
            return P("x");
        }), "#app");
        Assert.Equal(0, clock.Pending);
    }
}
