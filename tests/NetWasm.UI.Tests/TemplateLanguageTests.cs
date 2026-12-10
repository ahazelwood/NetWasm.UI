using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// Template control flow: @switch and one-line blocks. Rendered through the components generated
/// from Templates/*.nwui, plus generator checks.
/// </summary>
public partial class TemplateTests
{
    // ---- @switch ----

    [Fact]
    public void Switch_shows_the_matching_case_and_keeps_it_while_it_still_matches()
    {
        var steps = new Steps();
        App.Mount(steps, "#app");
        var root = Dom.Query("div")!;
        Assert.Equal("first", Dom.Query("p")!.Children[0].Text);

        steps.Step.Value = 1;
        var middle = Dom.Query("p", Has("middle"))!;
        Assert.Equal("<p class=\"middle\">middle 1</p>", middle.ToHtml());

        // Stacked labels share a body: 1 → 2 keeps the branch, and its reactive text follows.
        steps.Step.Value = 2;
        Assert.Same(middle, Dom.Query("p", Has("middle")));
        Assert.Equal("<p class=\"middle\">middle 2</p>", middle.ToHtml());

        // A 'when' clause is part of the selector: it re-runs when Loud changes.
        steps.Step.Value = 5;
        Assert.NotNull(Dom.Query("p", Has("other")));
        steps.Loud.Value = true;
        Assert.NotNull(Dom.Query("p", Has("loud")));
        Assert.Null(Dom.Query("p", Has("other")));

        steps.Step.Value = 0;
        Assert.Single(root.Children, c => c.Tag == "p");
        Assert.NotNull(Dom.Query("p", Has("first")));
    }

    [Fact]
    public void Switch_case_bodies_can_use_pattern_variables_and_unmatched_values_show_nothing()
    {
        App.Mount(new Steps(), "#app");

        var items = Dom.QueryAll("li");
        Assert.Equal("<li><b>circle 2</b><!----><!----></li>", items[0].ToHtml());   // anchors of the two cases
        Assert.Equal("<li><!----><i>square</i><!----></li>", items[1].ToHtml());
        Assert.Equal("<li><!----><!----></li>", items[2].ToHtml());
    }

    [Fact]
    public void Switch_compiles_to_one_selector_with_a_switch_statement()
    {
        const string template =
            "<div>\n  @switch (Kind) animate-exit {\n    @case \"a\":\n      <p>a</p>\n    case \"b\" or \"c\":\n      <p>b</p>\n  }\n</div>";
        var result = TemplateCompiler.Compile("C:\\p\\Sw.nwui", template, "App", "C:\\p\\");
        Assert.Null(result.Diagnostic?.Message);

        Assert.Contains("global::NetWasm.UI.TemplateRuntime.AnimatedChain(() => { switch (", result.Source);
        Assert.Contains("case \"a\":", result.Source);
        Assert.Contains("case \"b\" or \"c\":", result.Source);
        Assert.Contains("default: return -1;", result.Source);
    }

    [Fact]
    public void Switch_can_be_written_on_one_line()
    {
        const string template =
            "<div>@switch (N % 3) { case 0: <span>zero</span> case 1 or 2: <span>some</span> default: <span>other</span> }</div>";
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("case 1 or 2:", result.Source);
        Assert.Contains("default: return 2;", result.Source);
    }

    [Theory]
    [InlineData("<div>@if (Ok) { <span>a</span> } else if (!Ok) { <i>b</i> } else { <b>c</b> }</div>")]
    [InlineData("<ul>@foreach (var n in Items) { <li>@n</li> }</ul>")]
    [InlineData("<p>@if (Ok) { Hello }</p>")]
    public void Blocks_can_be_written_on_one_line(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
    }

    [Fact]
    public void Text_in_a_one_line_block_keeps_its_spaces()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", "<p>@if (Ok) { Hello }</p>", "App", "C:\\p\\");

        Assert.Contains("\" Hello \"", result.Source);
    }

    [Theory]
    [InlineData("<div>@switch (x) { }</div>", "at least one")]
    [InlineData("<div>@switch (x) { case 1: <p/><p/> }</div>", "exactly one root node")]
    [InlineData("<div>@switch (x) { default: <p/> default: <i/> }</div>", "more than one 'default'")]
    [InlineData("<div>@switch (x) { <p/> }</div>", "Expected 'case' or 'default'")]
    [InlineData("<div>@switch (x) { case 1 <p/> }</div>", "Expected ':'")]
    [InlineData("@switch (x) { case 1: <p/> }", "cannot be the only content")]
    public void Switch_errors_point_at_the_template(string template, string message)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.NotNull(result.Diagnostic);
        Assert.Contains(message, result.Diagnostic!.Message);
    }

    // The text a paragraph shows: tags and anchors removed, spaces collapsed.
    private string Shown(string cls) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(Dom.Query("p", Has(cls))!.ToHtml(), "<[^>]*>", " "), @"\s+", " ").Trim();

    [Fact]
    public void Switch_text_bodies_end_at_the_next_label_and_prose_stays_text()
    {
        var forms = new SwitchForms();
        App.Mount(forms, "#app");

        // One line, several lines, and '@case' after text: each case has its own text.
        Assert.Equal("One", Shown("text"));
        Assert.Equal("One", Shown("lines"));
        Assert.Equal("just in case you wonder", Shown("prose"));

        forms.N.Value = 2;
        Assert.Equal("Two", Shown("text"));
        Assert.Equal("Two", Shown("lines"));
        Assert.Equal("take a break; then go", Shown("prose"));   // not a 'break;' of the switch: no label follows

        forms.N.Value = 3;
        Assert.Equal("Three", Shown("text"));
        forms.N.Value = 7;
        Assert.Equal("Many", Shown("text"));
    }

    [Fact]
    public void Switch_accepts_one_line_break_and_comments_between_labels()
    {
        var forms = new SwitchForms();
        App.Mount(forms, "#app");
        Assert.Contains("<b>one</b>", Dom.Query("p", Has("break"))!.ToHtml());
        Assert.Contains("<b>small</b>", Dom.Query("p", Has("comments"))!.ToHtml());

        // 'case 1: @* … *@ case 2:' are stacked labels sharing one body, not an empty case 1.
        forms.N.Value = 2;
        Assert.Contains("<i>two</i>", Dom.Query("p", Has("break"))!.ToHtml());
        Assert.Contains("<b>small</b>", Dom.Query("p", Has("comments"))!.ToHtml());

        forms.N.Value = 9;
        Assert.Contains("<i>big</i>", Dom.Query("p", Has("comments"))!.ToHtml());
    }

    [Fact]
    public void An_empty_if_block_renders_nothing()
    {
        var forms = new SwitchForms();
        App.Mount(forms, "#app");
        Assert.Equal("ready", Shown("empty"));

        forms.Busy.Value = true;
        Assert.Equal(string.Empty, Shown("empty"));
    }

    [Theory]
    [InlineData("<p>@if (Busy) { } else { <b>ready</b> }</p>")]
    [InlineData("<p>@if (Busy) {\n} else {\n  <b>ready</b>\n}</p>")]
    [InlineData("<p>@if (Busy) { <b>busy</b> } else { }</p>")]
    public void Empty_if_blocks_compile(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Empty.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
    }

    [Theory]
    [InlineData("<div>@switch (x) { case 1: <p/> break; case 2: <i/> }</div>")]
    [InlineData("<div>@switch (x) { @* a *@ case 1: <p/> }</div>")]
    [InlineData("<div>@switch (x) { <!-- a --> case 1: <p/> <!-- b --> }</div>")]
    [InlineData("<div>@switch (x) { case 1: @* a *@ case 2: <p/> }</div>")]
    public void Switch_one_line_forms_compile(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Line.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
    }

    [Fact]
    public void Case_labels_in_text_outside_a_switch_stay_text()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Text.nwui", "<p>In any case: showcase default: yes</p>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("In any case: showcase default: yes", result.Source);
    }

    // ---- text that looks like a label ----

    private static CompiledTemplate CompileSwitch(string body) =>
        TemplateCompiler.Compile("C:\\p\\Sw.nwui", "<p>@switch (N) { " + body + " }</p>", "App", "C:\\p\\");

    [Fact]
    public void Prose_shaped_like_a_label_stays_text_in_a_case_body()
    {
        var forms = new SwitchProse();
        App.Mount(forms, "#app");
        Assert.Equal("In case of doubt: call us.", Shown("doubt"));
        Assert.Equal("see", Shown("see"));                       // a literal pattern mid-line is a label: the limitation
        Assert.Equal("see case 2: details", Shown("escaped"));   // ...and the escapes for it
        Assert.Equal("One", Shown("other"));
        Assert.Equal("A default: B", Shown("last"));             // the last mid-line 'default:' is the label
        Assert.Equal("the default: blue", Shown("firm"));        // a firm 'default:' wins over a mid-line one
        Assert.Equal("A", Shown("spaced"));

        forms.N.Value = 2;
        Assert.Equal("That case closed: done.", Shown("doubt"));
        Assert.Equal("details", Shown("see"));
        Assert.Equal("see case 2: details", Shown("escaped"));
        Assert.Equal("Other", Shown("other"));
        Assert.Equal("C", Shown("last"));
        Assert.Equal("firm", Shown("firm"));
        Assert.Equal("B", Shown("spaced"));

        forms.N.Value = 3;
        Assert.Equal("showcase: yes", Shown("doubt"));
        Assert.Equal("C", Shown("spaced"));
    }

    [Fact]
    public void Labels_may_have_spaces_and_tabs_before_the_colon()
    {
        var forms = new SwitchProse();
        App.Mount(forms, "#app");
        Assert.Equal("One", Shown("aligned"));
        forms.N.Value = 2;
        Assert.Equal("two", Shown("aligned"));
        forms.N.Value = 9;
        Assert.Equal("big 9", Shown("aligned"));
        forms.N.Value = 5;
        Assert.Equal("Some", Shown("aligned"));
    }

    [Fact]
    public void A_label_right_after_a_comment_starts_the_next_case()
    {
        var forms = new SwitchProse();
        App.Mount(forms, "#app");
        Assert.Contains("<b>one</b>", Dom.Query("p", Has("glued"))!.ToHtml());
        forms.N.Value = 2;
        Assert.Contains("<i>two</i>", Dom.Query("p", Has("glued"))!.ToHtml());
    }

    [Fact]
    public void Text_in_a_case_body_is_text_never_code()
    {
        // Quotes, comment markers, '#line' and a backslash end up in a string literal, and '&lt;b&gt;' is decoded
        // once into the text "<b>" of a text node, not an element.
        var forms = new SwitchProse();
        App.Mount(forms, "#app");
        var p = Dom.Query("p", Has("literal"))!;
        Assert.Equal("\"); throw null; // */ #line 1 \\ <b> ", string.Concat(p.Children.Where(c => c.Kind == "text").Select(c => c.Text)));
        Assert.DoesNotContain(p.Children, c => c.Kind == "element");
    }

    [Fact]
    public void An_empty_foreach_body_renders_nothing()
    {
        // '{ }' compiled to a space per item before spaces inside braces stopped being content; it must keep compiling.
        App.Mount(new SwitchProse(), "#app");
        Assert.Equal("<ul class=\"none\"></ul>", Dom.Query("ul", Has("none"))!.ToHtml().Replace("<!---->", string.Empty));
    }

    [Theory]
    [InlineData("case 1: In case of doubt: call us.", "In case of doubt: call us. ")]
    [InlineData("case 1: x case closed: y", "x case closed: y ")]
    [InlineData("case 1: just in case you wonder: x", "just in case you wonder: x ")]
    [InlineData("case 1: showcase: x", "showcase: x ")]
    [InlineData("case 1: x case Foo bar: y", "x case Foo bar: y ")]                // two words: a type and a variable to C#
    [InlineData("case 1: take a break; case closed", "take a break; case closed ")]  // 'break;' counts only before a label
    [InlineData("case 1: x default:: y", "x default:: y ")]
    [InlineData("case 1: x case not sure: y", "x case not sure: y ")]              // 'not', 'and', 'or' between words
    [InlineData("case 1: x case you or I: y", "x case you or I: y ")]
    [InlineData("case 1: x case this and that: y", "x case this and that: y ")]
    [InlineData("case 1: in case\n  of: doubt", "in case of: doubt ")]               // a pattern never spans lines
    [InlineData("case 1: x case \"open: y", "x case \\\"open: y ")]                   // an unterminated string
    public void Text_that_only_looks_like_a_label_is_text(string body, string text)
    {
        var result = CompileSwitch(body);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Text(\"" + text + "\")", result.Source);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(result.Source!, @"return \d;"));
    }

    [Theory]
    [InlineData("case 1: see case 2: details", "case 2:")]                 // a literal
    [InlineData("case 1: x case \"a:b\": y", "case \"a:b\":")]              // a string with a colon
    [InlineData("case 1: x case 'c': y", "case 'c':")]
    [InlineData("case 1: x case Color.Red: y", "case Color.Red:")]          // a dotted name
    [InlineData("case 1: x case global::A.B: y", "case global::A.B:")]
    [InlineData("case 1: x case > 3 and < 9: y", "case > 3 and < 9:")]      // operators
    [InlineData("case 1: x case not null: y", "case not null:")]            // 'not', 'and', 'or' with a part that is code
    [InlineData("case 1: x case > 0 and < 10: y", "case > 0 and < 10:")]
    [InlineData("case 1: x case 1 or 2: y", "case 1 or 2:")]
    [InlineData("case 1: x case not Color.Red: y", "case not Color.Red:")]
    [InlineData("case 1: x case A or (B): y", "case A or (B):")]
    [InlineData("case 1: x case (1): y", "case (1):")]
    [InlineData("case 1: x case { Length: 2 }: y", "case { Length: 2 }:")]
    [InlineData("case 1: x case y when y > 1: z", "case y when y > 1:")]  // a 'when' clause
    [InlineData("case 1: x case var v: y", "case var v:")]
    [InlineData("case 1: x case true: y", "case true:")]
    [InlineData("case 1: x\n  case closed: y", "case closed:")]            // first on a new line: any complete label
    [InlineData("case 1: @X case 2: y", "case 2:")]                         // after an expression
    [InlineData("case 1: x break; case 2: y", "case 2:")]
    [InlineData("case 1: <b/> case closed: y", "case closed:")]            // after markup: any label
    [InlineData("case 1 : A case 2 : B", "case 2:")]                        // spaces before the colon
    [InlineData("case 1: A\tcase 2\t\t: B", "case 2:")]
    [InlineData("case 1: x @case Foo: y", "case Foo:")]                     // '@case' is always a label
    [InlineData("case 1 // one\n : <b/>", "case 1 // one\n:")]              // a line comment doesn't swallow the ':'
    public void A_label_after_text_that_looks_like_code_starts_the_next_case(string body, string label)
    {
        var result = CompileSwitch(body);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains(label, result.Source);
    }

    [Theory]
    [InlineData("case 1: One default: Other", "\"Other \"")]
    [InlineData("case 1: A default: B default: C", "\"A default: B \"")]   // the last mid-line one
    [InlineData("case 1: One default : Other", "\"Other \"")]
    [InlineData("case 1: x default\t: y", "\"y \"")]
    [InlineData("case 1: A @default: B default: C", "\"B default: C \"")]   // '@default' is firm and wins
    public void A_mid_line_default_is_the_label_unless_a_firm_one_exists(string body, string text)
    {
        var result = CompileSwitch(body);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("return 0; default: return 1;", result.Source);
        Assert.Contains(text, result.Source);
    }

    [Theory]
    [InlineData("case 1: <b/> default: <i/> default: <u/>", "more than one 'default'")]   // two firm defaults
    [InlineData("case 1: <b/> default: default: <i/>", "more than one 'default'")]        // stacked
    [InlineData("case 1: x\n default: <i/>\n default: <u/>", "more than one 'default'")]
    [InlineData("case 1: <b/> @* open", "Unterminated Razor comment")]
    [InlineData("@* open", "Unterminated Razor comment")]
    [InlineData("<!-- open", "Unterminated HTML comment")]
    [InlineData("case 1: <b/> <!-- open", "Unterminated HTML comment")]
    [InlineData("case \"open: <b/>", "Expected ':'")]
    [InlineData("case 1: <b>x</b> case closed", "Expected ':'")]
    [InlineData("case 1: x @case closed", "Expected ':'")]
    [InlineData("case 1: @x more case 2: <i/>", "exactly one root node")]
    public void Malformed_switches_get_a_diagnostic(string body, string message)
    {
        var result = CompileSwitch(body);

        Assert.NotNull(result.Diagnostic);
        Assert.Contains(message, result.Diagnostic!.Message);
    }

    [Theory]
    [InlineData("<div>@switch (N) { case 1: <p/>")]
    [InlineData("<div>@switch (N) {")]
    [InlineData("<div>@switch (N)")]
    [InlineData("<div>@switch (N) { case 1")]
    [InlineData("<div>@switch (N) { default")]
    [InlineData("<div>@switch (N) { case 1: x break")]
    [InlineData("<div>@switch (N) { case 1: x case")]
    [InlineData("<div>@switch (N) { case 1: x default")]
    [InlineData("<div>@switch (N) { case 1: x @")]
    [InlineData("<div>@switch (N) { case (1: <p/> }</div>")]
    [InlineData("<p>@case 1: x</p>")]
    [InlineData("<p>@default: x</p>")]
    public void Unterminated_switches_get_a_diagnostic_not_an_exception(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.NotNull(result.Diagnostic);
    }

    [Fact]
    public void Long_text_bodies_full_of_label_words_compile_in_linear_time()
    {
        // Each "case" in a text body is checked for a label; the check reads only its own line (and in the middle of
        // a line a bounded part of it), so 20,000 of them take milliseconds rather than a full scan each.
        var words = string.Concat(System.Linq.Enumerable.Repeat(" in case it's", 20000));
        var lines = string.Concat(System.Linq.Enumerable.Repeat(" case (\n", 20000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.Null(CompileSwitch("case 1: x" + words + " case 2: y").Diagnostic?.Message);
        Assert.Null(CompileSwitch("case 1: x" + lines).Diagnostic?.Message);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Nested_switches_that_reread_their_body_are_parsed_once_each()
    {
        // A switch with a mid-line 'default:' and a firm one reads its body twice; a nested switch is kept from the
        // first read, so 20 levels don't read the innermost 2^20 times.
        var template = "<b/>";
        for (var i = 0; i < 20; i++)
        {
            template = "<div>@switch (N) {\n case 1: x default: y\n default:\n " + template + "\n}</div>";
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = TemplateCompiler.Compile("C:\\p\\Deep.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("\"x default: y\"", result.Source);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void An_empty_case_renders_nothing_and_stacked_labels_share_the_next_body()
    {
        var forms = new SwitchProse();
        App.Mount(forms, "#app");
        Assert.Equal(string.Empty, Shown("emptycase"));   // 'case 1: break;'
        forms.N.Value = 2;
        Assert.Equal("two", Shown("emptycase"));          // 'case 2: case 3:' share '<b>two</b>'
        forms.N.Value = 3;
        Assert.Equal("two", Shown("emptycase"));
        forms.N.Value = 4;
        Assert.Equal(string.Empty, Shown("emptycase"));   // 'case 4:' right before the '}'
        Assert.Equal(string.Empty, Shown("emptydefault")); // 'default:' with nothing after it
        forms.N.Value = 1;
        Assert.Equal("one", Shown("emptydefault"));
    }

    [Theory]
    [InlineData("case 1: }")]
    [InlineData("case 1: break; case 2: <i/>")]
    [InlineData("case 1:break; case 2: <i/>")]          // not the text "break;"
    [InlineData("case 1: case 2: }")]
    [InlineData("case 1: <b/> default:")]
    [InlineData("case 1: <b/> default: break;")]
    [InlineData("case Circle c: break;")]
    public void Empty_cases_compile_and_render_nothing(string body)
    {
        var result = CompileSwitch(body.EndsWith("}") ? body.Substring(0, body.Length - 1) : body);

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Text(\"\")", result.Source);
    }

    [Theory]
    [InlineData("<ul>@foreach (var x in Xs) { }</ul>")]
    [InlineData("<ul>@foreach (var x in Xs) {}</ul>")]
    [InlineData("<ul>@foreach (var x in Xs) {\n}</ul>")]
    [InlineData("<p>@if (A) { } else if (B) { } else { }</p>")]
    [InlineData("<p>@if (A) {\t}</p>")]
    [InlineData("<p>@if (A) {\r\n}</p>")]
    [InlineData("<p>@if (A) { @* c *@ }</p>")]
    [InlineData("<p>@if (A) { <!-- c --> }</p>")]
    public void Whitespace_only_blocks_compile_and_render_nothing(string template)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Empty.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains("Text(\"\")", result.Source);
    }

    [Theory]
    [InlineData("<p>@if (A) { Hello }</p>", "\" Hello \"")]
    [InlineData("<p>@if (A) {Hello}</p>", "\"Hello\"")]
    [InlineData("<p>@if (A) {\r\n  <b>a</b>\r\n} else {\r\n  <i>b</i>\r\n}</p>", "When(")]
    [InlineData("<ul>@foreach (var x in Xs) { <li>@x</li> }</ul>", "Rows(")]
    [InlineData("<div>@if (A) { <b>in case of doubt: ask</b> }</div>", "When(")]
    [InlineData("<div>case 1: text default: more break; here</div>", "case 1: text default: more break; here")]
    public void Templates_without_a_switch_compile_as_on_main(string template, string expected)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Main.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Diagnostic?.Message);
        Assert.Contains(expected, result.Source);
    }
}
