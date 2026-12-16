using System.Text.RegularExpressions;
using CartApp.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using NetWasm.UI;
using NetWasm.UI.Data;
using NetWasm.UI.Routing;
using NetWasm.UI.Testing;

namespace CartApp.Tests;

public class CartIdentityTests
{
    [Fact]
    public void The_client_app_has_one_cart_for_its_roots_and_across_navigation()
    {
        // The test renderer supplies the DOM the app mounts into.
        using var dom = TestRenderer.Render(new Empty());
        App.Unmount();

        var builder = new NetWasmAppBuilder("http://localhost/");
        builder.Services.AddSingleton<CartStore>();
        // In place of AddServerClient<IProductService>() (no server here); the browser's AddRouting is a memory history.
        builder.Services.Add<IProductService>(new Catalog());
        builder.OnStart(() => Router.Install(new MemoryHistory("/")));
        builder.AddQueries();
        var app = builder.Build();

        app.Mount<AppRoot>("#app");
        app.Mount<CartBadge>("#mini-cart");
        var badges = dom.FindAll(".cart-badge");
        Assert.Equal(2, badges.Count);
        Assert.Equal(badges[0].GetAttribute("data-cart"), badges[1].GetAttribute("data-cart"));

        dom.Click(dom.Find("#products button"));
        Router.Current!.Navigate("/cart");

        Assert.Equal(badges[0].GetAttribute("data-cart"), dom.Find("#cart").GetAttribute("data-cart"));
        Assert.Equal("1 item(s)", dom.Find("#cart").Text);
        Assert.All(dom.FindAll(".cart-badge"), b => Assert.Equal("Cart: 1", b.Text));
        app.Stop();
    }

    [Fact]
    public async Task The_server_has_one_cart_per_request()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var http = factory.CreateClient();

        var first = Carts(await http.GetStringAsync("/cart"));
        var second = Carts(await http.GetStringAsync("/cart"));

        // The header's badge and the page share the request's cart; the next request gets another.
        Assert.Equal(2, first.Length);
        Assert.Equal(first[0], first[1]);
        Assert.Equal(2, second.Length);
        Assert.Equal(second[0], second[1]);
        Assert.NotEqual(first[0], second[0]);
    }

    private static string[] Carts(string html) =>
        Regex.Matches(html, "data-cart=\"(\\d+)\"").Select(m => m.Groups[1].Value).ToArray();

    private sealed class Empty : Component
    {
        protected override Node Build() => Html.Div();
    }

    private sealed class Catalog : IProductService
    {
        public Task<Product[]> GetProductsAsync(CancellationToken ct) => Task.FromResult(new[] { new Product(1, "Mug", 12) });
    }
}
