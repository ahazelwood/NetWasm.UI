using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

public class AfterTests : RendererTest
{
    private readonly FakeClock clock = new();

    public AfterTests() => Timers.Schedule = clock.Schedule;

    public override void Dispose()
    {
        Timers.Reset();
        ErrorHandling.Reset();
        base.Dispose();
    }

    [Fact]
    public void Runs_once_after_the_delay_as_a_batched_update()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var renders = 0;
        App.Mount(new Lambda(() =>
        {
            After(500, () =>
            {
                a.Value = 1;
                b.Value = 2;
            });
            return P(Text(() =>
            {
                renders++;
                return $"{a.Value}+{b.Value}";
            }));
        }), "#app");

        clock.Advance(499);
        Assert.Equal("<p>0+0</p>", Dom.Html);

        clock.Advance(1);
        Assert.Equal("<p>1+2</p>", Dom.Html);
        Assert.Equal(2, renders);

        clock.Advance(10_000);
        Assert.Equal(2, renders);
    }

    [Fact]
    public void Disposing_the_handle_cancels_it()
    {
        var fired = false;
        App.Mount(new Lambda(() =>
        {
            After(100, () => fired = true).Dispose();
            return P("x");
        }), "#app");

        clock.Advance(1000);

        Assert.False(fired);
    }

    [Fact]
    public void Removing_the_component_cancels_a_timer_started_while_building()
    {
        var shown = new Signal<bool>(true);
        var fired = false;
        App.Mount(new Lambda(() => Div(new Show(() => shown.Value, () => Div(new Lambda(() =>
        {
            After(100, () => fired = true);
            return P("x");
        }))))), "#app");

        shown.Value = false;
        clock.Advance(1000);

        Assert.False(fired);
    }

    [Fact]
    public void Removing_the_component_skips_a_timer_started_from_its_event_handler()
    {
        var shown = new Signal<bool>(true);
        var fired = false;
        App.Mount(new Lambda(() => Div(new Show(() => shown.Value, () => Div(new Lambda(() =>
            Button("hover", OnClick(_ => After(100, () => fired = true)))))))), "#app");

        Fire(Dom.Query("button")!, "click");
        shown.Value = false;
        clock.Advance(1000);

        Assert.False(fired);
    }

    [Fact]
    public void An_effect_rerun_cancels_the_timer_of_the_previous_run()
    {
        var delay = new Signal<int>(100);
        var fired = new List<int>();
        App.Mount(new Lambda(() =>
        {
            _ = new Effect(() =>
            {
                var ms = delay.Value;
                After(ms, () => fired.Add(ms));
            });
            return P("x");
        }), "#app");

        clock.Advance(50);
        delay.Value = 200;
        clock.Advance(1000);

        Assert.Equal([200], fired);
    }

    [Fact]
    public void Can_be_restarted_from_event_handlers_like_a_hover_delay()
    {
        var open = new Signal<bool>(false);
        App.Mount(new Lambda(() =>
        {
            IDisposable? pending = null;
            return Div(
                Button("trigger",
                    On("pointerenter", e =>
                    {
                        if (e.PointerType == "touch")
                        {
                            return;
                        }

                        pending?.Dispose();
                        pending = After(700, () => open.Value = true);
                    }),
                    On("pointerleave", _ =>
                    {
                        pending?.Dispose();
                        open.Value = false;
                    })),
                Span(Text(() => open.Value ? "open" : "closed")));
        }), "#app");
        var button = Dom.Query("button")!;

        Fire(button, new DomEvent("pointerenter") { PointerType = "mouse" });
        clock.Advance(500);
        Fire(button, new DomEvent("pointerleave") { PointerType = "mouse" });
        clock.Advance(500);
        Assert.Contains("closed", Dom.Html);

        Fire(button, new DomEvent("pointerenter") { PointerType = "touch" });
        clock.Advance(1000);
        Assert.Contains("closed", Dom.Html);

        Fire(button, new DomEvent("pointerenter") { PointerType = "pen" });
        clock.Advance(700);
        Assert.Contains("open", Dom.Html);
    }

    [Fact]
    public void Callback_errors_go_to_the_nearest_error_boundary()
    {
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Button("go", OnClick(_ => After(10, () => throw new InvalidOperationException("late")))),
            e => P("Error: " + e.Message)))), "#app");

        Fire(Dom.Query("button")!, "click");
        clock.Advance(10);

        Assert.Equal("<div><p>Error: late</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void Works_without_an_owner_and_rejects_invalid_arguments()
    {
        var fired = 0;
        After(0, () => fired++);
        Assert.Equal(0, fired);
        clock.Advance(1);
        Assert.Equal(1, fired);

        Assert.Throws<ArgumentNullException>(() => After(10, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => After(-1, () => { }));
    }
}
