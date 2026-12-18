using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Constructed by the generated AddSingleton interceptor; counts instances and disposals.</summary>
internal sealed class CartStore : IDisposable
{
    public static int Created;

    public CartStore(IGreetings greetings)
    {
        Created++;
        Greeting = greetings.Hello;
    }

    public string Greeting { get; }

    public Signal<int> Items { get; } = new(0);

    public int Disposals { get; private set; }

    public void Dispose() => Disposals++;
}

public class NetWasmAppTests : RendererTest
{
    private const string Base = "http://localhost/";

    public NetWasmAppTests()
    {
        CartStore.Created = 0;
    }

    public override void Dispose()
    {
        NetWasmApplication.ForgetRunning();
        Router.Reset();
        base.Dispose();
    }

    private sealed class Tracked : IDisposable
    {
        public int Disposals { get; private set; }

        public void Dispose() => Disposals++;
    }

    private sealed class Greetings(string hello) : IGreetings
    {
        public string Hello => hello;

        public Signal<int> Count { get; } = new(1);
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed class Root : Component
    {
        protected override Node Build() => P("root");
    }

    [Fact]
    public void Build_freezes_registration_without_starting()
    {
        var starts = 0;
        var builder = new NetWasmAppBuilder("http://localhost/shop");
        var services = builder.Services;
        builder.OnStart(() => starts++);

        var app = builder.Build();

        Assert.Equal("http://localhost/shop/", builder.BaseUri);
        Assert.Equal(builder.BaseUri, services.BaseUri);
        Assert.False(app.IsRunning);
        Assert.Equal(0, starts);
        Assert.Equal(string.Empty, Dom.Html);
        Assert.Throws<InvalidOperationException>(() => services.Add(new Tracked()));
        Assert.Throws<InvalidOperationException>(() => services.AddSingleton(() => new Tracked()));
        Assert.Throws<InvalidOperationException>(() => builder.OnStart(() => { }));
        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void First_mount_starts_once_and_stop_runs_callbacks_in_reverse()
    {
        var log = new List<string>();
        var app = new NetWasmAppBuilder(Base)
            .OnStart(() => log.Add("start1"))
            .OnStart(() => log.Add("start2"))
            .OnStop(() => log.Add("stop1"))
            .OnStop(() => log.Add("stop2"))
            .Build();

        app.Mount(new Lambda(() =>
        {
            log.Add("render");
            return P("a");
        }));
        app.Mount<Root>("#second");
        Assert.True(app.IsRunning);
        app.Stop();
        app.Stop();

        Assert.Equal(new[] { "start1", "start2", "render", "stop2", "stop1" }, log);
        Assert.False(app.IsRunning);
        Assert.Equal(string.Empty, Dom.Html);
    }

    [Fact]
    public void Two_roots_and_navigation_share_one_lazy_singleton_and_another_app_gets_a_new_one()
    {
        var history = new MemoryHistory("/");
        var builder = new NetWasmAppBuilder(Base);
        builder.Services.Add<IGreetings>(new Greetings("Hej")).AddSingleton<CartStore>();
        builder.OnStart(() => Router.Install(history)).OnStop(Router.Reset);
        var app = builder.Build();
        var seen = new List<CartStore>();

        Assert.Equal(0, CartStore.Created);
        app.Mount(new Lambda(() => Div(Routes(
            () => P("404"),
            Route("/", () => P("home")),
            Route("/cart", () =>
            {
                var cart = Inject<CartStore>();
                seen.Add(cart);
                return P(Text(() => $"{cart.Greeting} {cart.Items.Value}"));
            })))));
        Assert.Equal(0, CartStore.Created);

        app.Mount(new Lambda(() =>
        {
            var cart = Inject<CartStore>();
            seen.Add(cart);
            return Span(Text(() => cart.Items.Value.ToString()));
        }), "#badge");
        seen[0].Items.Value = 2;
        Router.Current!.Navigate("/cart");

        Assert.Equal(1, CartStore.Created);
        Assert.Equal("<div><p>Hej 2</p><!----></div><span>2</span>", Dom.Html);
        Assert.Same(seen[0], seen[1]);

        app.Stop();
        Assert.Equal(1, seen[0].Disposals);
        Assert.Null(Router.Current);

        var next = new NetWasmAppBuilder(Base);
        next.Services.Add<IGreetings>(new Greetings("Hi")).AddSingleton<CartStore>();
        var other = next.Build().Mount(new Lambda(() => P(Inject<CartStore>().Greeting)));

        Assert.Equal(2, CartStore.Created);
        Assert.Equal("<p>Hi</p>", Dom.Html);
        other.Stop();
        Assert.Equal(1, seen[0].Disposals);
    }

    [Fact]
    public void A_subtree_override_does_not_leak_into_singleton_construction()
    {
        var builder = new NetWasmAppBuilder(Base);
        builder.Services.Add<IGreetings>(new Greetings("app")).AddSingleton<CartStore>();
        string? greeting = null;

        builder.Build().Mount(new Lambda(() => Div(
            Provide(new Services().Add<IGreetings>(new Greetings("subtree")), () =>
            {
                greeting = Inject<CartStore>().Greeting;
                return P(Inject<IGreetings>().Hello);
            }))));

        Assert.Equal("app", greeting);
        Assert.Equal("<div><p>subtree</p></div>", Dom.Html);
    }

    [Fact]
    public void Owned_singletons_are_disposed_exactly_once_and_borrowed_ones_never()
    {
        var borrowed = new Tracked();
        Tracked? owned = null;
        var builder = new NetWasmAppBuilder(Base);
        builder.Services.Add<IDisposable>(borrowed).AddSingleton(() => owned = new Tracked());
        var app = builder.Build().Mount(new Lambda(() =>
        {
            Inject<Tracked>();
            return P("x");
        }));

        App.Unmount();
        Assert.Equal(0, owned!.Disposals);

        app.Stop();
        app.Stop();

        Assert.Equal(1, owned.Disposals);
        Assert.Equal(0, borrowed.Disposals);
    }

    [Fact]
    public void Singletons_that_were_never_injected_are_not_created()
    {
        var builder = new NetWasmAppBuilder(Base);
        builder.Services.Add<IGreetings>(new Greetings("Hej")).AddSingleton<CartStore>();

        builder.Build().Mount(new Root()).Stop();

        Assert.Equal(0, CartStore.Created);
    }

    [Fact]
    public void Mount_after_stop_and_a_competing_app_fail_clearly()
    {
        var first = new NetWasmAppBuilder(Base).Build().Mount(new Root());
        var second = new NetWasmAppBuilder(Base).Build();

        var competing = Assert.Throws<InvalidOperationException>(() => second.Mount(new Root()));
        Assert.Contains("Another NetWasmApplication is running", competing.Message);

        first.Stop();
        var stopped = Assert.Throws<InvalidOperationException>(() => first.Mount(new Root()));
        Assert.Contains("stopped", stopped.Message);

        second.Mount(new Root());
        Assert.True(second.IsRunning);
        second.Stop();
    }

    [Fact]
    public void A_stopped_app_that_never_started_cannot_start()
    {
        var starts = 0;
        var app = new NetWasmAppBuilder(Base).OnStart(() => starts++).Build();

        app.Stop();

        Assert.Throws<InvalidOperationException>(() => app.Mount(new Root()));
        Assert.Equal(0, starts);
    }

    [Fact]
    public void A_failed_mount_is_reported_and_stop_still_cleans_up()
    {
        Tracked? owned = null;
        var stops = 0;
        var builder = new NetWasmAppBuilder(Base).OnStop(() => stops++);
        builder.Services.AddSingleton(() => owned = new Tracked());
        var app = builder.Build();

        Assert.Throws<InvalidOperationException>(() => app.Mount(new Lambda(() =>
        {
            Inject<Tracked>();
            throw new InvalidOperationException("boom");
        })));
        Assert.True(app.IsRunning);

        app.Stop();

        Assert.Equal(1, stops);
        Assert.Equal(1, owned!.Disposals);
        new NetWasmAppBuilder(Base).Build().Mount(new Root()).Stop();
    }

    [Fact]
    public void A_failing_start_callback_stops_the_app_and_frees_the_instance()
    {
        Tracked? owned = null;
        var stops = 0;
        var builder = new NetWasmAppBuilder(Base).OnStop(() => stops++).OnStart(() =>
        {
            Inject<Tracked>();
            throw new InvalidOperationException("no host");
        });
        builder.Services.AddSingleton(() => owned = new Tracked());
        var app = builder.Build();
        App.Mount(new Root(), "#legacy");

        Assert.Throws<InvalidOperationException>(() => app.Mount(new Root()));

        Assert.False(app.IsRunning);
        Assert.Equal(1, stops);
        Assert.Equal(1, owned!.Disposals);
        Assert.Contains("root", Dom.Html); // a failed start mounted nothing, so it unmounts nothing
        App.Unmount();
        new NetWasmAppBuilder(Base).Build().Mount(new Root()).Stop();
    }

    [Fact]
    public void AddSingleton_without_the_generator_throws()
    {
        var services = new NetWasmAppBuilder(Base).Services;

        // A generic method group call is not an invocation the generator rewrites.
        Func<NetWasmAppServices> call = services.AddSingleton<Tracked>;

        var ex = Assert.Throws<InvalidOperationException>(() => call());
        Assert.Contains("source generator", ex.Message);
    }
}
