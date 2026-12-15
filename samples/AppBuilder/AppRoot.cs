using System;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace AppBuilder;

/// <summary>
/// The app's cart: one instance per running app, shared by both roots and every page, and disposed when the app stops.
/// </summary>
public sealed class CartStore : IDisposable
{
    public static int Disposed { get; private set; }

    public Signal<int> Count { get; } = new(0);

    public void Dispose() => Disposed++;
}

/// <summary>The main root: pages that add to and read the shared cart.</summary>
public sealed class AppRoot : Component
{
    protected override Node Build() =>
        Div(
            Nav(
                NavLink("/", "active", Id("nav-home"), "Products"),
                " ",
                NavLink("/cart", "active", Id("nav-cart"), "Cart")),
            Main(Routes(
                () => H1(Id("page"), "Not found"),
                Route("/", Products, title: "Products"),
                Route("/cart", Cart, title: "Cart"))));

    private static Node Products()
    {
        var cart = Inject<CartStore>();
        return Div(
            H1(Id("page"), "Products"),
            Button(Id("add"), "Add to cart", OnClick(_ => cart.Count.Value++)));
    }

    private static Node Cart()
    {
        var cart = Inject<CartStore>();
        return Div(
            H1(Id("page"), "Cart"),
            P(Id("cart-count"), Text(() => cart.Count.Value + " items")));
    }
}

/// <summary>A second root, outside #app, reading the same cart.</summary>
public sealed class CartBadge : Component
{
    protected override Node Build()
    {
        var cart = Inject<CartStore>();
        return Span(Id("badge-count"), Text(() => "Cart: " + cart.Count.Value));
    }
}
