using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Element.GetSelectionRange and SetSelectionRange.</summary>
public class SelectionRangeTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private static (int, int)? Read(Element element) =>
        element.GetSelectionRange() is { } range ? (range.Start, range.End) : null;

    private static T Mounted<T>(T node) where T : Node
    {
        App.Mount(new Lambda(() => node), "#app");
        return node;
    }

    [Fact]
    public void Set_then_get_returns_the_range()
    {
        var input = Mounted(Input(Value("hello")));
        Assert.Equal((5, 5), Read(input));   // a value set by code leaves the caret at its end

        input.SetSelectionRange(1, 3);

        var range = input.GetSelectionRange()!.Value;
        Assert.Equal((1, 3), (range.Start, range.End));
        Assert.False(range.IsCollapsed);
        input.SetSelectionRange(2, 2);
        Assert.True(input.GetSelectionRange()!.Value.IsCollapsed);
        input.Select();
        Assert.Equal((0, 5), Read(input));
    }

    [Fact]
    public void The_direction_is_kept_and_a_set_without_one_is_forward()
    {
        var input = Mounted(Input(Value("hello")));

        input.SetSelectionRange(new SelectionRange(1, 3, isBackward: true));

        var range = input.GetSelectionRange()!.Value;
        Assert.Equal((1, 3, true), (range.Start, range.End, range.IsBackward));
        input.SetSelectionRange(new SelectionRange(1, 3));
        Assert.False(input.GetSelectionRange()!.Value.IsBackward);
        input.SetSelectionRange(range);
        input.SetSelectionRange(1, 3);
        Assert.False(input.GetSelectionRange()!.Value.IsBackward);
    }

    [Theory]
    [InlineData(99, 99, 5, 5)]
    [InlineData(2, 99, 2, 5)]
    [InlineData(4, 1, 1, 1)]   // an end before the start: a caret at the end
    public void Indexes_are_cut_as_the_browser_cuts_them(int start, int end, int expectedStart, int expectedEnd)
    {
        var input = Mounted(Textarea(Value("hello")));

        input.SetSelectionRange(start, end);

        Assert.Equal((expectedStart, expectedEnd), Read(input));
    }

    [Fact]
    public void Negative_indexes_throw()
    {
        var input = Mounted(Input());

        Assert.Equal("start", Assert.Throws<ArgumentOutOfRangeException>(() => input.SetSelectionRange(-1, 0)).ParamName);
        Assert.Equal("end", Assert.Throws<ArgumentOutOfRangeException>(() => input.SetSelectionRange(0, -1)).ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => input.SetSelectionRange(new SelectionRange(-1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => input.SetTextSelection(0, -1));
    }

    [Theory]
    [InlineData("number")]
    [InlineData("email")]
    [InlineData("date")]
    [InlineData("CHECKBOX")]
    public void An_input_type_without_a_selection_gives_null_and_ignores_a_set(string type)
    {
        var input = Mounted(Input(Type(type), Value("42")));

        input.SetSelectionRange(0, 1);
        input.Select();

        Assert.Null(input.GetSelectionRange());
    }

    [Theory]
    [InlineData("password")]
    [InlineData("search")]
    [InlineData("no-such-type")]   // the browser treats it as text
    public void Text_like_types_have_one(string type)
    {
        var input = Mounted(Input(Type(type)));

        Assert.Equal((0, 0), Read(input));
    }

    [Fact]
    public void Another_element_gives_null()
    {
        Assert.Null(Mounted(Div("text")).GetSelectionRange());
    }

    [Fact]
    public void An_element_that_was_removed_gives_null()
    {
        var shown = new Signal<bool>(true);
        Element input = null!;
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () => input = Input(Value("a"))))), "#app");
        Assert.NotNull(input.GetSelectionRange());

        shown.Value = false;

        Assert.Null(input.GetSelectionRange());
        input.SetSelectionRange(0, 1);   // calls on a removed element do nothing
        input.Select();
        Renderer.Flush();
    }

    [Fact]
    public void A_set_in_the_handler_comes_before_the_effects_and_AfterFlush_comes_after_them()
    {
        var value = new Signal<string>("ab");
        var later = false;
        Element input = null!;
        input = Mounted(Input(Value(() => value.Value), OnInput(_ =>
        {
            value.Value += "c";
            if (later)
            {
                Scheduler.AfterFlush(() => input.SetSelectionRange(1, 1));
            }
            else
            {
                input.SetSelectionRange(1, 1);
            }
        })));
        var node = Dom[input.Id];

        Fire(node, "input");
        Assert.Equal((3, 3), Read(input));   // the new value came last and moved the caret to its end

        later = true;
        Fire(node, "input");
        Assert.Equal((1, 1), Read(input));
    }

    [Fact]
    public void Writing_the_same_value_leaves_the_caret()
    {
        var value = new Signal<string>("abc");
        var input = Mounted(Input(Value(() => value.Value)));
        input.SetSelectionRange(1, 1);

        Scheduler.Batch(() =>
        {
            value.Value = "x";
            value.Value = "abc";
        });

        Assert.Equal((1, 1), Read(input));
    }

    [Fact]
    public void Reading_is_refused_while_building()
    {
        var input = Mounted(Input());
        Assert.Contains("DOM reads", Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Input(Value(input.GetSelectionRange()!.Value.Start.ToString()))), "#app")).Message);
    }

    private sealed class NoReads : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }

    [Fact]
    public void A_host_that_cannot_read_selections_throws_NotSupported()
    {
        var input = Mounted(Input());
        Renderer.Reset();
        Assert.Contains("cannot read selections", Assert.Throws<NotSupportedException>(() => input.GetSelectionRange()).Message);

        Renderer.Initialize(new NoReads());

        Assert.Contains("ISelectionHost", Assert.Throws<NotSupportedException>(() => input.GetSelectionRange()).Message);
        input.SetSelectionRange(0, 0);   // an op the host ignores, like the other DOM calls
        Renderer.Flush();
    }
}

/// <summary>Element.GetTextSelection, SetTextSelection and Html.SelectedText.</summary>
public class TextSelectionTests : RendererTest
{
    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private readonly Element before;
    private readonly Element bold;
    private readonly Element quote;
    private readonly Element after;
    private readonly Element empty;

    public TextSelectionTests()
    {
        // Not in field initializers: those run before the base class sets the renderer up.
        before = P("before ");
        bold = new Element("b", "bold");
        quote = P("some ", bold, " text");
        after = P(" after");
        empty = Div();
        App.Mount(new Lambda(() => Div(before, quote, after, empty)), "#app");
    }

    private static (int, int, bool)? Read(Element element) =>
        element.GetTextSelection() is { } range ? (range.Start, range.End, range.IsBackward) : null;

    [Fact]
    public void Nothing_is_selected_at_first()
    {
        Assert.Null(Read(quote));
        Assert.Equal("", SelectedText());
    }

    [Fact]
    public void Each_element_sees_its_own_part()
    {
        quote.SetTextSelection(3, 7);

        Assert.Equal((3, 7, false), Read(quote));
        Assert.Equal((0, 2, false), Read(bold));
        Assert.Null(Read(before));
        Assert.Null(Read(after));
        Assert.Equal("e bo", SelectedText());
        quote.SetTextSelection(new SelectionRange(6, 8, isBackward: true));
        Assert.Equal((1, 3, true), Read(bold));
    }

    [Theory]
    [InlineData(99, 99, 14, 14)]
    [InlineData(2, 99, 2, 14)]
    [InlineData(4, 1, 1, 1)]
    public void Indexes_are_cut_as_in_a_text_field(int start, int end, int expectedStart, int expectedEnd)
    {
        quote.SetTextSelection(start, end);

        Assert.Equal((expectedStart, expectedEnd, false), Read(quote));
    }

    [Fact]
    public void A_caret_goes_into_an_element_without_text()
    {
        empty.SetTextSelection(3, 3);

        Assert.Equal((0, 0, false), Read(empty));
        Assert.Null(Read(after));
    }

    [Fact]
    public void Refused_while_building_and_on_a_host_without_it()
    {
        Assert.Contains("DOM reads", Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Span(SelectedText())), "#app")).Message);

        Renderer.Reset();
        Renderer.Initialize(new NoReads());

        Assert.Contains("ITextSelectionHost", Assert.Throws<NotSupportedException>(() => quote.GetTextSelection()).Message);
    }

    private sealed class NoReads : IDomHost
    {
        public void ApplyBatch(ReadOnlySpan<byte> ops)
        {
        }
    }
}

/// <summary>The page's text selection through the public test renderer, with a button that quotes it.</summary>
public class TextSelectionTestRendererTests
{
    private sealed class Quote : Component
    {
        public Signal<string> Quoted { get; } = new("");

        public Signal<bool> Shown { get; } = new(true);

        public Element Article { get; private set; } = null!;

        protected override Node Build()
        {
            OnDocument("selectionchange", _ => Quoted.Value = Article.GetTextSelection() is { IsCollapsed: false } ? SelectedText() : "");
            return Div(When(() => Shown.Value, () => Article = P("Read ", new Element("i", "this"))), new Element("q", Text(() => Quoted.Value)));
        }
    }

    [Fact]
    public void A_selection_the_user_makes_is_read()
    {
        using var r = TestRenderer.Render(new Quote());

        r.SelectText(r.Find("p"), 3, 7, backward: true);
        r.DispatchDocument(new DomEvent("selectionchange"));

        Assert.Equal("d th", r.Find("q").Text);
        var selection = r.Find("i").TextSelection!.Value;
        Assert.Equal((0, 2, true), (selection.Start, selection.End, selection.IsBackward));
    }

    [Fact]
    public void A_removed_element_has_no_selection()
    {
        var quote = new Quote();
        using var r = TestRenderer.Render(quote);
        r.SelectText(r.Find("p"), 0, 4);

        quote.Shown.Value = false;

        Assert.Null(quote.Article.GetTextSelection());
        quote.Article.SetTextSelection(0, 1);   // nothing to select in
        Assert.Null(r.Find("div").TextSelection);
    }

    [Fact]
    public void SelectText_checks_its_arguments()
    {
        using var r = TestRenderer.Render(new Quote());
        var p = r.Find("p");

        Assert.Throws<ArgumentNullException>(() => r.SelectText(null!, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.SelectText(p, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.SelectText(p, 0, -1));
    }
}

/// <summary>The same through the public test renderer, with the fields that need it.</summary>
public class SelectionRangeTestRendererTests
{
    private sealed class Chips : Component
    {
        public Signal<int> Count { get; } = new(2);

        public Signal<string> Query { get; } = new("");

        protected override Node Build()
        {
            Element input = null!;
            return input = Input(Value(() => Query.Value), OnInput(e => Query.Value = e.Value), OnKeyDown(e =>
            {
                if (e.Key == "Backspace" && input.GetSelectionRange() is { Start: 0, End: 0 })
                {
                    Count.Value--;
                }
            }));
        }
    }

    [Fact]
    public void Backspace_removes_a_chip_only_with_the_caret_at_the_start()
    {
        var chips = new Chips();
        using var r = TestRenderer.Render(chips);
        var input = r.Find("input");

        r.Input(input, "ab");
        Assert.Equal(2, input.Selection!.Value.Start);
        r.KeyDown(input, "Backspace");
        Assert.Equal(2, chips.Count.Value);

        r.Select(input, 0, 2);   // selected text: Backspace deletes that
        r.KeyDown(input, "Backspace");
        Assert.Equal(2, chips.Count.Value);

        r.Select(input, 0, 0);
        r.KeyDown(input, "Backspace");
        Assert.Equal(1, chips.Count.Value);
    }

    [Fact]
    public void Select_checks_its_arguments()
    {
        using var r = TestRenderer.Render(new Chips());
        var input = r.Find("input");

        Assert.Throws<ArgumentNullException>(() => r.Select(null!, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Select(input, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Select(input, 0, -1));
    }

    private sealed class Number : Component
    {
        protected override Node Build() => Input(Type("number"));
    }

    [Fact]
    public void A_field_without_a_selection_says_so()
    {
        using var r = TestRenderer.Render(new Number());
        var input = r.Find("input");

        Assert.Null(input.Selection);
        Assert.Contains("no selection", Assert.Throws<InvalidOperationException>(() => r.Select(input, 0, 0)).Message);
    }
}
