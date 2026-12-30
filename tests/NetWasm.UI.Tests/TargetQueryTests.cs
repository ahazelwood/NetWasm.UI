using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>DomEvent.TargetMatches and TargetAttribute: what the event hit, asked while its handler runs.</summary>
public class TargetQueryTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    public override void Dispose()
    {
        DomEvent.ThrowWhenStale = false;
        base.Dispose();
    }

    private FakeDomHost.FakeNode ById(string id) =>
        Dom.Document.Descendants().Single(n => n.Attributes.GetValueOrDefault("id") == id);

    // #outer > section#card.card > (button#button > b#label, p#text), with the handler on the card.
    private FakeDomHost.FakeNode Mount(Action<DomEvent, Element> handler)
    {
        App.Mount(new Lambda(() =>
        {
            Element card = null!;
            return Div(Id("outer"), Class("card"),
                card = Section(Id("card"), Class("card"), Attr("data-row", "7"), On("click", e => handler(e, card)),
                    Button(Id("button"), Attr("disabled", ""), new Element("b", Id("label"))),
                    P(Id("text"))));
        }), "#app");
        return ById("card");
    }

    private T Ask<T>(string target, Func<DomEvent, Element, T> ask)
    {
        T answer = default!;
        var card = Mount((e, c) => answer = ask(e, c));
        Dom.LiveTarget = ById(target);
        Fire(card, "click");
        return answer;
    }

    [Theory]
    [InlineData("button", "button", true)]          // the target itself
    [InlineData("label", "button", true)]           // an ancestor
    [InlineData("label", "a, button", true)]        // any of a list
    [InlineData("label", "#card button", true)]
    [InlineData("text", "button", false)]
    [InlineData("text", "#outer", true)]            // outside the listener's element too
    [InlineData("text", "b", false)]                // never a sibling or a descendant
    public void TargetMatches_looks_from_the_target_outwards(string target, string selector, bool matches) =>
        Assert.Equal(matches, Ask(target, (e, _) => e.TargetMatches(selector)));

    [Theory]
    [InlineData("label", "button", true)]
    [InlineData("text", ".card", false)]            // the element itself, and one around it
    [InlineData("card", ".card", false)]
    [InlineData("text", "#outer", false)]
    public void With_within_only_an_element_inside_it_counts(string target, string selector, bool matches) =>
        Assert.Equal(matches, Ask(target, (e, card) => e.TargetMatches(selector, within: card)));

    [Fact]
    public void An_event_that_hit_something_outside_within_does_not_match() =>
        Assert.False(Ask("outer", (e, card) => e.TargetMatches("div", within: card)));

    [Fact]
    public void Within_a_removed_element_nothing_matches()
    {
        var shown = new Signal<bool>(true);
        Element? inner = null;
        bool? matches = null;
        App.Mount(new Lambda(() => Div(Id("root"), On("click", e => matches = e.TargetMatches("button", within: inner)),
            Button(Id("button")), When(() => shown.Value, () => inner = Section()))), "#app");
        shown.Value = false;
        Dom.LiveTarget = ById("button");

        Fire(ById("root"), "click");

        Assert.False(matches);
    }

    [Theory]
    [InlineData("button", "id", null, "button")]
    [InlineData("label", "id", "button", "button")]
    [InlineData("label", "data-row", "section, tr", "7")]
    [InlineData("button", "disabled", null, "")]     // there, and empty
    [InlineData("label", "disabled", null, null)]    // only the target itself is asked without a selector
    [InlineData("label", "data-row", "button", null)]
    [InlineData("text", "id", "button", null)]
    public void TargetAttribute_reads_the_target_or_the_closest_match(string target, string name, string? selector, string? value) =>
        Assert.Equal(value, Ask(target, (e, _) => e.TargetAttribute(name, selector)));

    [Fact]
    public void An_event_at_the_document_or_window_hit_no_element()
    {
        var seen = "";
        var card = Mount((e, _) => seen = $"{e.TargetMatches("*")} {e.TargetAttribute("id") is null}");
        Dom.LiveTarget = null;

        Fire(card, "click");

        Assert.Equal("False True", seen);
    }

    [Fact]
    public void An_invalid_selector_throws() =>
        Assert.Throws<FormatException>(() => Ask("text", (e, _) => e.TargetMatches("[")));

    [Fact]
    public void A_copy_kept_past_the_handler_gives_nothing_and_throws_with_the_debug_switch()
    {
        DomEvent kept = default;
        var first = true;
        var during = true;
        var card = Mount((e, _) =>
        {
            if (first)
            {
                kept = e;
                first = false;
            }
            else
            {
                during = kept.TargetMatches("*"); // a later event is live: it must not answer for the kept one
            }
        });
        Dom.LiveTarget = ById("button");

        Fire(card, "click");
        Fire(card, "click");

        Assert.False(during);
        Assert.False(kept.TargetMatches("*"));
        Assert.Null(kept.TargetAttribute("id"));
        DomEvent.ThrowWhenStale = true;
        Assert.Contains("DomEvent.TargetMatches was", Assert.Throws<InvalidOperationException>(() => kept.TargetMatches("*")).Message);
        Assert.Contains("DomEvent.TargetAttribute was", Assert.Throws<InvalidOperationException>(() => kept.TargetAttribute("id")).Message);
    }

    [Fact]
    public async Task After_an_await_there_is_no_target()
    {
        var gate = new TaskCompletionSource();
        Task<string?>? later = null;
        async Task<string?> AskAfter(DomEvent e)
        {
            await gate.Task;
            return e.TargetAttribute("id");
        }

        var card = Mount((e, _) => later = AskAfter(e));
        Dom.LiveTarget = ById("button");

        Fire(card, "click");
        gate.SetResult();

        Assert.Null(await later!);
    }

    [Fact]
    public void Without_a_live_event_or_a_host_that_can_answer_there_is_no_target()
    {
        DomEvent.ThrowWhenStale = true; // neither is a mistake in the handler
        var built = new DomEvent("click") { ClipboardText = "x" };
        Assert.False(built.TargetMatches("*"));
        Assert.Null(built.TargetAttribute("id"));
        Assert.False(default(DomEvent).TargetMatches("*"));

        var seen = "";
        var card = Mount((e, _) => seen = $"{e.TargetMatches("*")} {e.TargetAttribute("id") is null}");
        var handler = Dom.HandlerFor(card, "click");
        Renderer.Initialize(new PlainHost());
        Renderer.Dispatch(handler, new DomEvent("click").Encode());

        Assert.Equal("False True", seen);
    }

    [Fact]
    public void TestRenderer_answers_for_the_element_it_dispatches_at()
    {
        var seen = new List<string>();
        void Log(string where, DomEvent e) =>
            seen.Add($"{where} {e.TargetMatches("button, a")} {e.TargetAttribute("data-row", "li") ?? "none"}");
        using var r = TestRenderer.Render(new Lambda(() =>
        {
            OnDocument("click", e => Log("document", e));
            return Ul(OnClick(e => Log("list", e)), On("scroll", e => Log("scroll", e)),
                Li(Attr("data-row", "1"), Button(Id("one"))),
                Li(Id("two"), Attr("data-row", "2"), On("scroll", e => Log("row", e))));
        }));

        r.Click(r.Find("#one"));
        r.Dispatch(r.Find("#two"), new DomEvent("click") { CapsLock = true, PointerType = "mouse" });
        r.Scroll(r.Find("#two"), 0, 5);
        r.DispatchDocument(new DomEvent("click"));

        Assert.Equal(
            new[] { "list True 1", "document True 1", "list False 2", "document False 2", "row False 2", "document False none" }, seen);
    }

    [Fact]
    public void TestRenderer_gives_no_target_after_the_dispatch_as_a_browser()
    {
        var gate = new TaskCompletionSource();
        var seen = new List<string>();
        void Log(DomEvent e) => seen.Add($"{e.Type} {e.TargetMatches("button")} {e.TargetAttribute("id") ?? "none"}");
        var kept = new List<DomEvent>();
        async void AskTwice(DomEvent e)
        {
            Log(e);
            await gate.Task;
            Log(e);
        }

        using var r = TestRenderer.Render(new Lambda(() =>
            Div(Button(Id("go"), OnClick(AskTwice), On("scroll", kept.Add)))));

        r.Click(r.Find("#go"));
        r.Scroll(r.Find("#go"), 0, 5);
        gate.SetResult();
        Log(Assert.Single(kept));

        Assert.Equal(new[] { "click True go", "click False none", "scroll False none" }, seen);
    }

    [Fact]
    public void TestRenderer_gives_no_target_after_a_dispatch_whose_handler_threw()
    {
        var kept = default(DomEvent);
        using var r = TestRenderer.Render(new Lambda(() => Button(Id("go"), OnClick(e =>
        {
            kept = e;
            throw new InvalidOperationException("no");
        }))));

        Record.Exception(() => r.Click(r.Find("#go")));

        Assert.Equal("click", kept.Type);
        Assert.False(kept.TargetMatches("button"));
    }

    // A host that renders but can't tell what an event hit, like the prerenderer or a server render.
    private sealed class PlainHost : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }
}
