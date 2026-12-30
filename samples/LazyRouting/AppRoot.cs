using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace LazyRouting;

/// <summary>
/// Lazy routes and views with NetWasm code splitting: the shell and the home page are in the main module, and each
/// other page is a piece fetched the first time it's opened. The browser tests use it too.
/// </summary>
public sealed class AppRoot : Component
{
    protected override Node Build()
    {
        AppVersion.Watch();
        return Div(
            When(() => AppVersion.UpdateAvailable.Value, () =>
                P(Id("new-version"), "A new version is online. ", Button(Id("reload"), "Reload", OnClick(AppVersion.Reload)))),
            P(Id("version"), "Version " + (AppVersion.Name ?? "development")),
            Nav(
                NavLink("/", "active", Id("nav-home"), "Home"),
                // Preloads the piece when the pointer is over the link or it gets focus, so it's usually there by the click.
                NavLink("/reports", "active", Id("nav-reports"), PreloadLazyOn("reports"), "Reports"),
                NavLink("/settings", "active", Id("nav-settings"), "Settings"),
                NavLink("/users/42", "active", Id("nav-user"), "User 42"),
                NavLink("/docs/intro", "active", Id("nav-docs"), "Docs")),
            // A failed load (the network, say) lands here; Retry builds the page again, which loads its piece again.
            Main(ErrorBoundary(
                () => Div(Routes(
                    () => H1(Id("page"), "Not found"),
                    Route("/", Home, title: "Lazy routes"),
                    Route("/reports", LazyPage("reports", _ => Reports.Page()).Fallback(Loading), title: "Reports"),
                    Route("/settings", LazyPage("settings", _ => Settings.Page()).Fallback(Loading), title: "Settings"),
                    Route("/users/{id}", LazyPage("user", p => Users.Page(p.Get("id"))).Fallback(Loading)),
                    // A lazy layout: its nested routes are in the piece too.
                    Route("/docs/*", LazyPage("docs", _ => Docs.Layout()).Fallback(Loading), title: "Docs"))),
                e => Div(P(Id("error"), "Could not load the page: " + e.Message), Button(Id("retry"), "Retry", OnClick(() => _ = RetryAsync(e)))))));
    }

    private static Node Loading() => P(Id("loading"), "Loading…");

    // A piece of a version that is no longer online can't load any more, however often it's tried: only a full reload, which
    // gets the version that is online, can show the page. Any other failure may be over by now.
    private static async Task RetryAsync(BoundaryError error)
    {
        if (await AppVersion.CheckAsync())
        {
            AppVersion.Reload();
            return;
        }

        error.Reset();
    }

    // A lazy view in a template: the help panel's code is a piece of its own.
    private static Node Home()
    {
        var help = new Signal<bool>(false);
        return Section(
            H1(Id("page"), "Home"),
            Button(Id("show-help"), "Help", OnClick(() => help.Value = !help.Value)),
            When(() => help.Value, () => new HelpPanel().Render()));
    }
}

internal static class Reports
{
    private sealed record Sale(string Region, string Product, double Amount);

    public static Node Page()
    {
        var sales = Enumerable.Range(0, 200)
            .Select(i => new Sale(i % 3 == 0 ? "North" : i % 3 == 1 ? "South" : "West", "P" + (i % 7), (i * 37 % 101) + 0.25))
            .ToList();
        var rows = sales.GroupBy(s => s.Region)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Li(g.Key + ": " + g.Sum(s => s.Amount).ToString("N2", CultureInfo.InvariantCulture) +
                " (avg " + g.Average(s => s.Amount).ToString("F1", CultureInfo.InvariantCulture) + ", top " +
                g.OrderByDescending(s => s.Amount).First().Product + ")"))
            .Select(li => (Content)li)
            .Prepend(Id("sales"))
            .ToArray();
        return Section(H1(Id("page"), "Reports"), Ul(rows));
    }
}

internal static class Settings
{
    private static readonly Regex Email = new(@"^[^@\s]+@[^@\s]+\.[a-z]{2,}$", RegexOptions.IgnoreCase);

    public static Node Page()
    {
        var text = new Signal<string>("me@example.com");
        return Section(
            H1(Id("page"), "Settings"),
            Input(Id("email"), Value(() => text.Value), OnInput(e => text.Value = e.Value)),
            P(Id("valid"), Text(() => Email.IsMatch(text.Value) ? "valid" : "invalid")));
    }
}

internal static class Users
{
    private static readonly DateTime Start = new(2020, 1, 1);

    public static Node Page(string id)
    {
        // The id comes from the address bar: anything that isn't a user's number, or whose join date can't be a date,
        // is a user that doesn't exist.
        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days > (DateTime.MaxValue - Start).Days)
        {
            return Section(PageTitle("User not found"), H1(Id("page"), "User not found"));
        }

        return Section(
            PageTitle("User " + id),
            H1(Id("page"), "User " + id),
            P(Id("joined"), "Joined " + Start.AddDays(days).ToString("D", CultureInfo.InvariantCulture)));
    }
}

internal static class Docs
{
    public static Node Layout() =>
        Section(
            Nav(NavLink("/docs/intro", "active", Id("nav-intro"), "Intro"), NavLink("/docs/api", "active", Id("nav-api"), "API")),
            Routes(
                Route("/intro", () => H1(Id("page"), "Introduction"), title: "Introduction"),
                Route("/api", () => H1(Id("page"), "API"))));
}
