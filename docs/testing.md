# Testing components

> **Preview.** The `NwUi.Testing` package is new in this release. Its API may change in any 0.x
> version.

`NwUi.Testing` lets you test components with xUnit, NUnit or MSTest, without a browser. It runs
the real renderer against an in-memory DOM. You find elements, fire events and check the markup.
Keyboard handling, ARIA attributes, focus moves and outside clicks can all be tested this way,
which suits headless component libraries.

## Write a test

```csharp
using NetWasm.UI.Testing;

public class CounterTests
{
    [Fact]
    public void Clicking_increments()
    {
        using var r = TestRenderer.Render(new Counter());

        r.Click(r.Find("button.increment"));

        Assert.Equal("Count: 1", r.Find("output").Text);
    }
}
```

- `TestRenderer.Render(component)` mounts the component and returns the renderer.
- Dispose the renderer at the end of the test (`using var`).
- Updates are synchronous. After `Click`, `Input` or a signal write, the DOM is already up to date.

The test project needs a little setup first; see the next section.

## Set up the test project

The test project is a plain `net10.0` project:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NwUi.Testing" Version="..." />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
  </ItemGroup>
</Project>
```

The code under test must be usable from `net10.0`:

- A component library that targets `netstandard2.1` (see
  [Your own libraries](libraries.md#your-own-libraries)) works. Reference it from the test project.
- A `net10.0-netwasm` library does not. Put such components in the test project instead; `.nwui`
  files compile there as well.

## Pass services to the component

If the component injects services, pass them as the second argument. In a test you build the
`Services` object directly, instead of using `builder.Services` as `Program.cs` does:

```csharp
var api = new FakeTodoApi();
using var r = TestRenderer.Render(new TodoList(), new Services().Add<ITodoApi>(api));
```

`TestRenderer.Hydrate(component, state, services)` mounts the component as the browser does after
a [server render](ssr.md). `state` is the `ServerRenderResult.State` the server wrote, so keyed
resources and queries start from the server's values.

## Fire events and check the DOM

| Member | What it does |
|---|---|
| `Find(selector)`, `FindAll(selector)` | Query the rendered DOM. `Find` throws, with the current HTML, if nothing matches |
| `Html` | The markup of the whole app |
| `Focused` | The focused element, or `null` |
| `Click`, `Input`, `Change`, `KeyDown`, `Focus` | Fire the usual events. `Input` and `Change` also set the element's `value` |
| `Dispatch(element, DomEvent)` | Fire any event, such as `pointerdown` or `focusout`. In its handlers, `TargetMatches` and `TargetAttribute` answer for the element, with the selectors below. After an `await` they give `false` and `null`, as in a browser |
| `DispatchDocument`, `DispatchWindow` | Fire an event at a `Html.OnDocument` or `Html.OnWindow` listener directly |
| `PointerCapture(pointerId)` | The element that captured the pointer with `SetPointerCapture`, or `null`. A dispatched `pointerup` or `pointercancel` with that `PointerId` ends the capture and fires `lostpointercapture`, and an element that was removed loses it as in a browser. You still choose the element of each event |
| `Select(element, start, end, backward)` | Select a text field's text or move its caret, as the user would. `Input` leaves the caret at the end |
| `SelectText(element, start, end, backward)` | Select the text of any other element, as the user would. It fires no event: dispatch `selectionchange` with `DispatchDocument` for a component that listens for it |
| `ResetForm(form)` | Reset a `<form>` as the browser does: fire `reset`, put its own controls back to their attributes, and call the `Html.OnFormReset` handlers of its controls. It doesn't notice a handler that prevents the reset |
| `SetRect(element, rect)` | Set what the element's `GetRect()` returns and notify its `Html.OnResize` observers |
| `Scroll(element, left, top)`, `ScrollWindow(left, top, clientHeight)` | Scroll as the user would: move the position and fire `scroll`. `DomEvent.Scroll` is filled in only for a listener with `ListenerFlags.ScrollPosition`, as in a browser; `DomEvent.TargetScroll` reads it in any listener |
| `WindowScrollLeft`, `WindowScrollTop` | Where the page is scrolled to |
| `Viewport` | What `Html.Viewport()` returns (1024 × 768 unless set) |
| `TimeZone` | The user's time zone for `UserTime` (UTC unless set). To have it from the first render, use `TestRenderer.RenderIn(timeZone, component)` |
| `DeployNewVersion(required)` | Put another version online: with an `AppVersion.Watch` in the app `UpdateAvailable` becomes true at once, and with `required`, `UpdateRequired` too; without one, at the next check |
| `Reloads` | How often the app loaded the page again with `AppVersion.Reload`, `ReloadOr` or `TryAutoReload` |
| `AdvanceTime(ms)` | Move the fake clock: run the `After` and `SetInterval` callbacks that fall due, in order |

`Find` returns a `TestElement`. It has `Tag`, `NamespaceUri`, `Text`, `Html`, `Value`,
`Selection`, `TextSelection`, `Attributes`, `GetAttribute`, `HasAttribute`, `GetProperty`, `ScrollLeft`, `ScrollTop`, `Children`,
`Parent`, `IsConnected`, and its own `Find` and `FindAll`. Two elements are equal when they wrap the same node, so
`Assert.Equal(r.Find("#a"), r.Focused)` works.

Events travel as in the browser:

1. Capture listeners run from the root down to the target.
2. The target's listeners run, then bubbling listeners up to the root.
   `ListenerFlags.StopPropagation` stops the event.
3. Document and window listeners run last. A listener registered with `within` gets `Inside` set,
   as in the browser.

## Find elements with selectors

`Find` and `FindAll` take a small subset of CSS:

- a tag (`button`), `*`, an id (`#save`), a class (`.active`)
- attributes: `[disabled]`, `[role=dialog]`, `[data-id="2"]`
- compounds of these (`li.active[aria-selected=true]`) and the descendant combinator (`ul li`)
- lists of these (`button, a`)

What is not supported:

- A `>` combinator throws a `FormatException`.
- Pseudo-classes. Most are read as part of a name and match nothing (`:focus`, `li:focus`,
  `.active:focus`). One with parentheses (`li:not(.active)`) or right after an attribute
  (`[disabled]:focus`) throws a `FormatException`. Use `Focused` to check focus.

## Limits

The DOM is a model, not a browser:

- **No CSS or layout.** `GetRect()` returns what `SetRect` set, or an empty rect.
- **Focus events are partial.** Focus is tracked, but only `Focus` fires an event: `focusin` on the
  element it focuses. Nothing fires `focusout`; send one with `Dispatch` when a test needs it.
  Focus moved by the app (`Element.Focus`, `FocusFirst`, `FocusLast`) fires no event.
  `FocusFirst` and `FocusLast` pick the first or last element that is focusable by tag, `href` or
  `tabindex`, and is not disabled or `inert`. They ignore visibility.
- **No animations.** A block with `animate-exit` is removed at once.
- **Time stands still.** `After` and `SetInterval` callbacks run only in `AdvanceTime`.
- **No default actions.** A click on a link does not navigate, and a click on a submit button does
  not submit the form.
- **One renderer at a time.** The renderer is global, so only one `TestRenderer` can be live. A
  second `Render` waits until the first one is disposed. Tests in different classes can still run
  in parallel without interfering.

For what needs a real browser, such as CSS, layout and animations, use end-to-end tests. This
repository's own end-to-end tests use Playwright, in `tests/NetWasm.UI.E2E`.

## Measure this repository's coverage

Run a unit test project with the settings file, then print the summary. It needs Node, and no
package or tool to install:

```shell
dotnet test tests/NetWasm.UI.Tests --settings tests/coverage.runsettings --results-directory TestResults/coverage
node tools/coverage-report/coverage-report.mjs TestResults/coverage
```

- The summary has the covered lines and branches of each project in `src/`. The `.cobertura.xml` file
  in the results directory has every line; editors and report tools can read it.
- Run the other `tests/*.Tests` projects into the same directory to combine them: a line counts as
  covered when any of them runs it. Delete the directory before you measure again.
- Code that only the end-to-end tests run, such as `NetWasm.UI.Browser`, is not in it.
