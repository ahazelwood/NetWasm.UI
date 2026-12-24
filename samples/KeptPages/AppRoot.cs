using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace KeptPages;

/// <summary>
/// Pages that keep their state while another page is shown (<see cref="Route.KeepAlive"/>), and a route table that
/// changes. Type something on a page, scroll, follow another link and come back. Orders, Stock and Report show the
/// three ways to refresh a kept page after something changed. The panel on the right shows what happens to each page.
/// </summary>
public sealed class AppRoot : Component
{
    private readonly Signal<bool> admin = new(false);
    private readonly Signal<int> price = new(100);
    private readonly Signal<int> messages = new(0);
    private readonly Signal<IReadOnlyList<Line>> log = new([]);
    private int lines;

    protected override Node Build()
    {
        SetInterval(() => messages.Value++, 500);

        // The routes are created once. A route made inside the table function would be a new one on each change, and
        // its page would be built again.
        Route orders = Route("/", Orders).KeepAlive();
        Route stock = Route("/stock", Stock).KeepAlive();
        Route report = Route("/report", Report).KeepAlive();
        Route chat = Route("/chat", Chat).KeepAlive().RunWhileHidden();
        Route tabs = Route("/tabs", Tabs);
        Route longPage = Route("/long", LongPage).KeepAlive();
        Route change = Route("/change", Change);
        Route adminPage = Route("/admin", () => Page("Admin", kept: false, P("This route is in the table only while Admin is ticked.")));

        return Div(
            Header(
                Nav(
                    NavItem("/", "Orders", kept: true),
                    NavItem("/stock", "Stock", kept: true),
                    NavItem("/report", "Report", kept: true),
                    NavItem("/change", "Change the price", kept: false),
                    NavItem("/chat", "Chat", kept: true),
                    NavItem("/tabs", "Tabs", kept: false),
                    NavItem("/long", "Long page", kept: true),
                    When(() => admin.Value, () => NavItem("/admin", "Admin page", kept: false))),
                Label(Input(Type("checkbox"), Id("admin")).Add(Bind(admin)), " Admin")),
            Div(
                Class("columns"),
                Main(Routes(
                    () => admin.Value
                        ? [orders, stock, report, chat, tabs, longPage, change, adminPage]
                        : [orders, stock, report, chat, tabs, longPage, change],
                    () => H1(Id("missing"), "Not found"))),
                El("aside",
                    H2("What happened"),
                    El("ol", Id("log"), Each(log, l => l.Id, l => Li(l.Text))),
                    Button(Type("button"), Id("remove"), OnClick(() => Router.Current!.RemoveKeptPages()), "Remove the kept pages"))));
    }

    // Refresh 1: nothing to do. The price is a signal, so the resource follows it. While the page is put aside its
    // effects wait, so it loads once on return, and only when the price changed.
    private Node Orders()
    {
        var loads = new Signal<int>(0);
        var total = Resource.Create(() => "$" + price.Value, (text, _) => Load(loads, text));
        return Page("Orders", kept: true, P("Loads again on return, only if the price changed."), Facts(total, loads));
    }

    // Refresh 2: load again on every return, for data that can change where the app can't see it, such as on a server.
    private Node Stock()
    {
        var loads = new Signal<int>(0);
        var total = Resource.Create(_ => Load(loads, "$" + price.Peek()));
        OnActivated(returning =>
        {
            if (returning)
            {
                total.Refetch();
            }
        });
        return Page("Stock", kept: true, P("Loads again each time you come back, and keeps what you typed."), Facts(total, loads));
    }

    // Refresh 3: start over. Asked before the kept page is shown; true builds a new one.
    private Node Report()
    {
        var builtFor = price.Peek();
        RefreshIf(() => price.Peek() != builtFor);
        return Page("Report", kept: true, P("If the price changed, this page is built again, and what you typed is gone."), P(Id("total"), "$" + builtFor));
    }

    private Node Change() => Page(
        "Change the price",
        kept: false,
        P("The price is ", Strong(Id("price"), Text(() => "$" + price.Value)), "."),
        Button(Type("button"), Id("raise"), OnClick(() => price.Value += 5), "Raise it by $5"));

    // Its effects run while it's put aside, so it misses no message.
    private Node Chat()
    {
        var start = messages.Peek();
        var seen = new Signal<int>(-1);     // the effect's first run is not a message
        _ = new Effect(() =>
        {
            _ = messages.Value;
            seen.Value = seen.Peek() + 1;
        });
        return Page(
            "Chat",
            kept: true,
            P("Keeps running while you are on another page."),
            P("Messages sent since it opened: ", Span(Id("sent"), Text(() => (messages.Value - start).ToString())),
                ", seen by this page: ", Span(Id("seen"), Text(() => seen.Value.ToString()))));
    }

    // Not a kept page: its tabs keep their own content while the page is shown.
    private Node Tabs()
    {
        var tab = new Signal<string>("one");
        Node Choice(string name) => Button(Type("button"), Id("show-" + name), OnClick(() => tab.Value = name), "Tab " + name);
        return Page(
            "Tabs",
            kept: false,
            P("Each tab keeps what you type in it while you are on this page. Leave the page and it is all gone, because the page itself is not kept."),
            P(Choice("one"), " ", Choice("two")),
            KeepAlive(() => tab.Value, name => Label("Text in tab " + name + ": ", Input(Id("tab-" + name)))));
    }

    // What the browser forgets about a page that leaves the document, and gets back here.
    private Node LongPage()
    {
        var seconds = new Signal<int>(0);
        OnActivated(() => SetInterval(() => seconds.Value++, 100));
        return Page(
            "Long page",
            kept: true,
            P("Tenths of a second on screen: ", Span(Id("ticks"), Text(() => seconds.Value.ToString())), ". The timer stops while you are away."),
            Div(Id("box"), Div(Style("height:1000px"), "A box that scrolls on its own.")),
            P("Scroll down, follow the link at the end, and go back."),
            Div(Style("height:3000px")),
            Link("/change", Id("inside"), "Change the price"),
            new Element("dialog", Id("dialog"), P("A dialog stays open too.")),
            new Portal { ChildContent = new Slot(() => P(Id("toast"), "Shown with the long page")) });
    }

    // ---- shared ----

    // A route doesn't tell whether its page is kept, so the marks in the navigation and beside the heading say it.
    private static Node NavItem(string path, string text, bool kept)
    {
        var item = Span(NavLink(path, "active", text));
        return kept ? item : item.Add(" ", Span(Class("mark"), "not kept"));
    }

    private Node Page(string name, bool kept, params Content[] content)
    {
        Log(name + ": built");
        OnActivated(returning => Log(name + (returning ? ": back" : ": shown")));
        OnDeactivated(() => Log(name + ": put aside"));
        OnCleanup(() => Log(name + ": gone"));
        return Section(
            Div(
                Class("title"),
                H1(Id("page"), name),
                Span(Id("mark"), Class(kept ? "mark kept" : "mark"), kept ? "kept when you leave" : "not kept when you leave")),
            Div(content),
            P(Label("Type here: ", Input(Id("typed")))));
    }

    private static Node Facts(Resource<string> total, Signal<int> loads) => P(
        Class("facts"),
        "Price: ", Span(Id("total"), Text(() => total.Latest ?? "")),
        ", loaded ", Span(Id("loads"), Text(() => loads.Value.ToString())), " time(s)");

    private static Task<string> Load(Signal<int> loads, string text)
    {
        loads.Value++;
        return Task.FromResult(text);
    }

    private void Log(string text)
    {
        var next = new List<Line> { new(++lines, text) };
        foreach (var line in log.Peek())
        {
            if (next.Count < 10)
            {
                next.Add(line);
            }
        }

        log.Value = next;
    }

    private sealed record Line(int Id, string Text);
}
