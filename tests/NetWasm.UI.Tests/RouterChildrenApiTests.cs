using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Which <c>Routes</c> overloads render declared children, and the public pieces (<see cref="Route.Children"/>,
/// <see cref="RouteOutlet.Attached"/>) that let a custom outlet do the same.
/// </summary>
public class RouterChildrenApiTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterChildrenApiTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    // Renders the declared children of the route whose page it's in, the way Routes() does, from public members only.
    // The tests see the library's internals, so overrides here say "protected internal"; in an app they're
    // "protected override".
    private sealed class ChildrenOutlet : RouteOutlet
    {
        private Route? parent;

        public int Attaches { get; private set; }

        protected internal override void Attached()
        {
            Attaches++;
            parent = Outer?.ShownRoute is { Children: not null } shown
                ? shown
                : throw new InvalidOperationException("Not in the page of a route with children.");
        }

        protected internal override IReadOnlyList<Route> GetRoutes() => parent!.Children!;

        protected internal override Node? BuildPage(Route? route, RouteParams parameters) =>
            Section(Class("child"), route is not null ? route.Render(parameters) : P("No such child"));
    }

    private static Route Settings(Func<Node> layout) => Route("/settings", layout, children:
    [
        Route("/", () => P("Overview")),
        Route("/profile", () => P("Profile")),
    ]);

    // --- Routes overloads: a passed array is always the table ---

    [Fact]
    public void An_empty_array_with_not_found_is_an_empty_table_inside_a_route_with_children()
    {
        var settings = Settings(() => Div(Routes(() => P("Empty table"), Array.Empty<Route>())));
        App.Mount(new Lambda(() => Div(Routes(settings))), "#app");

        router.Navigate("/settings");
        Assert.Contains("<p>Empty table</p>", Dom.Html);
        Assert.DoesNotContain("Overview", Dom.Html);
    }

    [Fact]
    public void An_empty_array_is_an_empty_table_inside_a_route_with_children()
    {
        var settings = Settings(() => Div(Id("layout"), Routes(Array.Empty<Route>())));
        App.Mount(new Lambda(() => Div(Routes(settings))), "#app");

        router.Navigate("/settings");
        Assert.Contains("<div id=\"layout\">", Dom.Html);
        Assert.DoesNotContain("Overview", Dom.Html);
    }

    [Fact]
    public void An_empty_array_outside_any_route_shows_the_not_found_page()
    {
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Array.Empty<Route>()))), "#app");

        Assert.Contains("<p>404</p>", Dom.Html);
    }

    [Fact]
    public void An_empty_array_from_a_config_list_does_not_throw()
    {
        var fromConfig = new List<Route>();
        App.Mount(new Lambda(() => Div(Id("root"), Routes(fromConfig.ToArray()))), "#app");

        Assert.Contains("<div id=\"root\">", Dom.Html);
    }

    [Fact]
    public void Only_a_not_found_function_renders_the_declared_children()
    {
        Func<Node> notFound = () => P("No such setting");
        var settings = Settings(() => Div(Routes(notFound)));
        App.Mount(new Lambda(() => Div(Routes(settings))), "#app");

        router.Navigate("/settings/profile");
        Assert.Contains("<p>Profile</p>", Dom.Html);
        router.Navigate("/settings/nope");
        Assert.Contains("<p>No such setting</p>", Dom.Html);
    }

    [Fact]
    public void A_null_not_found_renders_the_declared_children_and_nothing_for_an_unknown_one()
    {
        var settings = Settings(() => Div(Id("layout"), Routes((Func<Node>?)null)));
        App.Mount(new Lambda(() => Div(Routes(settings))), "#app");

        router.Navigate("/settings");
        Assert.Contains("<p>Overview</p>", Dom.Html);
        router.Navigate("/settings/nope");
        Assert.DoesNotContain("<p>", Dom.Html);
    }

    [Fact]
    public void Only_a_not_found_function_outside_a_route_with_children_throws()
    {
        Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(Routes(() => P("404")))), "#app"));
    }

    // --- Route.Children ---

    [Fact]
    public void Children_lists_the_declared_routes_in_order()
    {
        var overview = Route("/", () => P("Overview"));
        var profile = Route("/profile", p => P("Profile"));
        var settings = Route("/settings", () => Div(), children: [overview, profile]);
        var accountProfile = Route("/profile", p => P("Profile")); // a route has one parent
        var viaCtor = new Route("/account", _ => Div(), children: [accountProfile]);

        Assert.Equal(new[] { overview, profile }, settings.Children);
        Assert.Equal(new[] { accountProfile }, viaCtor.Children);
    }

    [Fact]
    public void Children_is_null_for_a_route_without_children()
    {
        Assert.Null(Route("/", () => P("Home")).Children);
        Assert.Null(new Route("/", _ => P("Home")).Children);
        Assert.Null(Route("/", () => P("Home"), title: "Home").Children);
    }

    [Fact]
    public void An_empty_children_list_is_a_prefix_with_no_children()
    {
        var settings = Route("/settings", () => Div(), children: []);

        Assert.Empty(settings.Children!);
        Assert.Equal("/settings/*", settings.Pattern.Pattern);
    }

    // --- A custom outlet rendering declared children ---

    [Fact]
    public void A_custom_outlet_renders_declared_children_through_Children_and_Attached()
    {
        var outlet = new ChildrenOutlet();
        var layoutBuilds = 0;
        var settings = Settings(() =>
        {
            layoutBuilds++;
            return Div(Id("layout"), outlet);
        });
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Route("/", () => H1("Home")), settings))), "#app");

        router.Navigate("/settings");
        Assert.Contains("<section class=\"child\"><p>Overview</p></section>", Dom.Html);
        router.Navigate("/settings/profile");
        Assert.Contains("<section class=\"child\"><p>Profile</p></section>", Dom.Html);
        router.Navigate("/settings/nope");
        Assert.Contains("<p>No such child</p>", Dom.Html);
        Assert.Equal(1, layoutBuilds);
        Assert.Equal(1, outlet.Attaches);
        Assert.Same(settings, outlet.Outer!.ShownRoute);
    }

    [Fact]
    public void Attached_runs_again_each_time_the_outlet_is_shown_again()
    {
        var outlet = new ChildrenOutlet();
        var settings = Settings(() => Div(outlet));
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), settings))), "#app");

        router.Navigate("/settings");
        router.Navigate("/");
        router.Navigate("/settings/profile");

        Assert.Equal(2, outlet.Attaches);
        Assert.Contains("<p>Profile</p>", Dom.Html);
    }

    [Fact]
    public void A_custom_outlet_can_throw_from_Attached_where_it_cannot_be_shown()
    {
        var error = Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(new ChildrenOutlet())), "#app"));

        Assert.Equal("Not in the page of a route with children.", error.Message);
    }
}
