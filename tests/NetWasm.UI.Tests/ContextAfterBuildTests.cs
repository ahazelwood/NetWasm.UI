using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Context and services after build: <c>Use</c> and <c>Inject</c> in effects, reactive lambdas and event handlers,
/// <c>TryUse</c>, and <c>Provide</c> with a signal.
/// </summary>
public class ContextAfterBuildTests : RendererTest
{
    private static readonly Context<string> Theme = new("Theme", "light");
    private static readonly Context<string> User = new("User");
    private static readonly Context<int> Size = new("Size");

    private interface IApi
    {
        string Name { get; }
    }

    private sealed record Api(string Name) : IApi;

    [Fact]
    public void Use_works_in_reactive_text_and_attributes_created_while_building()
    {
        var flip = new Signal<bool>(false);
        App.Mount(new Lambda(() =>
        {
            Provide(User, "ada");
            return Div(
                Class(() => flip.Value ? Use(Theme) : "plain"),
                Text(() => flip.Value ? Use(User) : "-"));
        }), "#app");
        Assert.Equal("<div class=\"plain\">-</div>", Dom.Html);

        flip.Value = true;

        Assert.Equal("<div class=\"light\">ada</div>", Dom.Html);
    }

    [Fact]
    public void Use_in_an_effect_looks_from_the_scope_the_effect_was_created_in()
    {
        var tick = new Signal<int>(0);
        var seen = new List<string>();
        App.Mount(new Lambda(() =>
        {
            Provide(User, "outer");
            return Div(new Lambda(() =>
            {
                Provide(User, "inner");
                _ = new Effect(() =>
                {
                    _ = tick.Value;
                    seen.Add(Use(User));
                });
                return Span();
            }));
        }), "#app");

        tick.Value = 1;

        Assert.Equal(new[] { "inner", "inner" }, seen);
    }

    [Fact]
    public void Use_and_Inject_work_in_event_handlers()
    {
        string? used = null;
        string? injected = null;
        App.Mount(new Lambda(() =>
        {
            Provide(User, "bo");
            Provide(new Services().Add<IApi>(new Api("api")));
            return Button(OnClick(() =>
            {
                used = Use(User);
                injected = Inject<IApi>().Name;
            }));
        }), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("bo", used);
        Assert.Equal("api", injected);
    }

    [Fact]
    public void Use_works_in_OnMount()
    {
        string? used = null;
        App.Mount(new Lambda(() =>
        {
            Provide(User, "di");
            OnMount(() => used = Use(User));
            return Span();
        }), "#app");

        Assert.Equal("di", used);
    }

    [Fact]
    public void Inject_works_in_a_when_condition()
    {
        var on = new Signal<bool>(false);
        App.Mount(new Lambda(() =>
        {
            Provide(new Services().Add<IApi>(new Api("svc")));
            return Div(When(() => on.Value && Inject<IApi>().Name == "svc", () => Strong("yes")));
        }), "#app");

        on.Value = true;

        Assert.Equal("<div><strong>yes</strong><!----></div>", Dom.Html);
    }

    // Two siblings, each with its own Theme and IApi: A subscribes, B publishes. A's handler must resolve from A.
    private static Component Provider(string name, Func<Node> body) => new Lambda(() =>
    {
        Provide(Theme, name);
        Provide(new Services().Add<IApi>(new Api(name)));
        return body();
    });

    [Fact]
    public void A_channel_handler_resolves_from_the_subscriber_not_the_publisher()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                channel.Subscribe(_ => seen.Add(Use(Theme) + "/" + Inject<IApi>().Name));
                return Span();
            }),
            Provider("b", () => Button(OnClick(() => channel.Publish(1)))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal(new[] { "a/a" }, seen);
    }

    [Fact]
    public void A_callback_prop_resolves_from_the_component_that_invokes_it()
    {
        // As documented: a callback passed down from "a" and invoked from "b"'s click handler sees "b".
        string? seen = null;
        Action pick = () => seen = Use(Theme);
        App.Mount(Provider("a", () => Div(Provider("b", () => Button(OnClick(() => pick()))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("b", seen);
    }

    [Fact]
    public void A_channel_handler_subscribed_in_an_effect_resolves_from_the_effect_scope()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                _ = new Effect(() => channel.Subscribe(_ => seen.Add(Use(Theme))));
                return Span();
            }),
            Provider("b", () => Button(OnClick(() => channel.Publish(1)))))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal(new[] { "a" }, seen);
    }

    [Fact]
    public void A_channel_handler_resolves_from_the_subscriber_when_published_during_a_build()
    {
        var channel = new EventChannel<int>();
        var seen = new List<string>();
        App.Mount(new Lambda(() => Div(
            Provider("a", () =>
            {
                channel.Subscribe(_ => seen.Add(Use(Theme)));
                return Span();
            }),
            Provider("b", () =>
            {
                // Published while B builds: B's build scope must not leak into A's handler.
                channel.Publish(1);
                return Span();
            }))), "#app");

        Assert.Equal(new[] { "a" }, seen);
    }

    [Fact]
    public void A_channel_handler_subscribed_outside_any_scope_does_not_see_the_publisher_context()
    {
        var channel = new EventChannel<int>();
        bool? provided = null;
        string? theme = null;

        // A service-style subscription: made outside any scope, so it has no context of its own.
        using var subscription = channel.Subscribe(message => provided = TryUse(Theme, out theme));
        App.Mount(Provider("b", () => Button(OnClick(() => channel.Publish(1)))), "#app");

        Fire(Dom.Query("button")!, "click");

        // Nothing provided where it subscribed: the default, not the publisher's "b".
        Assert.False(provided);
        Assert.Equal("light", theme);
    }

    [Fact]
    public void Use_outside_any_scope_still_throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => User.Use());

        Assert.Contains("User", ex.Message);
    }

    [Fact]
    public void TryUse_tells_whether_a_value_was_provided_instead_of_throwing()
    {
        var found = new List<bool>();
        string? user = "x";
        string? theme = null;
        var size = -1;
        App.Mount(new Lambda(() =>
        {
            found.Add(TryUse(User, out user));
            found.Add(TryUse(Theme, out theme));
            found.Add(TryUse(Size, out size));
            return Span();
        }), "#app");

        Assert.Equal(new[] { false, false, false }, found);
        Assert.Null(user);
        Assert.Equal("light", theme);   // the context's default
        Assert.Equal(0, size);

        found.Clear();
        App.Mount(new Lambda(() =>
        {
            Provide(User, "cy");
            Provide(Size, 0);
            return new Lambda(() =>
            {
                found.Add(TryUse(User, out user));
                found.Add(TryUse(Size, out size));
                return Span();
            }).Render();
        }), "#app");

        Assert.Equal(new[] { true, true }, found);   // a provided 0 counts as provided
        Assert.Equal("cy", user);
        Assert.Equal(0, size);
    }

    [Fact]
    public void Provide_with_a_signal_lets_the_provider_replace_the_value()
    {
        var theme = new Signal<string>("dark");
        string? atBuild = null;
        App.Mount(new Lambda(() =>
        {
            Provide(Theme, theme);
            return Div(new Lambda(() =>
            {
                atBuild = Use(Theme);
                return P(Text(() => Use(Theme)));
            }));
        }), "#app");
        Assert.Equal("<div><p>dark</p></div>", Dom.Html);

        theme.Value = "high-contrast";

        Assert.Equal("<div><p>high-contrast</p></div>", Dom.Html);
        Assert.Equal("dark", atBuild);   // a Use while building takes the value at that moment
    }

    [Fact]
    public void A_scope_providing_a_signal_still_shadows_and_is_shadowed()
    {
        var outer = new Signal<string>("o");
        App.Mount(new Lambda(() =>
        {
            Provide(Theme, outer);
            return Div(
                new Lambda(() => Span(Text(() => Use(Theme)))),
                Provide(Theme, "fixed", () => Span(Text(() => Use(Theme)))));
        }), "#app");

        outer.Value = "o2";

        Assert.Equal("<div><span>o2</span><span>fixed</span></div>", Dom.Html);
    }

    [Fact]
    public void Provide_with_a_null_signal_throws()
    {
        var error = Assert.Throws<ArgumentNullException>(() => App.Mount(new Lambda(() =>
        {
            User.Provide((IReadOnlySignal<string>)null!);
            return Div();
        }), "#app"));

        Assert.Equal("value", error.ParamName);
    }
}
