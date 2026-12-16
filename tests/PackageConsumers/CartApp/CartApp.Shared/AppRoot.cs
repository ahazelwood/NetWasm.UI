using CartApp.Shared.Pages;
using NetWasm.UI;
using static NetWasm.UI.Html;

namespace CartApp.Shared;

public sealed class AppRoot : Component
{
    protected override Node Build() =>
        Div(
            Header(
                Nav(Link("/", "Products"), Link("/cart", "Cart")),
                new CartBadge().Render()),
            Main(
                Routes(
                    () => P("Not found"),
                    Route("/", () => new ProductsPage().Render()),
                    Route("/cart", () => new CartPage().Render()))));
}

/// <summary>The cart's size. The header shows one; the browser app also mounts one as a second root.</summary>
public sealed class CartBadge : Component
{
    protected override Node Build()
    {
        var cart = Inject<CartStore>();
        return Span(Class("cart-badge"), Attr("data-cart", cart.Id.ToString()), Text(() => $"Cart: {cart.Count.Value}"));
    }
}
