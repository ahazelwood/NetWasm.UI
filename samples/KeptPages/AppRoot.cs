using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace KeptPages;

/// <summary>
/// Pages that keep their state while another page is shown (<see cref="Route.KeepAlive"/>), and a route table that
/// changes. Each page says what it does and which steps show it. Orders, Stock and Report show the three ways to
/// refresh a kept page after something changed. The panel on the right shows what happens to each page.
/// </summary>
public sealed class AppRoot : Component
{
    private const string Kept = "kept when you leave";
    private const string NotKept = "not kept when you leave";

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
        Route dialogs = Route("/dialogs", Dialogs).KeepAlive();
        Route change = Route("/change", Change);
        Route adminPage = Route("/admin", () => Page("Admin", NotKept, "This page exists only while the box at the top is ticked. Untick it, and this address is not found."));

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
                    NavItem("/dialogs", "Dialogs", kept: true),
                    When(() => admin.Value, () => NavItem("/admin", "Admin page", kept: false))),
                Label(Input(Type("checkbox"), Id("admin")).Add(Bind(admin)), " Add the admin page to the menu")),
            P(Class("intro"), "A kept page is put aside when you leave, and is just as you left it when you come back, with the menu or the browser's Back button. A page marked \"not kept\" starts over each time."),
            Div(
                Class("columns"),
                Main(Routes(
                    () => admin.Value
                        ? [orders, stock, report, chat, tabs, longPage, dialogs, change, adminPage]
                        : [orders, stock, report, chat, tabs, longPage, dialogs, change],
                    () => Section(
                        H1(Id("missing"), "Not found"),
                        P("There is no page at this address. The admin page exists only while the box at the top is ticked.")))),
                El("aside",
                    H2("What just happened"),
                    P("Newest first."),
                    El("ul", Id("log"), Each(log, l => l.Id, l => Li(l.Text))),
                    Button(Type("button"), Id("remove"), OnClick(() => Router.Current!.RemoveKeptPages()), "Throw away the pages put aside"),
                    P("They are built new on your next visit. An app does this when a user signs out."))));
    }

    // Refresh 1: nothing to do. The price is a signal, so the resource follows it. While the page is put aside its
    // effects wait, so it loads once on return, and only when the price changed.
    private Node Orders()
    {
        var loads = new Signal<int>(0);
        var total = Resource.Create(() => "$" + price.Value, (text, _) => Load(loads, text));
        return Page(
            "Orders",
            Kept,
            "Loads the price again when you come back, but only if it changed. Your note stays.",
            Facts(total, loads),
            Note(),
            Steps(
                Li("Type a note above."),
                Li("Go to ", Link("/change", "Change the price"), ", don't change anything, and come back. The note is still here, and the price was not loaded again."),
                Li("Go there again, raise the price, and come back. The new price is loaded, and the note is still here.")));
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
        return Page(
            "Stock",
            Kept,
            "Loads the price again every time you come back, changed or not. Your note stays.",
            Facts(total, loads),
            Note(),
            Steps(
                Li("Type a note above."),
                Li("Go to ", Link("/change", "Change the price"), ", don't change anything, and come back. The note is still here, and \"times loaded\" went up by one.")));
    }

    // Refresh 3: start over. Asked before the kept page is shown; true builds a new one.
    private Node Report()
    {
        var builtFor = price.Peek();
        RefreshIf(() => price.Peek() != builtFor);
        return Page(
            "Report",
            "kept until the price changes",
            "This report is made for one price. If the price changed when you come back, the old report is thrown away and a new one starts, so your note is gone too.",
            P(Class("facts"), "Report for the price ", Strong(Id("total"), "$" + builtFor)),
            Note(),
            Steps(
                Li("Type a note above."),
                Li("Go to ", Link("/change", "Change the price"), ", don't change anything, and come back. The note is still here."),
                Li("Go there again, raise the price, and come back. This is a new report for the new price, and the note is gone. That is what this page is meant to do.")));
    }

    private Node Change() => Page(
        "Change the price",
        NotKept,
        "Orders, Stock and Report all show this price. Raise it here, then open them to see what each one does. The price belongs to the app, not to this page, so it stays when you leave.",
        P(Class("facts"), "The price is ", Strong(Id("price"), Text(() => "$" + price.Value)), " ",
            Button(Type("button"), Id("raise"), OnClick(() => price.Value += 5), "Raise it by $5")),
        Steps(
            Li("Type a note on Orders, Stock and Report first."),
            Li("Come back here and raise the price."),
            Li("Open ", Link("/", "Orders"), ": the new price is loaded, and your note is still there."),
            Li("Open ", Link("/stock", "Stock"), ": the same, but it also loads when the price did not change."),
            Li("Open ", Link("/report", "Report"), ": it starts over for the new price, so your note is gone.")));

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
            Kept,
            "Keeps working while you are on another page. The other kept pages stand still until you come back. The app sends this page a pretend message twice a second.",
            P(Class("facts"), "Messages sent: ", Strong(Id("sent"), Text(() => (messages.Value - start).ToString())),
                ", received by this page: ", Strong(Id("seen"), Text(() => seen.Value.ToString()))),
            Note(),
            Steps(
                Li("Open ", Link("/", "Orders"), " and wait a few seconds."),
                Li("Come back. Both numbers went up and are still the same: this page missed nothing while you were away.")));
    }

    // Not a kept page: its tabs keep their own content while the page is shown.
    private Node Tabs()
    {
        var tab = new Signal<string>("one");
        Node Choice(string name) => Button(
            Type("button"), Id("show-" + name), Attr("aria-pressed", () => tab.Value == name ? "true" : "false"), OnClick(() => tab.Value = name), "Tab " + name);
        return Page(
            "Tabs",
            NotKept,
            "Each tab keeps its text while you are on this page. The page itself is not kept, so leaving it clears both tabs.",
            P(Choice("one"), " ", Choice("two")),
            KeepAlive(() => tab.Value, name => TabContent(name, tab)),
            Steps(
                Li("Type something in tab one."),
                Li("Click Tab two, then Tab one. Your text is still there."),
                Li("Open the dialog of tab one and follow its button to tab two. Back in tab one, the dialog is closed."),
                Li("Open ", Link("/", "Orders"), " and come back. Your text is gone, because this page is not kept.")));
    }

    // The dialog's button closes it and shows the other tab in one update. It stays closed when its tab comes back.
    private static Node TabContent(string name, Signal<string> tab)
    {
        var open = new Signal<bool>(false);
        var other = name == "one" ? "two" : "one";
        var dialog = new Element("dialog", Id("dialog-" + name), Button(Type("button"), Id("close-" + name), OnClick(() =>
        {
            open.Value = false;
            tab.Value = other;
        }), "Close and show tab " + other));
        _ = new Effect(() =>
        {
            if (open.Value)
            {
                dialog.ShowModal();
            }
            else
            {
                dialog.Close();
            }
        });
        return Div(
            P(Label("Text in tab " + name + ": ", Input(Id("tab-" + name), Placeholder("Type anything")))),
            P(Button(Type("button"), Id("open-" + name), OnClick(() => open.Value = true), "Open the dialog of tab " + name)),
            dialog);
    }

    // What the browser forgets about a page that leaves the document, and gets back here.
    private Node LongPage()
    {
        var seconds = new Signal<int>(0);
        OnActivated(() => SetInterval(() => seconds.Value++, 100));
        var dialog = new Element(
            "dialog",
            Id("dialog"),
            P("Follow the link, then use the browser's Back button. This dialog is still open."),
            P(Link("/change", "Change the price")),
            Form(Attr("method", "dialog"), Button("Close")));
        return Page(
            "Long page",
            Kept,
            "Comes back exactly as it was: how far you scrolled, what had the keyboard focus, and an open dialog. Its timer stops while you are away.",
            P(Class("facts"), "Time on screen, in tenths of a second: ", Strong(Id("ticks"), Text(() => seconds.Value.ToString()))),
            Note(),
            Steps(
                Li("Scroll inside the box below, then scroll to the end of the page and follow the link there."),
                Li("Use the browser's Back button. The page and the box are scrolled as you left them."),
                Li(Button(Type("button"), Id("open-dialog"), OnClick(() => dialog.ShowModal()), "Open the dialog"), " and do what it says.")),
            Div(Id("box"), Attr("tabindex", "0"), Attr("role", "region"), Attr("aria-label", "Box to scroll"), Div(Style("height:1000px"), "Scroll in this box.")),
            Div(Style("height:3000px")),
            P("The end. Follow this link, then use the browser's Back button: ", Link("/change", Id("inside"), "Change the price")),
            dialog,
            new Portal { ChildContent = new Slot(() => P(Id("toast"), "This message comes and goes with Long page")) });
    }

    // Three ways to show something on top of the page. What the app closes stays closed, whether that happens as the user
    // leaves or while the page is put aside; what is still open is open again on return.
    private Node Dialogs()
    {
        var modal = new Signal<bool>(false);
        var popover = new Signal<bool>(false);
        var made = new Signal<bool>(false);

        // A dialog and a popover that are always in the page, and an effect for each that opens and closes it.
        var dialog = new Element("dialog", Id("modal"), Leave("modal", modal));
        var panel = Div(Id("popover"), Attr("popover", ""), Leave("popover", popover));
        _ = new Effect(() =>
        {
            if (modal.Value)
            {
                dialog.ShowModal();
            }
            else
            {
                dialog.Close();
            }
        });
        _ = new Effect(() =>
        {
            if (popover.Value)
            {
                panel.ShowPopover();
            }
            else
            {
                panel.HidePopover();
            }
        });

        return Page(
            "Dialogs",
            Kept,
            "A dialog or popover that is open when you leave is open again when you come back. One that was closed stays closed.",
            P(
                Open("modal", "Open a dialog", modal), " ",
                Open("popover", "Open a popover", popover), " ",
                Open("made", "Open a dialog made when it opens", made)),
            Steps(
                Li("Open one of them and choose \"Close and go\". Come back with the browser's Back button: it is closed."),
                Li("Open it again and choose \"Go, then close\". The panel on the right says when it was closed. Come back: it is closed too."),
                Li("Open it again and choose \"Just go\". Come back: it is still open.")),
            dialog,
            panel,
            When(() => made.Value, () =>
            {
                var element = new Element("dialog", Id("made"), Leave("made", made));
                OnMount(() => element.ShowModal());
                return element;
            }));
    }

    private static Node Open(string id, string text, Signal<bool> open) =>
        Button(Type("button"), Id("open-" + id), OnClick(() => open.Value = true), text);

    private Node Leave(string id, Signal<bool> open) => P(
        Button(Type("button"), Id(id + "-close"), OnClick(() => open.Value = false), "Close"), " ",
        Button(Type("button"), Id(id + "-close-go"), OnClick(() =>
        {
            open.Value = false;
            Router.Current!.Navigate("/change");
        }), "Close and go"), " ",
        Button(Type("button"), Id(id + "-go-close"), OnClick(async () =>
        {
            Router.Current!.Navigate("/change");
            await Task.Delay(300);
            open.Value = false;
            Log("Dialogs: closed while put aside");
        }), "Go, then close"), " ",
        Button(Type("button"), Id(id + "-go"), OnClick(() => Router.Current!.Navigate("/change")), "Just go"));

    // ---- shared ----

    // A route doesn't tell whether its page is kept, so the marks in the navigation and beside the heading say it.
    private static Node NavItem(string path, string text, bool kept)
    {
        var item = Span(NavLink(path, "active", text));
        return kept ? item : item.Add(" ", Span(Class("mark"), "not kept"));
    }

    private Node Page(string name, string mark, string summary, params Content[] content)
    {
        var returns = new Signal<int>(0);
        Log(name + ": built new");
        OnActivated(returning =>
        {
            if (returning)
            {
                returns.Value++;
                Log(name + ": brought back");
            }
        });
        OnDeactivated(() => Log(name + ": put aside, still in memory"));
        OnCleanup(() => Log(name + ": thrown away"));
        return Section(
            Div(
                Class("title"),
                H1(Id("page"), name),
                Span(Id("mark"), Class(mark == NotKept ? "mark" : "mark kept"), mark)),
            P(summary),
            P(Id("state"), Text(() => returns.Value == 0
                ? "You are looking at a new page."
                : "You are looking at the page you left. Times you came back to it: " + returns.Value + ".")),
            Div(content));
    }

    // Nothing reads the note. It shows whether the page on screen is the one that was left.
    private static Node Note() => P(
        Label("Your note: ", Input(Id("typed"), Placeholder("Type anything"))),
        " ",
        Small("Only here so you can see whether it survives."));

    private static Node Steps(params Content[] steps) => Div(Class("steps"), H2("Try it"), Ol(steps));

    private static Node Facts(Resource<string> total, Signal<int> loads) => P(
        Class("facts"),
        "Price: ", Strong(Id("total"), Text(() => total.Latest ?? "")),
        ", times loaded: ", Strong(Id("loads"), Text(() => loads.Value.ToString())));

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
