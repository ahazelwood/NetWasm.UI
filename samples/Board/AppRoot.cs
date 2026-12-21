using NetWasm.UI;
using Site.Code;
using static NetWasm.UI.Html;

namespace Board;

/// <summary>The sample's one page: the live board, and the source it runs, as the project site shows its examples.</summary>
public sealed class AppRoot : Component
{
    protected override Node Build() =>
        Main(
            Header(H1("NetWasm.UI"), P(Class("sample-name"), "Reactive models sample")),
            Section(
                Class("example"),
                H2("Board"),
                P(
                    Class("lead"),
                    "Lanes and cards are plain C# classes marked [Reactive]. Adding, moving or ticking a card updates only ",
                    "that card's nodes, and the editor tracks what you changed in a [ReactiveView] copy of the card."),
                Div(
                    Class("live"),
                    Div(Class("live-label"), Span(Class("pulse")), "Live"),
                    Div(Class("live-body"), new BoardPage().Render())),
                Div(
                    Class("sources"),
                    new SourceView { Path = "source/BoardPage.nwui.txt", Lang = "nwui", Caption = "BoardPage.nwui" }.Render(),
                    new SourceView { Path = "source/BoardModels.cs.txt", Lang = "cs", Caption = "BoardModels.cs" }.Render())));
}
