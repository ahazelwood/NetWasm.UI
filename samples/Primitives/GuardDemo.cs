using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Router guards and friends: with "Unsaved changes" ticked, leaving the page (by a link, a reload or the back and
/// forward buttons) asks first and waits for Stay or Leave, and closing the tab makes the browser ask. The query
/// button changes the query without rebuilding the page; the reload link rebuilds it. Each page sets the title.
/// The kept page (<c>keep: 1</c>) keeps what was typed and its scroll position when you leave and come back.
/// </summary>
public sealed class GuardDemo : Component
{
    private static int builds;

    protected override Node Build() =>
        Div(Routes(
            Route("/", () => GuardedPage(
                "First page",
                Link("/guard-next", Id("guard-link"), "Next page"),
                " ",
                Link("/", true, Id("guard-reload"), "Reload"),
                " ",
                Button(Id("guard-query"), Type("button"), OnClick(NextQuery), "Next query"),
                Span(Id("guard-n"), Text(() => Router.Current!.Query.Value["n"].ToString())),
                " ",
                Link("/guard-kept", Id("guard-kept-link"), "Kept page")), title: "Primitives"),
            Route("/guard-next", () => GuardedPage("Next page"), title: "Next page"),
            Route("/guard-kept", KeptPage, title: "Kept page", keep: 1)));

    private static Node KeptPage()
    {
        var text = new Signal<string>("");
        var shown = new Signal<int>(0);
        OnActivated(() => shown.Value++);
        return Div(
            P(Id("guard-page"), "Kept page"),
            Input(Type("text"), Id("guard-kept-input")).Add(Bind(text)),
            " Shown ",
            Span(Id("guard-kept-shown"), Text(() => shown.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            " times. ",
            Link("/", Id("guard-kept-back"), "First page"),
            Div(Id("guard-kept-tall"), Style("height: 3000px")),
            Link("/", Id("guard-kept-bottom"), "First page, from the bottom"));
    }

    private static void NextQuery()
    {
        var router = Router.Current!;
        var n = int.TryParse(router.Query.Value["n"], out var v) ? v + 1 : 1;
        router.Navigate("/", [("n", n.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
    }

    private static Node GuardedPage(string title, params Content[] content)
    {
        var build = ++builds;
        var dirty = new Signal<bool>(false);
        var asking = new Signal<TaskCompletionSource<bool>?>(null);
        var router = Router.Current!;

        router.BeforeLeave(nav =>
        {
            if (!dirty.Peek())
            {
                return new ValueTask<bool>(true);
            }

            var answer = new TaskCompletionSource<bool>();
            nav.CancellationToken.Register(() => answer.TrySetResult(false));
            asking.Value = answer;
            return new ValueTask<bool>(answer.Task);
        });
        router.BeforeUnload(() => dirty.Value);

        void Answer(bool leave)
        {
            var answer = asking.Peek();
            asking.Value = null;
            answer?.TrySetResult(leave);
        }

        return Div(
            P(Id("guard-page"), title),
            Span(Id("guard-build"), build.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Label(Input(Type("checkbox"), Id("guard-dirty")).Add(Bind(dirty)), " Unsaved changes"),
            Span(content),
            new Show(() => asking.Value is not null, () => P(
                Id("guard-prompt"),
                "Discard your changes? ",
                Button(Id("guard-stay"), Type("button"), OnClick(() => Answer(false)), "Stay"),
                Button(Id("guard-leave"), Type("button"), OnClick(() => Answer(true)), "Leave"))));
    }
}
