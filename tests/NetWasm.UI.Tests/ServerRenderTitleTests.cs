using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A server render writes the title the page set (a route title or a <c>PageTitle</c>) into the page's
/// <c>&lt;title&gt;</c>, with the page's own title in <c>&lt;meta name="nwui-title"&gt;</c>: what prerender.mjs writes.
/// </summary>
public class ServerRenderTitleTests : IDisposable
{
    private const string Page = "<!doctype html><html><head><title>Shop</title></head><body><div id=\"app\"></div></body></html>";

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    public void Dispose() => TransferState.Reset();

    private static Component App(Func<CancellationToken, Task<string>>? loadUser = null) => new Lambda(() => Div(Routes(
        Route("/", () => H1("Home"), title: "Home"),
        Route("/users/{id}", p => Div(PageTitle("User " + p.Get("id")), P(p.Get("id"))), title: "User"),
        Route("/profile", () =>
        {
            var user = Resource.Create("user", loadUser ?? (_ => Task.FromResult("ada")), s => s, s => s);
            return Div(PageTitle(() => user.Latest is { } name ? "Profile of " + name : null), P(Text(() => user.Latest ?? "")));
        }),
        Route("/plain", () => H1("Plain")))));

    private static Task<ServerRenderResult> Render(string path, Func<CancellationToken, Task<string>>? loadUser = null) =>
        ServerRenderer.RenderAsync(() => App(loadUser), new ServerRenderOptions { Path = path });

    [Fact]
    public async Task A_route_title_replaces_the_page_title_and_keeps_it_in_the_meta()
    {
        var result = await Render("/");

        Assert.Equal("Home", result.Title);
        var page = ServerRenderer.InjectIntoPage(Page, result);
        Assert.StartsWith(
            "<!doctype html><html><head><title>Home</title><meta name=\"nwui-title\" content=\"Shop\"></head>" +
            "<body><div id=\"app\" " + ServerRenderer.HydrateAttribute + ">" + result.Html + "</div>",
            page);
    }

    [Fact]
    public async Task A_page_title_from_the_parameters_wins_over_the_route_title()
    {
        var result = await Render("/users/42");

        Assert.Equal("User 42", result.Title);
        Assert.StartsWith("<!doctype html><html><head><title>User 42</title><meta name=\"nwui-title\" content=\"Shop\"></head>", ServerRenderer.InjectIntoPage(Page, result));
    }

    [Fact]
    public async Task A_page_title_from_loaded_data_is_the_one_written()
    {
        var result = await Render("/profile", async ct =>
        {
            await Task.Yield();
            return "grace";
        });

        Assert.Equal("Profile of grace", result.Title);
        Assert.Contains("<title>Profile of grace</title>", ServerRenderer.InjectIntoPage(Page, result));
    }

    [Fact]
    public async Task Without_a_title_the_page_keeps_its_own()
    {
        var plain = await Render("/plain");
        var missing = await Render("/nowhere");

        Assert.Null(plain.Title);
        Assert.Null(missing.Title);
        var page = ServerRenderer.InjectIntoPage(Page, missing);
        Assert.StartsWith("<!doctype html><html><head><title>Shop</title></head>", page);
        Assert.DoesNotContain("nwui-title", page);
    }

    [Fact]
    public void The_title_is_written_as_text_and_the_own_title_as_an_attribute()
    {
        var result = new ServerRenderResult("<p>x</p>", null, timedOut: false, title: "<b>Tom</b> & \"Jerry\"");
        const string Own = "<html><head><TITLE>Say \"hi\" &amp; wave</TITLE></head><body><div id=\"app\"></div></body></html>";

        var page = ServerRenderer.InjectIntoPage(Own, result);

        Assert.StartsWith(
            "<html><head><title>&lt;b&gt;Tom&lt;/b&gt; &amp; \"Jerry\"</title><meta name=\"nwui-title\" content=\"Say &quot;hi&quot; &amp; wave\"></head>",
            page);
    }

    [Fact]
    public void A_page_without_a_title_element_gets_none()
    {
        var result = new ServerRenderResult("<p>x</p>", null, timedOut: false, title: "Home");
        const string NoTitle = "<html><body><div id=\"app\"></div></body></html>";

        var page = ServerRenderer.InjectIntoPage(NoTitle, result);

        Assert.DoesNotContain("<title>", page);
        Assert.DoesNotContain("nwui-title", page);
        Assert.Equal(NoTitle, ServerRenderer.WithTitle(NoTitle, "Home"));
        Assert.Equal("<title>open", ServerRenderer.WithTitle("<title>open", "Home"));
    }

    [Fact]
    public void An_empty_title_keeps_the_page_title()
    {
        Assert.Equal(Page, ServerRenderer.WithTitle(Page, ""));
        Assert.Equal(Page, ServerRenderer.WithTitle(Page, null));
    }

    [Fact]
    public void A_title_in_the_render_is_not_taken_for_the_page_title()
    {
        // An SVG <title> in the app's HTML is content: only the page's own <title> is replaced.
        var result = new ServerRenderResult("<svg><title>icon</title></svg>", null, timedOut: false, title: "Home");
        const string NoTitle = "<html><body><div id=\"app\"></div></body></html>";

        Assert.Contains("<svg><title>icon</title></svg>", ServerRenderer.InjectIntoPage(NoTitle, result));
        Assert.DoesNotContain("nwui-title", ServerRenderer.InjectIntoPage(NoTitle, result));
    }
}
