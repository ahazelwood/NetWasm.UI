using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@onclick="Flip(post)"</c>: an <c>@on…</c> value that is code runs on each event, as the body of a lambda would. A
/// call that returns a handler keeps its meaning: it runs when the element is built, or for a row on each event. Templates/HandlerCodeHost.nwui.
/// </summary>
public class HandlerCodeTests : RendererTest
{
    private readonly HandlerCodeHost host = new();

    public HandlerCodeTests()
    {
        HandlerEvents.All.Clear();
        App.Mount(host, "#app");
    }

    private void Click(string id) => Fire(ById(id), "click");

    private FakeDomHost.FakeNode ById(string id) => Dom.Query("button", n => n.Attributes.GetValueOrDefault("id") == id)!;

    [Theory]
    [InlineData("call", 2)]
    [InlineData("lambda", 2)]
    [InlineData("unquoted", 2)]
    [InlineData("result", 0)]
    [InlineData("maybe", 0)]
    [InlineData("increment", 1)]
    [InlineData("assign", 42)]
    [InlineData("compound", 2)]
    [InlineData("statements", 2)]
    [InlineData("block", 100)]
    [InlineData("modifier", 1)]
    [InlineData("capture", 1)]
    public void Code_runs_on_each_event_and_not_before(string id, int total)
    {
        Assert.Equal(0, host.Total.Value);
        Click(id);
        Assert.Equal(total, host.Total.Value);
    }

    [Fact]
    public void Clearing_a_delegate_waits_for_the_event()
    {
        Assert.NotNull(host.Cleared);
        Click("clear");
        Assert.Null(host.Cleared);
    }

    [Fact]
    public void Arguments_are_read_at_the_event()
    {
        host.Step = 30;
        Click("call");
        Click("lambda");
        Assert.Equal(60, host.Total.Value);
    }

    [Fact]
    public void Generic_calls_and_text_with_quotes_and_semicolons_run()
    {
        Click("generic");
        Click("text");
        Assert.Equal(new[] { "Int322", "a \"b\"; c" }, host.Log);
    }

    [Fact]
    public void A_call_that_returns_a_handler_runs_once_when_built()
    {
        // Make, MakeKey and the assigned Make; MakePick twice and Make on the component. Not the one that ends in ';'.
        Assert.Equal(6, host.Made);
        host.Step = 50;

        Click("make");
        Click("make");
        Assert.Equal(4, host.Total.Value);

        Fire(ById("make-event"), new DomEvent("keydown", key: "k"));
        Assert.Equal("k2", Assert.Single(host.Log));

        host.Saved!();
        Click("make-assigned");
        Assert.Equal(8, host.Total.Value);
        Assert.Equal(6, host.Made);

        // With a ';' the call is a statement: it runs on the event and what it returns is dropped, as in a lambda.
        Click("make-dropped");
        Assert.Equal(7, host.Made);
        Assert.Equal(8, host.Total.Value);
    }

    [Fact]
    public void Modifiers_apply()
    {
        Assert.Equal((byte)ListenerFlags.PreventDefault, ById("modifier").Listeners.Values.Single().Flags);
        Assert.Equal((byte)ListenerFlags.Capture, ById("capture").Listeners.Values.Single().Flags);
    }

    [Fact]
    public void Declared_events_run_code_and_ignore_their_arguments()
    {
        var e = HandlerEvents.All[0];

        e.OnPick!("ignored");
        Assert.Equal(2, host.Total.Value);
        e.OnPair!("ignored", 9);
        Assert.Equal(3, host.Total.Value);
        e.OnCleared!();
        Assert.Equal(5, host.Total.Value);

        // A Func event gets the value of the call.
        Assert.True(e.OnCheck!("ignored"));
        host.Step = 0;
        Assert.False(e.OnCheck!("ignored"));
        var save = e.OnSave!();
        Assert.False(save.IsCompleted);
        host.Gate.SetResult();
        Assert.True(save.IsFaulted);
    }

    [Fact]
    public void Declared_events_take_a_returned_handler_with_its_arguments_and_statements_that_return()
    {
        var e = HandlerEvents.All[1];

        e.OnPick!("p");
        e.Raise("r");
        Assert.Equal(new[] { "p2", "r2" }, host.Log);
        e.OnPair!("ignored", 9);
        e.OnCleared!();
        Assert.Equal(4, host.Total.Value);

        Assert.False(e.OnCheck!("ignored"));
        host.Step = 101;
        Assert.True(e.OnCheck!("ignored"));

        var save = e.OnSave!();
        Assert.False(save.IsCompleted);
        host.Gate.SetResult();
        Assert.True(save.IsCompletedSuccessfully);
    }

    [Fact]
    public void Events_of_a_generic_tag_run_code_with_its_type_argument_inferred_or_given()
    {
        var pickers = Dom.QueryAll("button", n => n.Attributes.GetValueOrDefault("class") == "gp");
        Fire(pickers[0], "click");
        Assert.Equal(2, host.Total.Value);
        Fire(pickers[1], "click");
        Assert.Equal(7, host.Total.Value);
    }

    [Theory]
    [InlineData("task", "task-lambda", 0)]     // nobody awaits the task: its exception is unobserved
    [InlineData("await", "await-lambda", 1)]   // async void: thrown on the synchronization context
    public void A_task_that_fails_later_does_what_it_does_with_a_lambda(string code, string lambda, int thrown)
    {
        foreach (var id in new[] { code, lambda })
        {
            var view = new HandlerCodeHost();
            App.Mount(view, "#app");
            var button = Dom.QueryAll("button", n => n.Attributes.GetValueOrDefault("id") == id)[^1];
            var context = new CapturingContext();
            var saved = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                Fire(button, "click");
                view.Gate.SetResult();
                context.Run();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(saved);
            }

            Assert.Equal("failing", Assert.Single(view.Log));
            Assert.Equal(thrown, context.Errors.Count(e => e.Message == "late"));
        }
    }

    [Fact]
    public void Statements_after_an_await_run_once_it_completes()
    {
        Click("await-statements");
        Assert.Equal(0, host.Total.Value);
        host.Gate.SetResult();
        Assert.Equal(1, host.Total.Value);
    }

    [Fact]
    public void Row_handlers_get_their_row_and_are_registered_once_for_the_list()
    {
        var items = Dom.QueryAll("li");
        Assert.Equal(3, items[0].Descendants().Sum(n => n.RowListeners.Count()));
        Assert.Equal(3, Dom.Log.Count(l => l.Op == "TemplateListener"));

        FakeDomHost.FakeNode Link(int row, string cls) => items[row].Descendants().Single(n => n.Tag == "a" && n.Attributes["class"] == cls);
        Fire(Link(0, "call"), "click");
        host.Step = 9;
        Fire(Link(1, "call"), "click");
        Fire(Link(1, "make"), "click");
        Fire(Link(0, "two"), "click");
        Fire(Link(1, "focus"), "focus");
        Assert.Equal(new[] { "x2", "y9", "made y", "x", "x", "y" }, host.Log);
    }

    [Fact]
    public void An_event_that_changes_nothing_the_page_shows_updates_nothing()
    {
        Click("call");
        Dom.Log.Clear();
        Click("generic");
        Fire(Dom.QueryAll("a")[0], "click");
        Assert.Empty(Dom.Log);
    }

    [Fact]
    public async Task Rendering_on_the_server_runs_no_code()
    {
        HandlerCodeHost? page = null;
        var result = await NetWasm.UI.Server.ServerRenderer.RenderAsync(() => page = new HandlerCodeHost());

        Assert.Contains("id=\"statements\"", result.Html);
        Assert.DoesNotContain("onclick", result.Html);
        Assert.Equal(0, page!.Total.Value);
        Assert.Empty(page.Log);
        Assert.Equal(6, page.Made);   // the calls that return a handler, once each, as in the browser
    }

    [Fact]
    public void Handler_and_Run_give_the_delegate_the_event_takes()
    {
        var log = new List<string>();
        void Hit() => log.Add("hit");
        int Value() { log.Add("value"); return 7; }

        TemplateRuntime.Handler((Action)Hit)();
        TemplateRuntime.Handler((Action)Hit, (Action?)null)();
        TemplateRuntime.Handler((Action)Hit, (Action<string>?)null)("x");
        TemplateRuntime.Handler((Action)Hit, (Action<string, int>?)null)("x", 1);
        Assert.Equal(7, TemplateRuntime.Handler((Func<int>)Value, (Func<int>?)null)());
        Assert.Equal(7, TemplateRuntime.Handler((Func<int>)Value, (Func<string, int>?)null)("x"));
        TemplateRuntime.Run(Hit, (Action?)null)();
        TemplateRuntime.Run(Hit, (Action<string>?)null)("x");
        TemplateRuntime.Run(Hit, (Action<string, int>?)null)("x", 1);
        Assert.Equal(7, TemplateRuntime.Run(Value, (Func<int>?)null)());
        Assert.Equal(7, TemplateRuntime.Run(Value, (Func<string, int>?)null)("x"));
        TemplateRuntime.Handler((Action)Hit, (Action<string, int, bool>?)null)("x", 1, true);
        Assert.Equal(7, TemplateRuntime.Handler((Func<int>)Value, (Func<string, bool, int>?)null)("x", true));
        TemplateRuntime.Run(Hit, (Action<string, int, bool>?)null)("x", 1, true);
        Assert.Equal(7, TemplateRuntime.Run(Value, (Func<string, bool, int>?)null)("x", true));
        Assert.Equal(9, log.Count(l => l == "hit"));
        Assert.Equal(6, log.Count(l => l == "value"));

        // A call that returns a handler gives that very delegate, null included.
        Action own = Hit;
        Assert.Same(own, TemplateRuntime.Handler(() => own));
        Assert.Same(own, TemplateRuntime.Handler(() => own, (Action?)null));
        Assert.Null(TemplateRuntime.Handler(() => (Action)null!));
    }

    [Fact]
    public async Task Awaiting_code_on_an_event_that_returns_a_ValueTask_completes_with_it()
    {
        var done = new TaskCompletionSource();
        var saved = 0; // counted with Interlocked: the three may continue at the same time, on different threads
        var results = new[]
        {
            TemplateRuntime.Run(async () => { await done.Task; Interlocked.Increment(ref saved); }, (Func<ValueTask>?)null)(),
            TemplateRuntime.Run(async () => { await done.Task; Interlocked.Increment(ref saved); }, (Func<string, ValueTask>?)null)("x"),
            TemplateRuntime.Run(async () => { await done.Task; Interlocked.Increment(ref saved); }, (Func<string, int, ValueTask>?)null)("x", 1),
        };

        Assert.All(results, r => Assert.False(r.IsCompleted));
        done.SetResult();
        foreach (var result in results)
        {
            await result;
        }

        Assert.Equal(3, saved);

        // A failure reaches the component that raised the event.
        var failed = TemplateRuntime.Run(async () => { await Task.Yield(); throw new InvalidOperationException("no"); }, (Func<ValueTask>?)null)();
        Assert.Equal("no", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await failed)).Message);
    }

    [Fact]
    public void The_overloads_for_other_delegates_cannot_be_called()
    {
        var blocked = typeof(TemplateRuntime).GetMethods().Where(m => m.Name == "Handler" && m.IsDefined(typeof(ObsoleteAttribute), false)).ToArray();
        Assert.Equal(2, blocked.Length);
        foreach (var method in blocked)
        {
            Assert.True(method.GetCustomAttributes(typeof(ObsoleteAttribute), false).Cast<ObsoleteAttribute>().Single().IsError);
            var call = method.IsGenericMethod ? method.MakeGenericMethod(typeof(Action)) : method;
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => call.Invoke(null, new object?[call.GetParameters().Length]));
            Assert.IsType<NotSupportedException>(error.InnerException);
        }
    }

    // ---- which values are code ----

    [Theory]
    [InlineData("Save")]
    [InlineData("form.Save")]
    [InlineData("() => Save()")]
    [InlineData("e => Save(e)")]
    [InlineData("async () => await Save()")]
    [InlineData("static () => { A(); B(); }")]
    [InlineData("(DomEvent e) => keys.Add(e.Key)")]
    [InlineData("delegate { Save(); }")]
    [InlineData("busy ? Stop : Start")]
    [InlineData("busy ? MakeStop() : MakeStart()")]
    [InlineData("OnSave ?? Save")]
    [InlineData("handlers[0]")]
    [InlineData("form?.Save")]
    [InlineData("form.Handler()!")]
    [InlineData("(Action)Save")]
    [InlineData("new Action(Save)")]
    [InlineData("new(Save)")]
    [InlineData("null")]
    [InlineData("a + b")]
    [InlineData("-a")]
    [InlineData("a!")]
    [InlineData("form . Save")]
    [InlineData("/* nothing */")]
    [InlineData("// nothing")]
    [InlineData(";")]
    [InlineData("{ }")]
    [InlineData("{ };")]
    [InlineData("(Save(1))")]
    [InlineData("new Window()")]
    [InlineData("Run(() => { A() B(); })")]      // the ';' is inside the call, so this isn't statements
    [InlineData("Save(1) return")]                  // a statement keyword counts only as the first word
    [InlineData("Run({ if (x) })")]
    [InlineData("Save(")]
    [InlineData("(form as Form).Save(")]
    [InlineData("else Save(")]
    public void A_handler_is_emitted_as_written(string value)
    {
        Assert.Null(HandlerCode.Of(value));
        var source = Source("<p @onclick='" + value + "'>x</p>", allowErrors: true);
        Assert.DoesNotContain("TemplateRuntime.Handler", source);
    }

    [Theory]
    [InlineData("Save(1)", "() => ", "", true)]
    [InlineData(" form . Save ( 1 ) // now", "() => ", "", true)]
    [InlineData("form?.Save(1)", "() => ", "", true)]
    [InlineData("form?.Inner?.Save(1)", "() => ", "", true)]
    [InlineData("Run(() => x++)", "() => ", "", true)]
    [InlineData("Run(async () => await x)", "() => ", "", true)]
    [InlineData("x = 1", "() => ", "", true)]
    [InlineData("x ??= Save", "() => ", "", true)]
    [InlineData("x = null", "() => ", "", false)]
    [InlineData("form.Saved = default", "() => ", "", false)]
    [InlineData("throw ex", "() => ", "", false)]
    [InlineData("await task", "async () => ", "", false)]
    [InlineData("; A()", "() => {", "; }", false)]
    [InlineData("x++", "() => ", "", false)]
    [InlineData("--x", "() => ", "", false)]
    [InlineData("x--", "() => ", "", false)]
    [InlineData("++form.Count", "() => ", "", false)]
    [InlineData("form?.Next().Save(1)", "() => ", "", true)]
    [InlineData("x += await Get()", "async () => ", "", false)]
    [InlineData("new Window();", "() => {", " }", false)]
    [InlineData("return Save(1);", "() => {", " }", false)]
    [InlineData("throw x; ", "() => {", " }", false)]
    [InlineData("A(); // later", "() => {", " }", false)]
    [InlineData("await using (var a = b) { }", "async () => {", " }", false)]
    [InlineData("await using var a = b; C()", "async () => {", "; }", false)]
    [InlineData("using (a) { }", "() => {", " }", false)]
    [InlineData("foreach (var a in b) { C(a); }", "() => {", " }", false)]
    [InlineData("var a = 1; Save(a)", "() => {", "; }", false)]
    [InlineData("async Task F() { await x; } F()", "() => {", "; }", false)]
    [InlineData("f = async delegate { await x; }; f()", "() => {", "; }", false)]
    [InlineData("throw new Exception()", "() => ", "", false)]
    [InlineData("await Save()", "async () => ", "", false)]
    [InlineData("Show(await Load())", "async () => ", "", false)]
    [InlineData("Save(1);", "() => {", " }", false)]
    [InlineData("A(); B()", "() => {", "; }", false)]
    [InlineData("var f = async () => await x; f()", "() => {", "; }", false)]
    [InlineData("await A(); B()", "async () => {", "; }", false)]
    [InlineData("await foreach (var a in b) { }", "async () => {", " }", false)]
    [InlineData("{ A(); }", "() => {", " }", false)]
    [InlineData("A(); B 2", "() => {", " }", false)]
    [InlineData("if (x) A() else B();", "() => {", " }", false)]
    [InlineData("{ A( }", "() => {", " }", false)]
    [InlineData("for (;;) A(", "() => {", " }", false)]
    [InlineData("foreach (var a in b) A(", "() => {", " }", false)]
    [InlineData("while (x) A(", "() => {", " }", false)]
    [InlineData("do A( while (x)", "() => {", " }", false)]
    [InlineData("try { A( } finally { }", "() => {", " }", false)]
    [InlineData("using (a) A(", "() => {", " }", false)]
    [InlineData("return A(", "() => {", " }", false)]
    public void Code_is_the_body_of_a_lambda(string value, string prefix, string suffix, bool mayReturnHandler)
    {
        var run = HandlerCode.Of(value)!;
        Assert.Equal((prefix, suffix, mayReturnHandler), (run.Prefix, run.Suffix, run.MayReturnHandler));
    }

    [Fact]
    public void A_long_value_is_read_in_one_go()
    {
        // 20,000 statements, and a call nested 200 deep.
        Assert.NotNull(HandlerCode.Of(string.Concat(Enumerable.Repeat("A();", 20_000))));
        Assert.NotNull(HandlerCode.Of(string.Concat(Enumerable.Repeat("A(", 200)) + new string(')', 200)));
    }

    // ---- events that need the property's type ----

    [Theory]
    [InlineData("<Ev @onraised=\"MakeText()\" @onhidden=\"MakeText()\" @onbase=\"MakeText()\" />")]   // can't be read: a handler only
    [InlineData("<Ev @onshared=\"Add(1)\" @onown=\"Add(1)\" />")]                                      // read by the project; inherited
    [InlineData("<Box Value=\"@N\" @onfixed=\"MakeNumber()\" @onpick=\"Add(1)\" />")]                    // init-only on an inferred tag
    [InlineData("<Box Value=\"@N\" @onfixed=\"v => Add(v)\" @onpick=\"MakeNumber()\" />")]
    [InlineData("<Lib.Part @onraised=\"MakeText()\" @onpick=\"Add(1)\" />")]                                  // a tag with its namespace
    [InlineData("<Box T=\"int\" Value=\"@N\" @onfixed=\"Add(1)\" @onpick=\"Add(1); Add(2)\" />")]
    public void Events_that_cannot_be_read_or_set_late_still_take_a_handler(string template) => Assert.Empty(Compile(template, DiagnosticSeverity.Warning));

    [Theory]
    [InlineData("<Box Value=\"@N\" @onpick=\"Add(1)\" OnPick=\"@(v => { })\" />")]
    [InlineData("<Box Value=\"@N\" OnPick=\"@(v => { })\" @onpick=\"Add(1)\" />")]
    [InlineData("<Box T=\"int\" Value=\"@N\" @onpick=\"Add(1)\" @onPick=\"Add(2)\" />")]
    [InlineData("<Box Value=\"@N\" @onpick=\"Add(1)\" @onPick=\"Add(2)\" />")]
    public void An_event_set_twice_is_an_error(string template) => Assert.NotEmpty(Compile(template));

    [Theory]
    [InlineData("@onfour=\"Add(1)\"")]                       // more arguments than code is given an overload for
    [InlineData("@onanswer=\"await AskAsync()\"")]           // a Task where the event wants a ValueTask<bool>
    public void Events_of_other_shapes_need_a_lambda(string attribute)
    {
        Assert.NotEmpty(Compile("<Shapes " + attribute + " />"));
        Assert.Empty(Compile("<Shapes @onfour=\"(a, b, c, d) => Add(1)\" @onanswer=\"async () => await AskAsync()\" />", DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("<Ev @onraised=\"Add(1)\" />")]
    [InlineData("<Box Value=\"@N\" @onfixed=\"Add(1)\" />")]
    public void Code_on_such_an_event_is_an_error_in_the_template(string template)
    {
        var errors = Compile(template);
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.Equal("C:\\p\\Page.nwui", e.Location.GetMappedLineSpan().Path));
    }

    [Fact]
    public void A_modifier_on_a_declared_event_is_still_an_error()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Page.nwui", "<Ev @onpick:preventDefault @onpick=\"Add(1)\" />", "App", "C:\\p\\", componentEvents: "Ev.Pick");
        Assert.Contains("event modifiers apply to DOM events", result.Diagnostic!.Message);
    }

    // ---- errors ----

    [Theory]
    [InlineData("<p\n  @onclick=\"Add(Nope)\">x</p>", "CS0103", 1, 16)]
    [InlineData("<p\n  @onclick=\"Nope(1)\">x</p>", "CS0103", 1, 12)]
    [InlineData("<p\n  @onclick=\"Add(N, 1)\">x</p>", "CS1501", 1, 12)]
    [InlineData("<p\n  @onclick='Add(\"a\")'>x</p>", "CS1503", 1, 16)]
    [InlineData("<p\n  @onclick='N = \"a\"'>x</p>", "CS0029", 1, 16)]
    [InlineData("<p\n  @onclick=\"Add(1); Nope()\">x</p>", "CS0103", 1, 20)]
    [InlineData("<p\n  @onclick=\"Add(1); Add 2;\">x</p>", "CS1002", 1, 24)]
    [InlineData("<p\n  @onclick=\"MakeFunc()\">x</p>", "CS0619", 1, 2)]     // a delegate no event takes: at the attribute
    [InlineData("<p\n  @onclick=\"MakeText()\">x</p>", "CS0619", 1, 2)]     // for another event's arguments
    [InlineData("<Ev\n  @onpick=\"Add(Nope)\" />", "CS0103", 1, 15)]
    [InlineData("<Ev\n  @onpick='Add(\"a\")' />", "CS1503", 1, 15)]
    [InlineData("<Ev\n  @onpick=\"Make()\" />", "CS0619", 1, 2)]           // Action, for an Action<string>
    [InlineData("<Ev\n  @oncheck=\"Add(1)\" />", "CS0029", 1, 12)]        // returns nothing, for a Func<string, bool>
    public void Errors_point_into_the_template(string template, string id, int line, int column)
    {
        var errors = Compile(template);
        Assert.All(errors, e => Assert.Equal("C:\\p\\Page.nwui", e.Location.GetMappedLineSpan().Path));
        var error = errors.First(e => e.Id == id);
        var start = error.Location.GetMappedLineSpan().StartLinePosition;
        Assert.Equal((line, column), (start.Line, start.Character));
    }

    [Theory]
    [InlineData("<p @onclick=\"Add(1)\" @onkeydown=\"MakeKey()\" @onfocus=\"N++\">x</p>")]
    [InlineData("<Ev @onpick=\"MakeText()\" @oncheck=\"IsOne(N)\" />")]
    [InlineData("<Ev @onpick=\"throw new System.Exception()\" @oncheck=\"while (true) { }\" />")]
    [InlineData("<p @onclick=\"Js.Copy(Text)\" @onfocus=\"Js.CopyAsync(Text)\">x</p>")]     // functions of a JavaScript module
    [InlineData("<ul>@foreach (int i in new[] { 1, 2 }) { <li @onclick=\"Add(i)\">@i</li> }</ul>")]
    [InlineData("<ul>@foreach (var i in new[] { 1, 2 }) { <Ev @onpick=\"Add(i)\" @onclick=\"Add(i); Add(i)\" /> }</ul>")]
    [InlineData("<p @onkeydown=\"Add(1)\" @onkeydown:preventKeys=\"Home End\">x</p>")]
    [InlineData("<ul>@foreach (var i in new[] { 1, 2 }) { <li @onclick:capture @onclick=\"Add(i)\" @onwheel:passive @onwheel=\"Add(i); N++\">@i</li> }</ul>")]
    [InlineData("<Link href=\"/a\" @onclick=\"Add(1)\">a</Link>")]
    [InlineData("<p><input @bind=\"Name\" @onchange=\"Add(1)\" /><Ev @onpick=\"Add(1)\" /></p>")]
    [InlineData("<Ev @onpick=\"MaybeText()\" />")]
    [InlineData("<Shapes @onmany=\"Add(1)\" @onmove=\"IsOne(N)\" />")]
    [InlineData("<Shapes @onmany=\"Add(1); N++\" @onmove=\"Add(1); return IsOne(N);\" />")]
    [InlineData("<Shapes @onmany=\"await TaskAsync()\" @onmove=\"throw new System.Exception()\" />")]
    [InlineData("<Shapes @onmany=\"MakeMany()\" />")]
    [InlineData("<Shapes @onvalue=\"await TaskAsync()\" @onvalueof=\"await TaskAsync(); N++\" @onvalueoftwo=\"await TaskAsync()\" />")]
    [InlineData("<Shapes @onvalue=\"ValueAsync()\" @onvalueof=\"return ValueAsync();\" @onvalueoftwo=\"Add(1); return ValueAsync();\" />")]
    [InlineData("<Shapes @ontask=\"await TaskAsync()\" @ontaskof=\"await TaskAsync(); N++\" />")]
    [InlineData("<Ev @onpick=\"Kept = null\" @onclick=\"Saved = null\" />")]
    public void Compiles_without_errors_or_warnings(string template) => Assert.Empty(Compile(template, DiagnosticSeverity.Warning));

    private const string Members = """

        @code {
          int N = 1;
          string Text => "";
          void Add(int n) => N += n;
          bool IsOne(int n) => n == 1;
          System.Action Make() => () => { };
          System.Action<NetWasm.UI.DomEvent> MakeKey() => e => { };
          System.Action<string> MakeText() => s => { };
          System.Func<int> MakeFunc() => () => 1;
          System.Action<int> MakeNumber() => n => { };
          System.Action<string>? MaybeText() => null;
          System.Action<string>? Kept = null;
          System.Action? Saved = null;
          System.Threading.Tasks.Task TaskAsync() => System.Threading.Tasks.Task.CompletedTask;
          System.Threading.Tasks.ValueTask ValueAsync() => default;
          System.Threading.Tasks.Task<bool> AskAsync() => System.Threading.Tasks.Task.FromResult(true);
          System.Action<int, int, int> MakeMany() => (a, b, c) => { };
          NetWasm.UI.Reactive.Signal<string> Name = new("");
          object? Uses => (object?)Kept ?? Saved;
        }

        """;

    private const string Ev = """
        public abstract class EvBase : NetWasm.UI.Component {
          private System.Action<string>? kept;
          public System.Action<string>? OnBase { set => kept = value; }
          public System.Action<string>? OnShared { protected internal get; set; }
          protected void Raise() => kept?.Invoke("");
        }

        public class Box<T> : NetWasm.UI.Component {
          public T Value { get; set; } = default!;
          public System.Action<T>? OnFixed { get; init; }
          public System.Action<T>? OnPick { get; set; }
          protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("b");
        }

        public class Shapes : NetWasm.UI.Component {
          public System.Action<int, int, int>? OnMany { get; set; }
          public System.Action<int, int, int, int>? OnFour { get; set; }
          public System.Func<int, int, bool>? OnMove { get; set; }
          public System.Func<System.Threading.Tasks.ValueTask>? OnValue { get; set; }
          public System.Func<int, System.Threading.Tasks.ValueTask>? OnValueOf { get; set; }
          public System.Func<int, int, System.Threading.Tasks.ValueTask>? OnValueOfTwo { get; set; }
          public System.Func<System.Threading.Tasks.ValueTask<bool>>? OnAnswer { get; set; }
          public System.Func<System.Threading.Tasks.Task>? OnTask { get; set; }
          public System.Func<int, System.Threading.Tasks.Task>? OnTaskOf { get; set; }
          protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("s");
        }

        public class Ev : EvBase {
          private System.Action<string>? raised;
          public System.Action<string>? OnRaised { set => raised = value; }
          public System.Action<string>? OnHidden { private get; set; }
          public System.Action<string>? OnOwn { internal get; set; }
          public void RaiseAll() { raised?.Invoke(""); OnHidden?.Invoke(""); }
          public System.Action<string>? OnPick { get; init; }
          public System.Func<string, bool>? OnCheck { get; set; }
          protected override NetWasm.UI.Node Build() => NetWasm.UI.Html.Text("c");
        }

        namespace Lib {
          public class Part : Ev { }
        }

        // The shape of a [JSImport] declaration (docs/js-interop.md), which the attribute doesn't change.
        internal static class Js {
          [System.Runtime.InteropServices.DllImport("js")] public static extern void Copy(string text);
          [System.Runtime.InteropServices.DllImport("js")] public static extern System.Threading.Tasks.Task CopyAsync(string text);
        }
        """;

    private static string Source(string template, bool allowErrors = false)
    {
        var result = TemplateCompiler.Compile("C:\\p\\Page.nwui", template, "App", "C:\\p\\");
        if (!allowErrors)
        {
            Assert.Null(result.Diagnostic?.Message);
        }

        return (result.Source ?? string.Empty).Replace("\r\n", "\n");
    }

    private static List<Diagnostic> Compile(string template, DiagnosticSeverity atLeast = DiagnosticSeverity.Error)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(Component).Assembly.Location).Distinct().Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("T", new[] { CSharpSyntaxTree.ParseText(Ev) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new[] { new TemplateGenerator().AsSourceGenerator() }, new AdditionalText[] { new InMemoryText("C:\\p\\Page.nwui", template + Members) })
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generated);
        Assert.Empty(generated);
        return output.GetDiagnostics().Where(d => d.Severity >= atLeast).ToList();
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    // Runs what is posted to it when asked, and keeps the exceptions.
    private sealed class CapturingContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback, object?)> posted = new();

        public List<Exception> Errors { get; } = new();

        public override void Post(SendOrPostCallback d, object? state) => posted.Enqueue((d, state));

        public void Run()
        {
            while (posted.TryDequeue(out var work))
            {
                try
                {
                    work.Item1(work.Item2);
                }
                catch (Exception e)
                {
                    Errors.Add(e);
                }
            }
        }
    }
}
