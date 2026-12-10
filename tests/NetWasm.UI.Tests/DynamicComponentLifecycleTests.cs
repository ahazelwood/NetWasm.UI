using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>Html.DynamicComponent</c> over its lifetime: switching, switching back, the region going away while a component
/// shows, re-entrant changes from a cleanup, and a component that throws while it builds.
/// </summary>
public class DynamicComponentLifecycleTests : RendererTest
{
    private readonly List<string> log = new();

    // A component that logs its build and its cleanup, and runs an effect on `tick` while it's shown.
    private sealed class Logged : Component
    {
        private readonly string name;
        private readonly List<string> log;
        private readonly IReadOnlySignal<int>? tick;

        public Logged(string name, List<string> log, IReadOnlySignal<int>? tick = null)
        {
            this.name = name;
            this.log = log;
            this.tick = tick;
        }

        protected override Node Build()
        {
            log.Add("build " + name);
            OnCleanup(() => log.Add("cleanup " + name));
            if (tick is not null)
            {
                _ = new Effect(() => log.Add(name + " sees " + tick.Value));
            }

            return P(name);
        }
    }

    [Fact]
    public void Switching_disposes_the_old_component_first_and_switching_back_builds_a_new_one()
    {
        var choice = new Signal<string>("a");
        var tick = new Signal<int>(0);
        App.Mount(new Lambda(() => Div(DynamicComponent(() =>
        {
            var name = choice.Value;
            return () => new Logged(name, log, tick);
        }))), "#app");
        Assert.Equal(new[] { "build a", "a sees 0" }, log);

        log.Clear();
        choice.Value = "b";
        Assert.Equal(new[] { "cleanup a", "build b", "b sees 0" }, log);
        Assert.Equal("<div><p>b</p><!----></div>", Dom.Html);

        // A's effect is gone: only B follows the signal.
        log.Clear();
        tick.Value = 1;
        Assert.Equal(new[] { "b sees 1" }, log);

        log.Clear();
        choice.Value = "a";
        Assert.Equal(new[] { "cleanup b", "build a", "a sees 1" }, log);
        Assert.Equal("<div><p>a</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void Removing_the_region_disposes_the_shown_component_once_and_later_changes_do_nothing()
    {
        var shown = new Signal<bool>(true);
        var choice = new Signal<string>("a");
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () => Span(DynamicComponent(() =>
        {
            var name = choice.Value;
            return () => new Logged(name, log);
        }))))), "#app");

        shown.Value = false;
        Assert.Equal(new[] { "build a", "cleanup a" }, log);
        Assert.DoesNotContain("<p>", Dom.Html);

        // The region's effect went with it: a new choice builds nothing.
        choice.Value = "b";
        Assert.Equal(new[] { "build a", "cleanup a" }, log);

        shown.Value = true;
        Assert.Equal(new[] { "build a", "cleanup a", "build b" }, log);

        App.Unmount();
        Assert.Equal(new[] { "build a", "cleanup a", "build b", "cleanup b" }, log);
    }

    [Fact]
    public void A_null_factory_after_a_component_removes_it_and_a_new_one_shows_again()
    {
        var choice = new Signal<string?>("a");
        App.Mount(new Lambda(() => Div(DynamicComponent(() =>
        {
            var name = choice.Value;
            return name is null ? null : () => new Logged(name, log);
        }))), "#app");

        choice.Value = null;
        Assert.Equal("<div><!----></div>", Dom.Html);
        choice.Value = null;   // still nothing, nothing rebuilt
        choice.Value = "a";
        Assert.Equal("<div><p>a</p><!----></div>", Dom.Html);
        Assert.Equal(new[] { "build a", "cleanup a", "build a" }, log);
    }

    [Fact]
    public void A_cleanup_that_changes_the_choice_while_switching_settles_on_the_latest_choice()
    {
        var choice = new Signal<string>("a");
        App.Mount(new Lambda(() => Div(DynamicComponent(() =>
        {
            var name = choice.Value;
            return () => new Lambda(() =>
            {
                log.Add("build " + name);
                OnCleanup(() =>
                {
                    log.Add("cleanup " + name);
                    if (name == "a")
                    {
                        choice.Value = "c";   // written while the region switches from A to B
                    }
                });
                return P(name);
            });
        }))), "#app");

        choice.Value = "b";

        Assert.Equal(new[] { "build a", "cleanup a", "build b", "cleanup b", "build c" }, log);
        Assert.Equal("<div><p>c</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void A_component_that_throws_while_building_goes_to_the_boundary_and_what_it_made_is_disposed()
    {
        var choice = new Signal<string>("ok");
        var tick = new Signal<int>(0);
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Span(DynamicComponent(() =>
            {
                var name = choice.Value;
                return () => name == "ok"
                    ? new Logged(name, log)
                    : new Lambda(() =>
                    {
                        OnCleanup(() => log.Add("cleanup broken"));
                        _ = new Effect(() => log.Add("broken sees " + tick.Value));
                        throw new InvalidOperationException("broken");
                    });
            })),
            e => P("Error: " + e.Message)))), "#app");

        choice.Value = "broken";

        Assert.Equal("<div><p>Error: broken</p><!----></div>", Dom.Html);
        Assert.Contains("cleanup broken", log);

        // The half-built component's effect does not outlive it.
        log.Clear();
        tick.Value = 1;
        Assert.Empty(log);
    }

    [Fact]
    public void A_component_that_throws_with_no_boundary_is_disposed_when_the_choice_moves_on()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        try
        {
            var choice = new Signal<string>("ok");
            var tick = new Signal<int>(0);
            App.Mount(new Lambda(() => Div(DynamicComponent(() =>
            {
                var name = choice.Value;
                return () => name == "broken"
                    ? new Lambda(() =>
                    {
                        OnCleanup(() => log.Add("cleanup broken"));
                        _ = new Effect(() => log.Add("broken sees " + tick.Value));
                        throw new InvalidOperationException("broken");
                    })
                    : new Logged(name, log);
            }))), "#app");

            // Shown after the mount, so the error has no boundary and goes to App.OnError.
            choice.Value = "broken";
            Assert.Single(errors);

            choice.Value = "fine";
            Assert.Equal("<div><p>fine</p><!----></div>", Dom.Html);
            Assert.Contains("cleanup broken", log);

            log.Clear();
            tick.Value = 1;
            Assert.Empty(log);   // the half-built component's effect went with it
        }
        finally
        {
            App.OnError = null;
        }
    }

    // A component that puts its Attributes on its root element.
    private sealed class Splatted : Component
    {
        protected override Node Build() => El("p", Attributes);
    }

    [Fact]
    public void Attributes_the_factory_sets_come_first_and_the_tags_win()
    {
        App.Mount(new Lambda(() => Div(DynamicComponent(
            () => () => new Splatted { Attributes = new Content[] { Class("own"), Attr("title", "own"), Attr("data-own", "1") } },
            Attr("title", "given"),
            Attr("data-given", "1")))), "#app");

        var p = Dom.Query("p")!;
        Assert.Equal("own", p.Attributes["class"]);
        Assert.Equal("given", p.Attributes["title"]);   // set by both: the tag's comes last
        Assert.Equal("1", p.Attributes["data-own"]);
        Assert.Equal("1", p.Attributes["data-given"]);
    }
}
