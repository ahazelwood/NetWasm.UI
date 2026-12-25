using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Deeply nested markup must become a template error, never a stack overflow: an overflow can't be caught,
/// so it would take the whole compiler process down. The parser has two limits: TemplateParser.MaxCodeDepth
/// for the constructs that nest the generated C# (blocks, components, &lt;template&gt;), and
/// TemplateParser.MaxDepth for everything, plain HTML/SVG elements included. The parser and emitter also check
/// the remaining stack as a backstop for hosts with small stacks.
/// </summary>
public class TemplateNestingTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const int MaxCode = TemplateParser.MaxCodeDepth;
    private const int MaxTotal = TemplateParser.MaxDepth;
    private const string Q = "\"";

    private static readonly string CodeMessage = $"nested more than {MaxCode} levels deep (counting @if, @foreach, @switch, components and <template>)";
    private static readonly string TotalMessage = $"Markup is nested more than {MaxTotal} levels deep";

    // Constructs that only nest plain elements: limited by MaxDepth alone.
    public static TheoryData<string> PlainConstructs => new() { "div", "svg", "dynamicdiv" };

    // Constructs that nest the generated C#: limited by MaxCodeDepth first.
    public static TheoryData<string> CodeConstructs => new()
    {
        "if", "ifelse", "foreach", "switch", "component", "slot", "contextslot", "errorboundary", "suspense", "template", "mixed",
    };

    // One level of each construct, as (opening, closing) markup around the next level.
    private static (string Open, string Close) Level(string kind, int i) => kind switch
    {
        "div" => ("<div>", "</div>"),
        "svg" => ("<g>", "</g>"),
        "dynamicdiv" => ($"<div class={Q}@C{Q}>@C ", "</div>"),
        "if" => ("@if (Flag) {\n<div>", "</div>\n}\n"),
        "ifelse" => ("@if (Flag) {\n<div>", "</div>\n} else {\n<span>no</span>\n}\n"),
        "switch" => ("@switch (Flag) {\ncase true:\n<div>", "</div>\ncase false: <i>f</i>\n}\n"),
        "foreach" => ($"@foreach (var a{i} in Items) {{\n<div>", "</div>\n}\n"),
        "component" => ("<Box>", "</Box>"),
        "slot" => ($"<Box><template slot={Q}ChildContent{Q}>", "</template></Box>"),
        "contextslot" => ($"<Lister><template slot={Q}Row{Q} context={Q}r{i}{Q}>", "</template></Lister>"),
        "errorboundary" => ("<ErrorBoundary><div>", $"</div><template slot={Q}Fallback{Q} context={Q}e{i}{Q}><p>err</p></template></ErrorBoundary>"),
        "suspense" => ("<Suspense><div>", $"</div><template slot={Q}Fallback{Q}><p>wait</p></template></Suspense>"),
        "template" => ("<template><div>", "</div></template>"),
        "mixed" => Level(new[] { "div", "if", "foreach", "slot", "contextslot", "errorboundary" }[i % 6], i),
        _ => throw new System.ArgumentException(kind),
    };

    /// <summary>
    /// A template nested exactly <paramref name="levels"/> deep, counted on the code counter when
    /// <paramref name="code"/> is true and on the total counter otherwise (the root element and the
    /// innermost &lt;b&gt; count as two total levels).
    /// </summary>
    internal static string Nested(string kind, int levels, bool code)
    {
        var open = new System.Text.StringBuilder();
        var closes = new List<string>();
        var total = 2;
        var codeLevels = 0;
        var codePeak = 0;
        var i = 0;
        while ((code ? System.Math.Max(codeLevels, codePeak) : total) < levels)
        {
            var (o, c) = Level(kind, i++);
            var (t, k) = (CountLevels(o), CountCodeLevels(o));

            // A Fallback <template> in the closing markup sits inside the component, one code level below it.
            var peak = c.Contains("<template") ? k + 1 : k;
            if (code ? codeLevels + peak > levels : total + t > levels)
            {
                // Top up with one level of the counted kind to land exactly on the requested depth.
                (o, c) = code ? ("<Box>", "</Box>") : kind == "svg" ? ("<g>", "</g>") : ("<div>", "</div>");
                (t, k, peak) = (1, code ? 1 : 0, code ? 1 : 0);
            }

            open.Append(o);
            closes.Add(c);
            codePeak = System.Math.Max(codePeak, codeLevels + peak);
            total += t;
            codeLevels += k;
        }

        Assert.Equal(levels, code ? System.Math.Max(codeLevels, codePeak) : total);
        closes.Reverse();
        return Wrap(kind == "svg" ? "svg" : "div", open.ToString(), string.Concat(closes));
    }

    private static string Wrap(string root, string open, string close) =>
        $"<{root}>\n{open}<b>x</b>{close}</{root}>\n@code {{\n    public bool Flag {{ get; set; }}\n    public List<int> Items {{ get; }} = new();\n    public string C {{ get; set; }} = {Q}{Q};\n}}\n";

    private static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    // Elements (not counting closing tags) plus '{' blocks in a fragment of markup.
    private static int CountLevels(string markup)
    {
        var n = 0;
        for (var k = 0; k < markup.Length; k++)
        {
            if ((markup[k] == '<' && k + 1 < markup.Length && char.IsLetter(markup[k + 1])) || markup[k] == '{')
            {
                n++;
            }
        }

        return n;
    }

    // '{' blocks, components and <template> elements in a fragment of markup.
    private static int CountCodeLevels(string markup)
    {
        var n = 0;
        for (var k = 0; k < markup.Length; k++)
        {
            if (markup[k] == '{'
                || (markup[k] == '<' && k + 1 < markup.Length && char.IsUpper(markup[k + 1]))
                || string.CompareOrdinal(markup, k, "<template", 0, 9) == 0)
            {
                n++;
            }
        }

        return n;
    }

    private static CompiledTemplate Compile(string text) =>
        TemplateCompiler.Compile("C:\\p\\Deep.nwui", text, "App", "C:\\p\\");

    private static void AssertCompiles(string text)
    {
        // 1 MB is the default thread stack on 64-bit Windows; generator hosts don't go below it.
        var result = OnThread(1024 * 1024, () => Compile(text));

        Assert.Null(result.Diagnostic);
        Assert.NotNull(result.Source);
    }

    private static void AssertNestingError(string text, string message, int expectedStart)
    {
        var result = Compile(text);

        Assert.Null(result.Source);
        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains(message, result.Diagnostic.Message);
        Assert.Contains("split it into components", result.Diagnostic.Message);
        Assert.Equal(expectedStart, result.Diagnostic.Span.Start);
    }

    /// <summary>Runs <paramref name="action"/> on a thread with a small stack, like a constrained build host.</summary>
    private static T OnThread<T>(int stackBytes, System.Func<T> action)
    {
        T result = default!;
        System.Exception? error = null;
        var thread = new System.Threading.Thread(
            () =>
            {
                try
                {
                    result = action();
                }
                catch (System.Exception ex)
                {
                    error = ex;
                }
            },
            stackBytes);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw new System.InvalidOperationException("The action threw on the small-stack thread.", error);
        }

        return result;
    }

    /// <summary>
    /// Runs <paramref name="action"/> with only <see cref="SmallStackBudget"/> bytes of stack left before
    /// <c>EnsureSufficientExecutionStack</c> throws: a host with too small a stack for the deepest allowed template.
    /// </summary>
    /// <remarks>
    /// A small thread doesn't give a fixed budget: thread sizes are rounded (to 64 KB on Windows), and the generator's
    /// frames shrink several times over once the JIT optimizes it, so on a 192 KB thread the deepest allowed template
    /// fit or not depending on which tests had run first (#148). This measures the stack left above the check's
    /// threshold, uses up all but the budget and runs the action there. Code coverage's instrumentation enlarges the
    /// frames past this fixed budget, so tests that pair a deep template with a <see cref="Shallow"/> one take theirs
    /// from <see cref="DepthBudget"/> instead.
    /// </remarks>
    internal static T OnSmallStack<T>(System.Func<T> action) => OnSmallStack(SmallStackBudget / StackChunk, action);

    /// <summary>
    /// Runs <paramref name="action"/> with only <paramref name="chunks"/> chunks of stack left before
    /// <c>EnsureSufficientExecutionStack</c> throws.
    /// </summary>
    internal static T OnSmallStack<T>(int chunks, System.Func<T> action) => OnThread(1024 * 1024, () =>
    {
        T result = default!;
        var free = UseStack(int.MaxValue, null);
        UseStack(free - chunks, () => result = action());
        return result;
    });

    /// <summary>
    /// A stack budget, in chunks, at which <paramref name="deepTrips"/> holds for a template at the nesting limit and
    /// <paramref name="shallowFits"/> holds for a shallow one: what a test of the stack checks needs, measured now.
    /// </summary>
    /// <remarks>
    /// A fixed budget can't serve every run: the generator's frames are several times larger before the JIT optimizes
    /// it, and larger again under code coverage's instrumentation, so a fixed budget that is small enough for the deep
    /// template to trip is, in some runs, too small for the shallow one, depending on which tests ran first. This
    /// measures the least each needs and takes the geometric mean, which stays between them when the JIT shrinks both
    /// by the same factor. Measuring runs the generator a few dozen times, so the JIT may optimize it partway: the
    /// shallow template is measured first, then the deep one, and both are checked at the budget; if the frames moved
    /// under them, it is measured again. A second round sees optimized code; three rounds bound it.
    /// </remarks>
    private int DepthBudget(System.Func<bool> deepTrips, System.Func<bool> shallowFits)
    {
        for (var round = 1; ; round++)
        {
            var shallow = ChunksNeeded(shallowFits);
            var deep = ChunksNeeded(() => !deepTrips());
            var budget = (int)System.Math.Sqrt((double)shallow * deep);
            var holds = Holds(budget, deepTrips) && Holds(budget, shallowFits);

            // In the test's output, so a failure shows the numbers it was measured with.
            output.WriteLine(
                $"Stack budget, round {round}: the shallow template needs {shallow * StackChunk} bytes, the deep one fits " +
                $"from {deep * StackChunk}; budget {budget * StackChunk}, {(holds ? "holds" : "did not hold")}.");
            if (holds || round == 3)
            {
                return budget;
            }
        }
    }

    // The fewest chunks `fits` holds with, by bisection (it holds with more if it holds with fewer); one more than the
    // whole thread's free stack if it never does.
    private static int ChunksNeeded(System.Func<bool> fits)
    {
        var fails = 0;
        var holds = FreeChunks;
        if (!Holds(holds, fits))
        {
            return holds + 1;
        }

        while (holds - fails > 1)
        {
            var mid = fails + ((holds - fails) / 2);
            if (Holds(mid, fits))
            {
                holds = mid;
            }
            else
            {
                fails = mid;
            }
        }

        return holds;
    }

    // An exception that escapes the action (OnThread rethrows it) counts as not holding: the test's own asserts then
    // report it at the chosen budget.
    private static bool Holds(int chunks, System.Func<bool> check)
    {
        try
        {
            return OnSmallStack(chunks, check);
        }
        catch (System.InvalidOperationException)
        {
            return false;
        }
    }

    // The chunks a 1 MB thread has above the check's threshold, read once.
    private static readonly int FreeChunks = OnThread(1024 * 1024, () => UseStack(int.MaxValue, null));

    /// <summary>The shallowest template of <paramref name="kind"/>: one code level, or two levels in all.</summary>
    internal static string Shallow(string kind, bool code) => Nested(kind, code ? 1 : 2, code);

    // Measured on Windows and Linux x64, with tiered compilation on and off: optimized code needs at least 13 KB for
    // the deepest allowed template, and unoptimized code at most 7 KB for a shallow one. The JIT never optimizes a
    // Debug build of the generator: there the numbers are 140 KB and 12 KB.
    private static readonly int SmallStackBudget =
        typeof(TemplateParser).Assembly.GetCustomAttributes(typeof(System.Diagnostics.DebuggableAttribute), false)
            .Cast<System.Diagnostics.DebuggableAttribute>().Any(a => a.IsJITOptimizerDisabled) ? 40 * 1024 : 10 * 1024;

    private const int StackChunk = 256;

    // Uses up to `chunks` chunks of stack (fewer if the check's threshold comes first), then runs `action`, and returns
    // the number used. Measuring and running go through this same frame, so the budget is exact to a chunk.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int UseStack(int chunks, System.Action? action)
    {
        var used = 0;
        while (used < chunks && System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
#pragma warning disable CA2014 // stackalloc in a loop: using up the stack is the point
            System.Span<byte> chunk = stackalloc byte[StackChunk];
#pragma warning restore CA2014
            Touch(chunk);
            used++;
        }

        action?.Invoke();
        return used;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Touch(System.Span<byte> chunk) => chunk[0] = 1;

    // ---- Plain HTML/SVG elements: only the total limit applies ----

    [Theory]
    [InlineData("div", 65)]
    [InlineData("div", 100)]
    [InlineData("div", 200)]
    [InlineData("svg", 65)]
    [InlineData("svg", 100)]
    [InlineData("svg", 200)]
    public void Plain_elements_nested_past_the_code_limit_still_compile(string kind, int levels)
    {
        // Pasted HTML and exported SVG (design tools nest <g> deeply) don't nest any generated C#.
        var text = Nested(kind, levels, code: false);

        AssertCompiles(text);
        Assert.Empty(CompileGenerated(text));
    }

    [Theory]
    [MemberData(nameof(PlainConstructs))]
    public void Plain_elements_compile_at_the_total_limit(string kind) =>
        AssertCompiles(Nested(kind, MaxTotal, code: false));

    [Theory]
    [MemberData(nameof(PlainConstructs))]
    public void One_plain_element_past_the_total_limit_is_an_error_at_that_element(string kind)
    {
        var text = Nested(kind, MaxTotal + 1, code: false);

        // The innermost <b> is the level that went over.
        AssertNestingError(text, TotalMessage, text.IndexOf("<b>", System.StringComparison.Ordinal));
    }

    // ---- Blocks, components and <template>: the code limit applies ----

    [Theory]
    [MemberData(nameof(CodeConstructs))]
    public void Every_code_construct_compiles_at_the_code_limit(string kind) =>
        AssertCompiles(Nested(kind, MaxCode, code: true));

    [Theory]
    [MemberData(nameof(CodeConstructs))]
    public void One_code_level_past_the_limit_is_an_error_at_the_element_or_block_that_went_over(string kind)
    {
        var text = Nested(kind, MaxCode + 1, code: true);

        var result = Compile(text);

        Assert.Null(result.Source);
        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains(CodeMessage, result.Diagnostic.Message);
        var at = text.Substring(result.Diagnostic.Span.Start, result.Diagnostic.Span.Length);
        Assert.True(at.StartsWith("<", System.StringComparison.Ordinal) || at == "{", $"Error points at '{at}'.");
    }

    // ---- Mixed nesting ----

    [Fact]
    public void A_slot_is_two_code_levels()
    {
        // <Box><template slot> is a component plus a template: 32 of them reach the limit exactly.
        var slot = $"<Box><template slot={Q}ChildContent{Q}>";
        var end = "</template></Box>";
        AssertCompiles(Wrap("div", Repeat(slot, MaxCode / 2), Repeat(end, MaxCode / 2)));

        // One more component inside is the 65th level.
        var text = Wrap("div", Repeat(slot, MaxCode / 2) + "<Box>", "</Box>" + Repeat(end, MaxCode / 2));
        AssertNestingError(text, CodeMessage, text.LastIndexOf("<Box>", System.StringComparison.Ordinal));
    }

    [Fact]
    public void A_block_around_an_element_is_two_levels_but_one_code_level()
    {
        // 64 x "@foreach { <div>" is 64 code levels and 128 total; plain elements fill the rest up to 256.
        string Foreach(int n) => string.Concat(Enumerable.Range(0, n).Select(i => $"@foreach (var a{i} in Items) {{\n<div>"));
        string EndForeach(int n) => Repeat("</div>\n}\n", n);
        var fill = MaxTotal - 2 - (2 * MaxCode);

        var atBoth = Wrap("div", Foreach(MaxCode) + Repeat("<div>", fill), Repeat("</div>", fill) + EndForeach(MaxCode));
        AssertCompiles(atBoth);
        Assert.Empty(CompileGenerated(atBoth));

        // One more plain element: the total limit, at that element.
        var totalOver = Wrap("div", Foreach(MaxCode) + Repeat("<div>", fill + 1), Repeat("</div>", fill + 1) + EndForeach(MaxCode));
        AssertNestingError(totalOver, TotalMessage, totalOver.IndexOf("<b>", System.StringComparison.Ordinal));

        // One more block instead, with total depth to spare: the code limit, at its '{'.
        var codeOver = Wrap("div", Foreach(MaxCode + 1), EndForeach(MaxCode + 1));
        var lastBlock = codeOver.IndexOf($"var a{MaxCode} in Items) {{", System.StringComparison.Ordinal);
        AssertNestingError(codeOver, CodeMessage, codeOver.IndexOf('{', lastBlock));
    }

    [Fact]
    public void A_native_template_counts_as_code_in_any_letter_case()
    {
        // HTML tag names ignore case, and the emitter builds any-case <template> content in code too.
        AssertCompiles(Wrap("div", Repeat("<tEMPLATE><div>", MaxCode), Repeat("</div></tEMPLATE>", MaxCode)));

        var text = Wrap("div", Repeat("<tEMPLATE><div>", MaxCode + 1), Repeat("</div></tEMPLATE>", MaxCode + 1));
        AssertNestingError(text, CodeMessage, text.LastIndexOf("<tEMPLATE>", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("textarea")]
    [InlineData("title")]
    [InlineData("script")]
    [InlineData("style")]
    public void Other_elements_whose_content_is_built_in_code_count_only_towards_the_total_limit(string tag)
    {
        // Like <template>, their children are added in code, but each level nests the generated C# by one call, not a
        // lambda: at the total limit it still compiles.
        var text = Wrap("div", Repeat($"<{tag}>", MaxTotal - 2), Repeat($"</{tag}>", MaxTotal - 2)).Replace("<b>x</b>", "x");

        AssertCompiles(text);
        Assert.Empty(CompileGenerated(text));
    }

    [Fact]
    public void Blocks_under_deep_plain_markup_hit_the_total_limit()
    {
        // 250 plain elements, then blocks: the code counter is still low, the total one goes over.
        var blocks = string.Concat(Enumerable.Range(0, 10).Select(i => $"@if (Flag) {{\n<i>"));
        var text = Wrap("div", Repeat("<div>", 250) + blocks, Repeat("</i>\n}\n", 10) + Repeat("</div>", 250));

        var result = Compile(text);

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains(TotalMessage, result.Diagnostic.Message);
    }

    [Theory]
    [InlineData("} else {")]
    [InlineData("} else if (Flag) {")]
    public void Else_branches_count_like_the_if_they_belong_to(string branch)
    {
        // Each level nests inside the else branch, not the if branch, so only the else's '{' carries the levels.
        // (A branch can't hold just an @if, so each one sits in a <div>: 128 levels in all, well under the total limit.)
        var open = Repeat($"<div>@if (Flag) {{\n<i>a</i>\n{branch}\n", MaxCode);
        var close = Repeat("}\n</div>", MaxCode);

        AssertCompiles(Wrap("div", open, close));

        // One component under the 64 else levels is the 65th code level.
        var text = Wrap("div", open + "<Box>", "</Box>" + close);
        AssertNestingError(text, CodeMessage, text.IndexOf("<Box>", System.StringComparison.Ordinal));
    }

    [Fact]
    public void A_block_that_goes_over_the_total_limit_is_an_error_at_its_brace()
    {
        // The root plus 254 plain elements is 255 levels, so the block's '{' is level 256; one more element makes it 257.
        var atLimit = Wrap("div", Repeat("<div>", MaxTotal - 2) + "@if (Flag) {\n", "}\n" + Repeat("</div>", MaxTotal - 2))
            .Replace("<b>x</b>", "x");
        AssertCompiles(atLimit);

        var text = Wrap("div", Repeat("<div>", MaxTotal - 1) + "@if (Flag) {\n", "}\n" + Repeat("</div>", MaxTotal - 1))
            .Replace("<b>x</b>", "x");
        AssertNestingError(text, TotalMessage, text.IndexOf('{', text.IndexOf("@if", System.StringComparison.Ordinal)));
    }

    [Fact]
    public void Self_closing_components_and_void_elements_do_not_add_a_level()
    {
        // Nothing nests inside them, so they can sit at the bottom of a template already at both limits.
        var leaf = $"<Box /><br><img src={Q}a.png{Q}>";
        var codeText = Nested("if", MaxCode, code: true).Replace("<b>x</b>", leaf);
        var totalText = Nested("div", MaxTotal, code: false).Replace("<b>x</b>", "<b>" + leaf + "</b>");

        AssertCompiles(codeText);
        AssertCompiles(totalText);
    }

    [Fact]
    public void Sibling_subtrees_each_at_the_limits_compile()
    {
        // The counters go back down when an element or block closes, on every path.
        var code = Nested("mixed", MaxCode, code: true);
        var plain = Nested("div", MaxTotal - 1, code: false);
        var body = (string t) => t.Substring(0, t.IndexOf("\n@code", System.StringComparison.Ordinal));
        var elseIfs = "@if (Flag) {\n<i>a</i>\n}" + Repeat(" else if (Flag) {\n<i>b</i>\n}", 300) + " else {\n<i>c</i>\n}\n";

        AssertCompiles(Wrap("main", body(code) + body(code) + elseIfs + body(plain) + body(plain), string.Empty)
            .Replace("<b>x</b>", string.Empty));
    }

    // ---- Very deep input and small stacks ----

    [Theory]
    [InlineData("div", 100_000, false)]
    [InlineData("if", 50_000, true)]
    public void Very_deep_markup_is_an_error_not_a_crash(string kind, int levels, bool code)
    {
        var text = Nested(kind, levels, code);

        var result = OnThread(1024 * 1024, () => Compile(text));

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains(code ? CodeMessage : TotalMessage, result.Diagnostic.Message);
    }

    [Theory]
    [InlineData("<div>")]
    [InlineData("<Box>")]
    [InlineData("@if (Flag) {")]
    public void Deep_unclosed_markup_is_still_a_nesting_error(string open)
    {
        // Never closed: the nesting limit trips before the parser reaches the end of the file.
        var result = Compile(Repeat(open, 10_000));

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
    }

    [Theory]
    [InlineData("mixed", true)]
    [InlineData("div", false)]
    public void A_host_with_too_small_a_stack_gets_an_error_not_a_crash(string kind, bool code)
    {
        // The limits are sized for ordinary stacks; on a far smaller one the stack checks trip first.
        var text = Nested(kind, code ? MaxCode : MaxTotal, code);
        var budget = DepthBudget(() => Compile(text).Diagnostic is not null, () => Compile(Shallow(kind, code)).Diagnostic is null);

        var result = OnSmallStack(budget, () => Compile(text));

        Assert.Null(result.Source);
        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains("too deeply to compile on this build host", result.Diagnostic.Message);

        // Depth, not the small stack alone, trips them.
        Assert.Null(OnSmallStack(budget, () => Compile(Shallow(kind, code))).Diagnostic);
    }

    [Theory]
    [InlineData("div", false)]
    [InlineData("mixed", true)]
    public void Bound_inputs_with_written_ids_at_the_limit_compile_and_a_small_stack_gets_an_error(string kind, bool code)
    {
        // With model binding on, the field id passes walk the whole tree before the emitter does; they check the stack too.
        string Bound(string t) => t.Replace("<b>x</b>", "<input id=" + Q + "a" + Q + " @bind=" + Q + "x" + Q + " />");
        var text = Bound(Nested(kind, code ? MaxCode : MaxTotal, code));
        var binding = new BindSettings(true, false, null);
        CompiledTemplate CompileBound(string t) => TemplateCompiler.Compile("C:/p/Deep.nwui", t, "App", "C:/p/", binding: binding);

        Assert.Contains("<input", text);
        Assert.Null(OnThread(1024 * 1024, () => CompileBound(text)).Diagnostic);
        var budget = DepthBudget(() => CompileBound(text).Diagnostic is not null, () => CompileBound(Bound(Shallow(kind, code))).Diagnostic is null);
        var small = OnSmallStack(budget, () => CompileBound(text));
        Assert.Null(small.Source);
        Assert.Contains("too deeply to compile on this build host", small.Diagnostic!.Message);
        Assert.Null(OnSmallStack(budget, () => CompileBound(Bound(Shallow(kind, code)))).Diagnostic);
    }

    [Theory]
    [InlineData("div", false)]
    [InlineData("mixed", true)]
    [InlineData("component", true)]
    public void Looking_for_typed_literals_on_a_small_stack_finds_none_and_leaves_the_error_to_the_compile(string kind, bool code)
    {
        // Run for every template when model binding is on, before it is compiled; a stack check must not escape it.
        string Knobs(string t) => t.Replace("<b>x</b>", "<Knobs Count=" + Q + "2" + Q + " />");
        var text = Knobs(Nested(kind, code ? MaxCode : MaxTotal, code));

        Assert.Contains("<Knobs", text);
        Assert.True(OnThread(1024 * 1024, () => TemplateCompiler.HasTypedLiterals(text)));

        // On a small stack the parse runs out: none are found, and the compile reports the template.
        var budget = DepthBudget(() => !TemplateCompiler.HasTypedLiterals(text), () => TemplateCompiler.HasTypedLiterals(Knobs(Shallow(kind, code))));
        Assert.False(OnSmallStack(budget, () => TemplateCompiler.HasTypedLiterals(text)));
        Assert.Equal("NWUI002", OnSmallStack(budget, () => Compile(text)).Diagnostic!.Id);

        // Depth, not the small stack alone, hides them.
        Assert.True(OnSmallStack(budget, () => TemplateCompiler.HasTypedLiterals(Knobs(Shallow(kind, code)))));
    }

    [Theory]
    [InlineData("div", false)]
    [InlineData("dynamicdiv", false)]
    [InlineData("mixed", true)]
    [InlineData("component", true)]
    [InlineData("componenttext", true)]
    public void The_emitter_checks_the_stack_too(string kind, bool code)
    {
        // Parsed on an ordinary stack and emitted on a small one, so only the emitter's own stack checks stand
        // between the template and an overflow. Static markup recurses in BuildTemplate, components in EmitNode;
        // "componenttext" has text, not an element, at the bottom, so the emitter never reaches BuildTemplate there.
        string Template(bool deep) => kind == "componenttext"
            ? (deep ? Nested("component", MaxCode, code) : Shallow("component", code)).Replace("<b>x</b>", "x")
            : deep ? Nested(kind, code ? MaxCode : MaxTotal, code) : Shallow(kind, code);
        // Each run parses afresh on an ordinary stack (its own thread), so no run emits a file another run emitted.
        System.Func<System.Exception?> Emitting(string text) =>
            () =>
            {
                var file = OnThread(1024 * 1024, () => TemplateParser.Parse(text));
                try
                {
                    TemplateEmitter.Emit(file, text, "C:\\p\\Deep.nwui", "App", "Deep");
                    return null;
                }
                catch (System.InsufficientExecutionStackException ex)
                {
                    return ex;
                }
            };

        var deep = Emitting(Template(deep: true));
        var shallow = Emitting(Template(deep: false));
        var budget = DepthBudget(() => deep() is not null, () => shallow() is null);

        Assert.NotNull(OnSmallStack(budget, deep));
        Assert.Null(OnSmallStack(budget, shallow));
    }

    [Fact]
    public void Props_type_parameters_and_events_of_a_too_deep_template_are_skipped_quietly()
    {
        // These read other templates for their props and @typeparam; Compile reports that file's error.
        foreach (var text in new[] { "@typeparam T\n" + Nested("div", MaxTotal + 1, code: false), "@typeparam T\n" + Nested("if", MaxCode + 1, code: true) })
        {
            Assert.Empty(TemplateCompiler.PropsOf("C:\\p\\Deep.nwui", text));
            Assert.Null(TemplateCompiler.GenericComponentOf("C:\\p\\Deep.nwui", text));
            Assert.Empty(TemplateCompiler.EventsOf("C:\\p\\Deep.nwui", text));
        }
    }

    [Theory]
    [InlineData("mixed", true)]
    [InlineData("div", false)]
    public void Props_type_parameters_and_events_are_skipped_quietly_on_a_host_with_too_small_a_stack(string kind, bool code)
    {
        // Within the limits, but deeper than a small stack takes: the stack check trips, and these must not throw.
        string Template(string nested) => $"@typeparam T\n@prop string Title = {Q}{Q};\n" + nested;
        var text = Template(Nested(kind, code ? MaxCode : MaxTotal, code));

        // On an ordinary stack the template parses, so both have something to report.
        Assert.NotEmpty(OnThread(1024 * 1024, () => TemplateCompiler.PropsOf("C:\\p\\Deep.nwui", text).ToList()));
        Assert.NotNull(OnThread(1024 * 1024, () => TemplateCompiler.GenericComponentOf("C:\\p\\Deep.nwui", text)));

        Assert.Empty(OnSmallStack(() => TemplateCompiler.PropsOf("C:\\p\\Deep.nwui", text).ToList()));
        Assert.Null(OnSmallStack(() => TemplateCompiler.GenericComponentOf("C:\\p\\Deep.nwui", text)));

        // The template's events (#105) too: on an ordinary stack at least the class itself ("Deep."), on a small
        // one nothing, rather than an exception that would fail every template's output.
        Assert.NotEmpty(OnThread(1024 * 1024, () => TemplateCompiler.EventsOf("C:\\p\\Deep.nwui", text).ToList()));
        Assert.Empty(OnSmallStack(() => TemplateCompiler.EventsOf("C:\\p\\Deep.nwui", text).ToList()));

        // A shallow template still has all three on the small stack.
        var shallow = Template(Shallow(kind, code));
        Assert.NotEmpty(OnSmallStack(() => TemplateCompiler.PropsOf("C:\\p\\Deep.nwui", shallow).ToList()));
        Assert.NotNull(OnSmallStack(() => TemplateCompiler.GenericComponentOf("C:\\p\\Deep.nwui", shallow)));
        Assert.NotEmpty(OnSmallStack(() => TemplateCompiler.EventsOf("C:\\p\\Deep.nwui", shallow).ToList()));
    }

    [Theory]
    [InlineData("mixed", true)]
    [InlineData("div", false)]
    public void A_component_stub_is_skipped_quietly_on_a_host_with_too_small_a_stack(string kind, bool code)
    {
        // Declared for the typing pass for every template when model binding is on; Compile reports the error.
        string Template(string nested) => "@prop int Step = 0;\n" + nested;
        var text = Template(Nested(kind, code ? MaxCode : MaxTotal, code));

        Assert.Contains("Step", OnThread(1024 * 1024, () => TemplateCompiler.ComponentStubOf("C:\\p\\Deep.nwui", text, "App", "C:\\p\\")));
        Assert.Null(OnSmallStack(() => TemplateCompiler.ComponentStubOf("C:\\p\\Deep.nwui", text, "App", "C:\\p\\")));

        // A shallow template still has its stub on the small stack.
        var shallow = Template(Shallow(kind, code));
        Assert.Contains("Step", OnSmallStack(() => TemplateCompiler.ComponentStubOf("C:\\p\\Deep.nwui", shallow, "App", "C:\\p\\")));
    }

    [Fact]
    public void The_generator_reports_too_deep_markup_against_the_template()
    {
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Deep.nwui", Nested("div", 5_000, code: false)) });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        var error = Assert.Single(diagnostics);
        Assert.Equal("NWUI002", error.Id);
        Assert.Equal("C:\\p\\Deep.nwui", error.Location.GetLineSpan().Path);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void The_nesting_error_points_at_the_line_and_column_of_the_element_that_went_over(string newline)
    {
        // One element per line, with non-ASCII text (a surrogate pair included) before the one that goes over.
        var text = string.Concat(Enumerable.Range(0, MaxTotal).Select(i => $"<div>Größe 😀 {i}{newline}"))
            + "  <b>x</b>" + newline + Repeat("</div>", MaxTotal) + newline;
        var compilation = CSharpCompilation.Create(
            "T",
            Array.Empty<SyntaxTree>(),
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[] { (AdditionalText)new InMemoryText("C:\\p\\Deep.nwui", text) });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        var error = Assert.Single(diagnostics);
        Assert.Equal("NWUI002", error.Id);
        Assert.Contains(TotalMessage, error.GetMessage());
        var span = error.Location.GetLineSpan();
        Assert.Equal(MaxTotal, span.StartLinePosition.Line);
        Assert.Equal(2, span.StartLinePosition.Character);
        Assert.Equal(span.StartLinePosition.Line, span.EndLinePosition.Line);
        Assert.Equal(4, span.EndLinePosition.Character); // "<b"
    }

    // ---- The generated C# at the limits ----

    // Every code construct, nested slots included: slot lambdas name the Content[] overload (#114), so the
    // C# compiler binds each once.
    [Theory]
    [MemberData(nameof(CodeConstructs))]
    public void Generated_code_at_the_code_limit_compiles(string kind)
    {
        // The code limit keeps the generated C# within what the C# compiler can bind: deeper
        // components get CS8078 and deeper @if blocks overflow the compiler's own stack.
        Assert.Empty(CompileGenerated(Nested(kind, MaxCode, code: true)));
    }

    [Theory]
    [MemberData(nameof(PlainConstructs))]
    public void Generated_code_at_the_total_limit_compiles(string kind)
    {
        Assert.Empty(CompileGenerated(Nested(kind, MaxTotal, code: false)));
    }

    // Measured at the limits on Windows x64: a compiler with optimized code, as the SDK's precompiled one, uses up to
    // 0.8 MB of stack, which fits a 1 MB thread. The compiler package used here is compiled by the JIT, and until that
    // has optimized it the same templates use up to 1.3 MB. Twice 1 MB covers the larger frames.
    private const int CompilerStack = 2 * 1024 * 1024;

    /// <summary>The C# compiler's errors for the code generated from <paramref name="deep"/>.</summary>
    /// <remarks>
    /// Not a concurrent build: the compiler would bind the deep method on a thread-pool thread, whose 1.5 MB is close to
    /// what the deepest templates use here, and the raw-text ones sometimes got CS8078 in a full run. This way all of it
    /// runs on the one thread, with the stack given here.
    /// </remarks>
    private static List<Diagnostic> CompileGenerated(string deep) => OnThread(CompilerStack, () =>
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        var compilation = CSharpCompilation.Create("T", Array.Empty<SyntaxTree>(), refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            new[]
            {
                (AdditionalText)new InMemoryText("C:\\p\\Box.nwui", "<div>@render(ChildContent)</div>\n@code {\n    public Slot? ChildContent { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Lister.nwui", "<div>@render(Row, 1)</div>\n@code {\n    public Slot<int>? Row { get; set; }\n}\n"),
                new InMemoryText("C:\\p\\Deep.nwui", deep),
            });

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);
        return genDiagnostics.Concat(output.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    });

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }
}
