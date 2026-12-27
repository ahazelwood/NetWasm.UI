# Routing

The router shows a page for the URL path and changes pages without reloading the app. Turn it on in
`Program.cs`:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.AddRouting();

var app = builder.Build();
app.Mount<App>();
```

Then put a `Routes` where the pages go, and links to them:

```csharp
protected override Node Build() =>
    Div(
        Nav(
            NavLink("/", "active", "Home"),
            NavLink("/todos", "active", "Todos")),
        Routes(
            NotFound,                                       // optional fallback
            Route("/", Home),
            Route("/todos", () => new TodoList().Render()),
            Route("/todos/{id}", p => new TodoPage(p.GetInt("id")).Render()),
            Route("/files/{*path}", p => Pre(p.Get("path")))));

private static Node NotFound() => P("Not found");
```

The server must return `index.html` for every path without a file extension (the SPA fallback),
so that a page opened directly or reloaded still starts the app. The dev server does this; see
[Publishing](deployment.md#hosting) for other servers. To serve the app under a sub-path, see
[Hosting and base path](#hosting-and-base-path).

## Add pages

Each `Route(pattern, render)` maps a path pattern to a function that builds the page:

- `{name}` matches one path segment; `{*name}` matches the rest of the path.
- Routes are tried in order, and the first match wins. When nothing matches, `Routes` shows the
  not-found function you passed first, or nothing.
- A page is built in a fresh `Scope` when you navigate to it, and disposed when you navigate away.
  Keep state that must survive in a store provided through
  [context](reactivity.md#context-and-stores).
- `Routes` rebuilds the page only when the matched route or its parameters change. A change of the
  query or the hash alone keeps the page; read [`Router.Query`](#read-and-set-the-query-string) to
  react to the query.

There is no hash routing (`#/path` URLs).

## Read route parameters

The render function can take a `RouteParams` (the `p` above):

```csharp
Route("/todos/{id}", p => new TodoPage(p.GetInt("id")).Render())
```

| Member | Returns |
|---|---|
| `p.Get("id")` | The decoded segment; throws if the pattern has no such parameter |
| `p["id"]` | The decoded segment, or `null` |
| `p.GetInt("id", fallback: 0)` | The segment as `int`, or the fallback |
| `p.Query` | The raw query string without `?` (empty if none), as it was when the page was built. Use [`Router.Query`](#read-and-set-the-query-string) to follow changes |

## Link to pages

`Link` renders an `<a>` that navigates inside the app; `NavLink` also marks the link while its page
is shown:

```csharp
Link("/todos/3", "Todo 3")
NavLink("/todos", "active", Class("nav-item"), "Todos")
```

In templates:

```html
<Link href="/todos/3">Todo 3</Link>
<NavLink href="/todos" activeClass="on" class="nav-item">Todos</NavLink>
```

- On a plain click, `Link` navigates with the History API. Ctrl, Shift, Meta and middle clicks go
  to the browser untouched, so "open in new tab" works.
- `href` is a path of this app. One that starts with two slashes, such as
  `Link("//cdn.example.com/x")`, stays on this site rather than being a protocol-relative link. For
  another site, render a plain `<a href="https://…">`.
- `NavLink(href, activeClass, …)` adds `activeClass` while `Router.IsActive(href)` is true. That is
  a prefix match: `/todos` is active on `/todos/3`. `/` only matches exactly, and
  `IsActive(href, exact: true)` always does. In templates, `activeClass` defaults to `active`.
- Your own classes keep their place: the `NavLink` above has `class="nav-item active"` while
  active and `class="nav-item"` otherwise. Reactive `Class(() => …)` values and classes from
  `@attributes` are joined the same way.
- Links and `Navigate` always take full app paths (`/settings/profile`), also inside
  [nested routes](#share-a-layout-between-pages).

## Navigate from code

```csharp
Router.Current!.Navigate("/todos/3");
Router.Current!.Navigate("/login", replace: true);   // replaces the history entry
```

- `NavigateAsync(path)` tells whether the navigation happened: `true` once it's done, `false` when a
  [guard](#guard-navigations) refused or redirected it, a newer navigation replaced it, or a guard
  threw.
- `Router.Current!.Path` is a signal with the full path, including the query and hash. `PathName`
  is the path without them.
- The back and forward buttons work as usual.
- Navigating to a new page scrolls to the top, unless the path has a `#fragment`. Back and forward
  leave the scroll position to the browser.

## Read and set the query string

`Router.Current!.Query` is a signal with the parsed query. It works like ASP.NET Core's
`IQueryCollection`:

```csharp
var query = Router.Current!.Query;
Text(() => $"Page {query.Value["page"]}")             // ?page=2 → "Page 2"
var tags = query.Value["tag"];                         // ?tag=a&tag=b
foreach (var tag in tags) { … }                        // "a", then "b"
string? joined = tags;                                 // "a,b", as StringValues does
```

To navigate with a query, pass name and value pairs:

```csharp
Router.Current!.Navigate("/search", [("q", text), ("page", page > 1 ? page.ToString(CultureInfo.InvariantCulture) : null)]);
```

- Keys ignore case. A missing key gives `QueryValues.Empty` (`Count` 0; `null` as a string).
- `+` is a space, and names and values are percent-decoded. A malformed escape (`%zz`) is kept as
  it is. `?flag` gives `flag` the value `""`.
- The signal is built the first time it's read, and changes only when the query does. An effect
  that reads it doesn't re-run for a path or hash change.
- When you build a query, names and values are encoded. Pairs with a null value are skipped, a name
  given twice gives two values, and the query and `#fragment` already in the path are kept.

A change of the query alone keeps the page, as in Vue Router, React Router, Angular and Blazor. A
search box that keeps its text in the URL keeps its focus. `RouteParams.Query` keeps the query the
page was built with.

## Share a layout between pages

A layout is a page that stays mounted while the page inside it changes, such as a settings page
with its own menu. End a pattern with `/*` to make it a prefix, and put a `Routes` in its page. The
nested patterns are relative to the prefix:

```csharp
Routes(
    Route("/", Home),
    Route("/settings/*", () => SettingsLayout()));

private static Node SettingsLayout() =>
    Div(
        Nav(NavLink("/settings/profile", "active", "Profile"),
            NavLink("/settings/security", "active", "Security")),
        Routes(
            Route("/", () => P("Choose a section")),       // /settings
            Route("/profile", () => new ProfilePage().Render()),
            Route("/security", () => new SecurityPage().Render())));
```

Links in the layout still use full app paths (`/settings/profile`), not paths relative to the
prefix.

### Declare child routes with their parent

A route can also list its nested routes in `children:`. A route with children is a prefix, so the
`/*` is optional: `/settings` matches `/settings` and every path below it. The layout shows the
children with `Routes()`, with no arguments or only a not-found function:

```csharp
Routes(
    Route("/", Home),
    Route("/settings", SettingsLayout, children: [
        Route("/", () => P("Choose a section")),
        Route("/profile", () => new ProfilePage().Render(), name: "profile"),
        Route("/billing", () => new BillingPage().Render(), name: "billing", meta: new Access("owner")),
    ]));

private static Node SettingsLayout() =>
    Div(Nav(…), Routes(() => P("No such setting")));
```

The pages build the same way. The difference: the whole route table is known before any page is
built, so [route names](#build-links-from-route-names) and [guards](#guard-navigations) see nested
routes at any time. Routes in a layout's own `Routes(...)` still work, but they are known only once
that layout has been shown.

- `Routes()` with no routes throws when it isn't in the page of a route with children.
- A passed array is always the table, even when it's empty: `Routes(notFound, routes.ToArray())`
  with an empty list shows the not-found page, wherever it is.

### Change the routes while the app runs

Pass a function when the routes depend on something that changes, such as the user's role or a
feature flag. It is read like any reactive value, so the path is matched again when a signal it
reads changes:

```csharp
private static readonly Route Home = Route("/", () => new HomePage().Render());
private static readonly Route Admin = Route("/admin", () => new AdminPage().Render(), name: "admin");

Routes(() => user.Value.IsAdmin ? [Home, Admin] : [Home], NotFound)
```

`children:` takes a function too, and the layout stays while its nested routes change:

```csharp
Route("/settings", SettingsLayout, children: () => billing.Value ? [Profile, Billing] : [Profile])
```

- **Create each route once, outside the function.** The page stays while its `Route` object is in
  the table, with its state. A route created inside the function is a new one on each change, so its
  page is built again.
- When the shown page's route goes, the not-found page shows and the URL stays. When the route comes
  back, so does its page, newly built.
- A table change is not a navigation: guards don't run, and the page doesn't scroll. If a page goes
  while its `BeforeLeave` guard is still waiting for an answer, the navigation goes on.
- `PathFor` and `HasRoute` follow the function, also for nested routes of a layout that isn't shown.
  An effect that reads `HasRoute("admin")` runs again when the table changes.
- The function goes first and the not-found function second. `Routes(NotFound, …)` is for a fixed
  list of routes.
- If the function throws, the shown page stays, and the error is reported as for any effect.
- The function can't use `PathFor` or `HasRoute`, since route names come from the table. That throws.

Hiding a route is not access control: whoever has the app can read its code. Check access on the
server.

### Show several `Routes` side by side

Several `Routes` can sit side by side, at the top level or in one page, for example a main area and
a sidebar that both follow the path. Each one matches the path on its own. Titles and
`Router.Match` take them all into account (see [Titles and meta](#titles-and-meta)).

## Build links from route names

Give a route a `name`, and build its path with `PathFor`, so links don't repeat path strings:

```csharp
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), name: "user")

Link(Router.Current!.PathFor("user", ("id", "42")), "Ada")     // /users/42
```

- A nested route's path includes its parents' patterns: `PathFor("billing")` gives
  `/settings/billing`.
- Values are encoded, so `?`, `#`, `/` and `%` stay inside their segment. A catch-all (`{*path}`)
  keeps its slashes.
- `PathFor` throws for an unknown name, a missing value, a value for a parameter the route doesn't
  have, an empty value, or a `.` or `..` segment (browsers resolve those, even encoded).
- `Router.Current!.HasRoute("billing")` is true while the route is in a table that is built, or in
  the `children:` of a route that is.

**Where names are found.** `PathFor` and `HasRoute` look in the tables of the `Routes` built now,
and in the `children:` declared under them. So a route table can be built once (a
`static readonly` array, say) and shared by every server render. A route in a layout's own
`Routes(...)` is found only once that layout is shown. A link built before any `Routes`, such as a
top bar beside the outermost `Routes`, can't use `PathFor` on the first render: put it in the page
of a layout route instead.

**Shared children.** One `children:` array can be used by several parents, and matching works under
each. A name inside it then leads to several paths, so `PathFor` for that name throws
`InvalidOperationException`. Create a separate `Route` for each place if you need its path. Two
routes with the same name throw the same way, unless they give the same path.

## Titles and meta

### Set the title per route

```csharp
Route("/about", () => H1("About"), title: "About")
```

`title` sets `document.title` while the route's page is shown.

- The innermost shown route with a title wins. A page without one gets the title of the layout
  around it.
- When no shown route has a title (the not-found page, say), the document's own `<title>` comes
  back, as when the page is opened directly.
- With several `Routes` side by side, the deepest title wins. At the same depth, the `Routes` built
  first wins, so put the main area before the sidebar.
- Prerendered and server-rendered pages get the title in their `<title>`. The text is set as is, never parsed as HTML.

### Set the title from the page

`PageTitle` sets the title from inside a page. Use it for a title built from the route's parameters
(`"User 42"`) or from loaded data, or for one that changes while the page is shown:

```csharp
Route("/users/{id}", p => Div(PageTitle("User " + p.Get("id")), H1(...)))
Div(PageTitle(() => user.Value is { } u ? u.Name : null), H1(...))
```

- It renders nothing and goes away with its page.
- It wins over the title of its page's route and of the layouts around it. The innermost title
  still wins: a child page's title (a route title or another `PageTitle`) wins over a layout's
  `PageTitle`.
- Use one per page. With several at the same depth, the one built last wins.
- The function form is reactive. While it returns null, the route's title shows.
- A `PageTitle` outside any route page (in the app's shell) applies only when no route has a title.
- It needs an installed router, whose history sets the title (like Blazor's `<PageTitle>`, which
  needs a `<HeadOutlet>`).

### Attach data to a route

`meta` takes any object your app chooses, for example the role a page needs:

```csharp
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), title: "User", meta: new Access("admin"))
```

Read it from `Router.Current!.Match`, a signal with the shown routes, outermost first. Each entry
has `Route` (with its `Title` and `Meta`) and `Params`. Guards get the same list for the target
before any page is built, in [`nav.ToMatch`](#check-access-with-route-metadata).

- The not-found page has no entry.
- With several `Routes` side by side, each one's routes follow in the order the `Routes` were built.
  A `Routes` that goes away without a navigation (a sidebar hidden by `Show`) drops out at once.
- `Match` changes as the outlets show their pages, just after `Path`. An effect created before the
  `Routes` that reads both can run once with the new path and the old matches, then again with the
  new ones, in the same update.

### How the title reaches the document

The title is set once per update, after the DOM, and only when it changed. It goes through the
history: `IHistory.SetTitle(string? title)`, with null when no title applies. The built-in
histories implement it. A custom C# `IHistory` gets titles by implementing it too (the default
does nothing). A custom history passed to `createDomHost({ history })` in JavaScript can take titles
over with an optional `setTitle(title)`; without it, they go to the document.

## Focus and announcements

After a client-side navigation, the page changes, but focus stays on the link that was clicked (or
on `body`, if that link went with the old page), and screen readers hear nothing. A full page load
would start focus at the top of the new page and read its title. Two router options do the same.
Both are off by default:

```csharp
builder.AddRouting(new RouterOptions { Focus = true, Announce = true });
```

With your own history, pass the options to `Router.Install(history, new RouterOptions { ... })`.

- **When:** after a navigation to another path has committed, once guards allow it, back and
  forward included. Not on the first page, not when only the query or the `#fragment` changes, not
  for a navigation to the path already shown, and not for a reload: the user stays on the same
  page then. A trailing slash alone is the same path.
- **`Focus`:** moves focus to `main`. In a page without `main`, it moves focus to the first heading
  (`h1` to `h6`) in document order, so an `h2` before the `h1` wins. With neither, focus stays
  where it is.
  - `FocusTarget` is a CSS selector tried first (`FocusTarget = "#content h1"`). When it matches
    nothing, `main` and the headings follow.
  - The target gets `tabindex="-1"` only if it has no `tabindex`. It is focused without scrolling,
    since the router has scrolled already.
  - A `FocusTarget` that a lazy page or a page still loading its data adds a moment later (within
    3 seconds) gets focus when it appears, unless the user has moved focus since.
  - Browsers may draw a focus ring on the target. `main:focus:not(:focus-visible) { outline: none }`
    hides it for mouse users only.
- **`Announce`:** writes the new `document.title`, or the first heading's text when the title is
  empty, into one visually hidden `aria-live="polite"` region that the router adds to the end of
  `body`. It clears the region first, so the same title twice in a row is read twice.
- **Cost:** the code behind them, and the browser module `nwui.announce`, are only in apps that
  pass options. The router's navigations don't check for them, and an app without options is the
  same size as before. An [embedded app](embedding.md#add-the-other-nwui-modules) that supplies its
  own modules must supply `nwui.announce` too.

## Load a page's code lazily

With NetWasm code splitting (`<NetWasmCodeSplitting>true</NetWasmCodeSplitting>`), a page's code
can be a piece of its own, fetched the first time the page is opened:

```csharp
Route("/reports", LazyPage("reports", _ => new ReportsPage().Render()).Fallback(Spinner), title: "Reports"),
Route("/users/{id}", LazyPage("user", p => new UserPage(p.Get("id")).Render()).Fallback(Spinner)),
```

The route, its title and its meta stay in the main module, so matching, `Router.Match` and nested
routes work as for any page. The piece's name must be a string constant, and the body a lambda
written at the call. See [Lazy routes and views](code-splitting.md) for the rules, preloading on
hover and failed loads.

## Guard navigations

A guard runs before a navigation and can allow it, refuse it or send it elsewhere. It returns a
`ValueTask<bool>`: `true` to allow, `false` to refuse. `BeforeNavigate` adds an app-wide guard, and
`BeforeLeave` adds a guard for the page being built:

```csharp
// App-wide, for example an access check:
Router.Current!.BeforeNavigate(nav =>
{
    if (!auth.IsSignedIn && nav.To != "/login")
    {
        nav.Redirect("/login");
    }

    return new(true);
});

// Per page, while building it:
Router.Current!.BeforeLeave(async nav =>
    !form.IsDirty || await dialog.Confirm("Discard your changes?", nav.CancellationToken));
```

- `nav` has `From`, `To` (app paths with the query and hash) and `Kind`: `Push`, `Replace`,
  `Reload` or `Traverse` (the back and forward buttons), as in the browser's Navigation API.
- A guard added while building is removed with its component. Both methods also return an
  `IDisposable` that removes it.
- `BeforeLeave` runs only when the navigation disposes the page built by the nearest `Routes`. When
  only a child route under a layout changes, the child page's guard runs, not the layout's. A change
  of the query alone runs none.
- **Order:** leave guards run first, innermost page first, then app-wide guards in the order they
  were added. The first `false` stops the rest.
- **Redirect:** `nav.Redirect(path)` drops the navigation and starts a new one, which runs the
  guards again. It pushes a history entry if the original would have, and replaces the entry
  otherwise. After 20 redirects in a row (guards that send each other back and forth), the
  navigation is dropped, the app stays where it is, and an error goes to `App.OnError`.

### Check access with route metadata

`nav.ToMatch` lists the routes the target matches, outermost first, with their `Meta`, before any
page is built. An access rule can redirect from there:

```csharp
router.BeforeNavigate(nav =>
{
    foreach (var m in nav.ToMatch)
    {
        if (m.Route.Meta is Access a && !user.Has(a.Role)) nav.Redirect("/login");
    }

    return new(true);
});
```

Declared `children:` are known before their layout is built. A layout's own `Routes` is followed
only while that layout is shown.

### Async guards and cancellation

When every guard returns a completed `ValueTask`, the navigation happens at once. Otherwise it
happens when the last guard answers. A newer navigation cancels the `nav.CancellationToken` of one
that is waiting, and the older answer is ignored. Read the token only in guards that need it: it is
created on first read, and apps that never read it are smaller.

### Errors in guards

A guard that throws cancels the navigation. Its exception reaches the caller of `Navigate` when
every guard before it answered at once. After a guard that answered later, it goes to the error
boundaries and `App.OnError`, as does an exception from the commit that follows.

### Back and forward

When the user presses back or forward, the browser has already changed the URL. If a guard refuses,
the router steps back to the entry it came from, so the history stays intact.

- A navigation that starts while such a step waits takes over from it. If that navigation goes to
  the page shown (a "Stay" link) or is refused, the URL comes back too.
- Entries the app didn't add itself, such as the one a plain `<a href="#section">` link adds, get
  a position when the router first sees them.
- A custom history passed to `createDomHost({ history })` may offer `position()` and `go(delta)`.
  Without them, a refused back or forward step gets the old URL back with a replace.

## Warn before the tab closes

Guards cover navigations inside the app. When the user closes or reloads the tab, the browser shows
its own prompt instead. Ask for it with `BeforeUnload`:

```csharp
Router.Current!.BeforeUnload(() => form.IsDirty);   // reactive: follows the signals it reads
```

It's removed with the component that added it, or when the returned `IDisposable` is disposed.

## Reload the current page

By default, a link to the page you're on does nothing. To throw the page away and build it again
(fresh state, data loaded again) without reloading the app:

- **From code:** `Router.Current!.Reload()`.
- **Per link:** `Link("/alerts", reload: true, "Alerts")`, or `<Link href="/alerts" reload>` in
  templates (`reload="@expr"` also works). From another page, it's a normal navigation.
- **Per route:** `Route("/alerts", Alerts).ReloadOnSameLink()`. It chains after any `Route`
  overload, `title:` and `children:` included. Every navigation to the current path then reloads
  while that route is the deepest one shown. A guard that redirects to `From` still means "stay":
  it doesn't reload. Apps that never call it don't include the reload code.

A reload rebuilds the deepest shown page and keeps the layouts around it.
`Reload(RouteLevel.All)` rebuilds from the outermost `Routes`. With several `Routes` side by side,
each rebuilds its own deepest page (or, for `All`, its outermost one).

A reload is a navigation of kind `Reload`, so guards run first and can cancel it, for example to
ask before discarding unsaved changes. It adds no history entry, and scrolls to the top unless the
path has a `#fragment`.

## Keep a page while another is shown

A page is disposed when the user leaves it, and built again when they come back. `KeepAlive()` keeps
it instead, with its state, its elements and its scroll position:

```csharp
Route("/inbox", Inbox).KeepAlive()              // one page put aside
Route("/users/{id}", User).KeepAlive(5)         // up to five, one per set of parameters
Routes(inbox, users, settings).KeepAtMost(10)   // across all routes of this Routes
```

The limits count the pages put aside, not the one shown. Past a limit, the page shown longest ago is
disposed. `samples/KeptPages` shows everything in this section. Apps that keep no page don't include
the code.

While a page is put aside:

- It's out of the document, and so are its portals. It has no say in the title or `Router.Match`.
- **Its effects wait.** Each runs at most once when the page comes back, and only if something it
  read changed. So a hidden page doesn't react to the path or query of the page that is shown.
- Timers, requests and document listeners started while it was built go on. Start them in
  `OnActivated` to have them stop.

`OnActivated` runs each time the page is shown, also the first time. What it starts is stopped when
the page is put aside. `OnDeactivated` runs then too:

```csharp
OnActivated(() => SetInterval(Refresh, 5000));
OnDeactivated(() => player.Pause());
```

On a page that isn't kept, `OnActivated` runs once and `OnDeactivated` never, so a component works
in both.

For a page that must stay up to date, such as a chat, add `.RunWhileHidden()`: its effects then keep
running. They also see `Router.Path` and `Router.Query` change for other pages.

A page that only needs a few values back, such as a filter or a search text, doesn't have to be kept.
Create the signals for them outside the page, next to `Routes`, and the page reads them each time it's
built. That adds nothing to the download.

### Refresh a kept page on return

| The page needs | Do this | What the user typed |
|---|---|---|
| Data that changed in the app | Nothing: a `Resource` whose source reads a signal loads once on return, if the signal changed | Stays |
| Data that can change elsewhere, such as on a server | `OnActivated(returning => { if (returning) orders.Refetch(); })` | Stays |
| To be built again if something changed | `RefreshIf(() => version.Peek() != builtFor)`, asked before the page is shown again | Is lost |
| To go now, for example after a save | `Router.Current!.RemoveKeptPages(route)`, or without an argument for all kept pages | Is lost |

**Remove the kept pages when a user signs out.** Otherwise the next user can go back to a page of
the previous one. `Reload(RouteLevel.All)` removes them too, and builds the shown page again.

### What to know

- Coming back is a normal navigation, so guards run. `BeforeLeave` asks when the user leaves the
  page, not while it is hidden. A `BeforeUnload` warning stays on, since the unsaved work is still
  there.
- The page gets its scroll position back, unless the path has a `#fragment`. Boxes that scroll, open
  modal dialogs and popovers come back too, and so does the focus if nothing else has it. A dialog or
  popover that was closed as the user left, or while the page was hidden, stays closed.
- The browser reloads an `iframe` and stops media and animations when their element leaves the
  document. Boxes inside a shadow root lose their scroll position.
- A kept layout keeps the page inside it, and shows the one for the new path when it comes back.
- If a hidden page throws and has no error boundary of its own, the error goes to `App.OnError` and
  the page is removed with the next page change. The page that is shown stays.
- `Reload()` builds the shown page again. A page whose route leaves [a table that
  changes](#change-the-routes-while-the-app-runs) is disposed, also while hidden.

## Hosting and base path

`builder.AddRouting()` installs the browser router. The server must return `index.html` for every
extension-less path (SPA fallback); see [Publishing](deployment.md#hosting).

To serve the app under a sub-path such as `https://example.com/my-app/`, do one of these:

- Add `<base href="/my-app/">` to `index.html`. The router reads it.
- Pass the base path to the builder: `builder.AddRouting("/my-app/")`.
- Pass it as the `basePath` option of `createDomHost` (see [Embedding](embedding.md)).

Route patterns, `Router.Path`, `Link` and `Navigate` all use app paths without the prefix:
`Link("/todos")` renders `href="/my-app/todos"`. Use `Router.Current!.Href(path)` to build the URL
for anything else. Asset URLs in `index.html` and `app.mjs` must include the prefix, or be relative
to `<base href>`.

## Write a custom outlet

`Routes` is built on `RouteOutlet`, an abstract class that runs the page lifecycle. Derive from it
to change one step, for example to wrap each page in an error boundary, or to start an enter
animation when a page is inserted. This one shows a message when a page throws, and the rest of the
app keeps working:

```csharp
sealed class SafeRoutes : RouteOutlet
{
    private readonly Route[] routes;

    public SafeRoutes(params Route[] routes) => this.routes = routes;

    protected override IReadOnlyList<Route> GetRoutes() => routes;

    protected override Node? BuildPage(Route? route, RouteParams p) =>
        Div(Class("page"), ErrorBoundary(
            () => base.BuildPage(route, p) ?? P("Not found"),
            error => P("This page failed: " + error.Message)));
}
```

| Override | Called | Default |
|---|---|---|
| `Attached()` | Each time the outlet is shown, once `Outer` is known, before the first match | Nothing |
| `GetRoutes()` (required) | To match; inside an effect, so signals it reads are tracked | — |
| `Match(routes, path, out parameters, out rest)` | For the path relative to the outlet | The first route that matches |
| `BuildPage(route, parameters)` | In the new page's scope; `route` is null when nothing matches | `route.Render(parameters)`, or nothing |
| `InsertPage(page)` | When a page is built | Inserts it at the outlet's place |
| `RemovePage(page)` | Before a page's scope is disposed | `page.Remove()` |

- `ShownRoute`, `ShownParams`, `Page` and `Outer` tell what the outlet shows and where it's nested.
- A page is rebuilt when the matched route or its parameters change, as with `Routes`.
- Nesting works as for `Routes`: an outlet built in a prefix route's page matches the rest of the
  path.
- `RemovePage` must take the page out of the DOM before it returns. The page's scope is disposed
  right after, which releases the page, so an exit animation isn't possible there yet.
- The outlet keeps pages of routes with [`KeepAlive`](#keep-a-page-while-another-is-shown). For a rule
  of your own, override `ShouldKeep(route)` and set `MaxKeptPages`. A kept page goes through
  `RemovePage` and `InsertPage` as well, but isn't disposed or built in between.
- An outlet is shown in one place at a time. Once that place is gone, it can be shown again and
  starts afresh.

To show the `children:` of the route whose page the outlet is in, as `Routes()` does, read
`Route.Children` of `Outer?.ShownRoute`. `Attached()` is the place to find it, and to throw if the
outlet isn't in such a page:

```csharp
sealed class ChildTabs : RouteOutlet
{
    private Route? parent;

    protected override void Attached() =>
        parent = Outer?.ShownRoute is { Children: not null } shown
            ? shown
            : throw new InvalidOperationException("ChildTabs must be in the page of a route with children.");

    protected override IReadOnlyList<Route> GetRoutes() => parent!.Children!;
}
```

## Test routed components

Tests use `MemoryHistory` instead of the browser history:

```csharp
Router.Install(new MemoryHistory("/todos/3"));
Router.Install(new MemoryHistory("/my-app/todos/3"), basePath: "/my-app");   // with a base path
```
