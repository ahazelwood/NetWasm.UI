using NetWasm.UI;
using NetWasm.UI.Routing;
using Ssr.App.Pages;
using static NetWasm.UI.Html;

namespace Ssr.App;

/// <summary>The layout and routes. The servers render it to HTML for the requested path; the browser hydrates it.</summary>
public sealed class AppRoot : Component
{
    protected override Node Build() =>
        Div(
            Class("shell"),
            Nav(
                NavLink("/", "active", "Home"),
                NavLink("/counter", "active", "Counter"),
                NavLink("/quotes", "active", "Quotes"),
                NavLink("/form", "active", "Form"),
                NavLink("/selects", "active", "Selects"),
                NavLink("/shared", "active", "Shared"),
                NavLink("/size", "active", "Size"),
                NavLink("/time", "active", "Time")),
            Main(
                Routes(
                    () => P(Class("not-found"), "Nothing lives at ", Code(Text(() => Router.Current!.PathName)), "."),
                    Route("/", () => new HomePage().Render()),
                    Route("/counter", () => new CounterPage().Render()),
                    Route("/quotes", () => new QuotesPage().Render(), title: "Quotes"),
                    Route("/form", () => new FormPage().Render()),
                    Route("/selects", () => new SelectPage().Render()),
                    Route("/shared", () => new SharedPage().Render()),
                    Route("/size", () => new SizePage().Render()),
                    Route("/time", () => new TimePage().Render()))));
}
