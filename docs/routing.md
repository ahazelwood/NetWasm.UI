# Routing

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

## Routes and patterns

- `{name}` matches one path segment; `{*name}` matches the rest of the path.
- Routes are tried in order; the first match wins. Without a match, the `notFound` function is
  rendered (or nothing).
- `Routes` rebuilds a page in a fresh `Scope` only when the matched route or its parameters
  change. A query or hash change alone keeps the page; read [`Router.Query`](#query) to react
  to the query.
- Pages are disposed when you navigate away. Keep state that should survive in a store provided
  via [context](reactivity.md#context-and-stores).

## Nested routes and layouts

A pattern that ends in `/*` is a prefix. The page it renders can contain its own `Routes`, and
those patterns are relative to the prefix. The outer page (the layout) stays mounted; only the
nested part changes.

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

Links and `Navigate` always take full app paths (`/settings/profile`), not paths relative to
the prefix.

### Declaring children with their parent

A route can also declare its nested routes itself. A route with children is a prefix, so the `/*`
is optional: `/settings` matches `/settings` and the paths below it. The layout renders the
children with `Routes()` (no arguments, or only a not-found function):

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

The page builds the same way. The difference is that the whole table is known before any page is
built, so [names](#route-names) work for nested routes at any time. Routes in a layout's own `Routes(...)` keep working; they are known only once that
layout has been shown. `Routes()` with no routes outside the page of a route with children throws.
A passed array is always the table, even when it's empty: `Routes(notFound, routes.ToArray())` with
an empty list shows the not-found page, wherever it is.

Several `Routes` can sit side by side, at the top level or in one page: a main area and a sidebar
that both follow the path, say. Each matches the path on its own. Titles and `Router.Match` take
them all into account (see below).

## Route names

Give a route a `name` and build its path with `PathFor`, so links don't repeat path strings:

```csharp
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), name: "user")

Link(Router.Current!.PathFor("user", ("id", "42")), "Ada")     // /users/42
```

- Values are encoded, so `?`, `#`, `/` and `%` stay inside their segment; a catch-all (`{*path}`)
  keeps its slashes. A missing value, a value for a parameter the route doesn't have, an empty
  value, a `.` or `..` segment (browsers resolve those, even encoded), or an unknown name throws.
- `PathFor` and `HasRoute` look the name up in the tables of the `Routes` built now and in the
  `children:` declared under them. A route table can therefore be built once (a `static readonly`
  array, say) and shared by every server render. A route in a layout's own `Routes(...)` is found
  once that layout is shown. A link built before any `Routes` (a top bar beside the outermost
  `Routes`, say) can't use `PathFor` on the first render: put it in the page of a layout route.
- A nested route's path includes its parents' patterns: `PathFor("billing")` gives
  `/settings/billing`.
- A `children:` array can be shared by several parents, and matching works under each. A name
  inside it then leads to several paths, so `PathFor` for that name throws
  `InvalidOperationException`; create a separate `Route` for each place if you need its path. Two
  routes with one name throw the same way, unless they give the same path.
- `Router.Current!.HasRoute("billing")` is true while the route is in a table that is built, or
  under a parent that is.

## Route parameters

`RouteParams` (the `p` above):

| Member | Returns |
|---|---|
| `p.Get("id")` | the decoded segment; throws if the pattern has no such parameter |
| `p["id"]` | the decoded segment, or `null` |
| `p.GetInt("id", fallback: 0)` | the segment as `int`, or the fallback |
| `p.Query` | the raw query string without `?` (empty if none), as it was when the page was built; use [`Router.Query`](#query) to follow it |

## Links and navigation

- `Link(href, …)` renders an `<a>` and navigates with the History API on a plain click.
  Ctrl/shift/meta/middle clicks reach the browser untouched, so "open in new tab" works.
  `href` is a path of this app: one that starts with two slashes, such as `Link("//cdn.example.com/x")`, stays
  on this site rather than being a protocol-relative link. For another site, render
  a plain `<a href="https://…">`.
- `NavLink(href, activeClass, …)` adds `activeClass` while `Router.IsActive(href)` is true
  (prefix match; `/` only matches exactly). Classes you pass keep their place: with
  `NavLink("/todos", "active", Class("nav-item"), "Todos")` the link has `class="nav-item active"`
  while active and `class="nav-item"` otherwise. Reactive `Class(() => …)` values and classes from
  `@attributes` are joined the same way.
- In templates: `<Link href="/x">…</Link>`, `<NavLink href="/x" activeClass="on" class="nav-item">…</NavLink>`
  (`activeClass` defaults to `active`).
- From code: `Router.Current!.Navigate("/todos/3")`, or `Navigate(path, replace: true)` to replace
  the history entry.
- `Router.Current!.Path` is a signal with the full path including query and hash; `PathName` is
  the path without them. The back button works as usual.
- A navigation to a new page scrolls to the top, unless the path has a `#fragment`. Back and
  forward leave the scroll position to the browser.

## Navigation guards

Guards run before a navigation and can allow it, refuse it or send it elsewhere:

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

- `nav` has `From`, `To` (app paths with query and hash) and `Kind`: `Push`, `Replace`, `Reload`
  or `Traverse` (the back and forward buttons), as in the browser's Navigation API.
- `BeforeLeave` runs only when the navigation disposes the page built by the nearest `Routes`.
  A change of a child route under a layout runs the child page's guard, not the layout's, and a
  change of the query alone runs none.
- **Order:** leave guards first, innermost page first, then app-wide guards in the order they were
  added. The first `false` stops the rest.
- **Redirect:** `nav.Redirect(path)` drops the navigation and starts a new one, which runs the guards
  again. It pushes a history entry if the original would have, and replaces the entry otherwise.
  After 20 redirects in a row (guards that send each other back and forth), the navigation is dropped,
  the app stays where it is, and an error goes to `App.OnError`.
- **Synchronous when possible:** when every guard returns a completed `ValueTask`, the navigation
  happens at once. Otherwise it happens when the last guard answers. A newer navigation cancels the
  `nav.CancellationToken` of one that is waiting, and the older answer is ignored. Read the token only
  in guards that need it: it is created on first read, and apps that never read it are smaller.
- **Back and forward:** the browser has already changed the URL. If a guard refuses, the router
  steps back to the entry it came from, so the history stays intact. A navigation that starts while
  such a step waits takes over from it: if that one goes to the page shown (a "Stay" link) or is
  refused, the URL comes back too. Entries the app didn't add itself, such as a plain
  `<a href="#section">` link's, get a position when the router first sees them.
- **`NavigateAsync`** tells whether a navigation happened: `true` once it's done, `false` when a guard
  refused or redirected it, a newer navigation replaced it, or a guard threw.
- **`nav.ToMatch`** lists the routes the target matches, outermost first, with their `Meta`, before
  any page is built, so an access rule can redirect:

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

  Declared `children:` are known before their layout is built; a layout's own `Routes` is followed
  only while that layout is shown.
- A custom history passed to `createDomHost({ history })` may offer `position()` and `go(delta)`;
  without them a refused back or forward step gets the old URL back with a replace.
- A guard added while building is removed with its component. Both methods also return an
  `IDisposable`. A guard that throws cancels the navigation. Its exception reaches the caller of
  `Navigate` when every guard before it answered at once; after a guard that answered later, it goes
  to the error boundaries and `App.OnError`, as does an exception from the commit that follows.

## Reloading the current page

A link to the page you're on does nothing by default. To throw the page away and build it again
(fresh state, data loaded again) without reloading the app:

- **From code:** `Router.Current!.Reload()`.
- **Per link:** `Link("/alerts", reload: true, "Alerts")`, or `<Link href="/alerts" reload>` in
  templates (`reload="@expr"` also works). From another page it's a normal navigation.
- **Per route:** `Route("/alerts", Alerts).ReloadOnSameLink()` (it chains after any `Route`
  overload, `title:` and `children:` included). Every navigation to the current path reloads while
  that route is the deepest one shown. A guard that redirects to `From` still means "stay": it
  doesn't reload. Apps that never call it don't include the reload code.

A reload rebuilds the deepest shown page and keeps the layouts around it; `Reload(RouteLevel.All)`
rebuilds from the outermost `Routes`. With several `Routes` side by side, each rebuilds its own
deepest page (or, for `All`, each outermost one is rebuilt). It's a navigation of kind `Reload`,
so guards run first and can cancel it, for example to ask before discarding unsaved changes. It adds no history entry, and
scrolls to the top unless the path has a `#fragment`.

## Warning before the tab closes

`BeforeLeave` covers navigations inside the app. For closing or reloading the tab, the browser shows
its own prompt:

```csharp
Router.Current!.BeforeUnload(() => form.IsDirty);   // reactive: follows the signals it reads
```

It's removed with the component that added it, or when the returned `IDisposable` is disposed.

## Titles and meta

```csharp
Route("/about", () => H1("About"), title: "About")
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), title: "User", meta: new Access("admin"))
```

- **`title`:** sets `document.title` while the route's page is shown. The innermost shown route
  with a title wins; a page without one gets the title of the layout around it. When no
  shown route has a title (the not-found page, say), the document's own `<title>` comes back, as
  when the page is opened directly.
  With several `Routes` side by side, the deepest title wins, and at the same depth the `Routes`
  built first (put the main area before the sidebar). Prerendered and server-rendered pages get
  the title in their `<title>`. The text is set as is, never parsed as HTML.
- **`PageTitle`:** a title set from inside a page, for one from the route's parameters (`"User 42"`)
  or from loaded data, or one that changes while the page is shown. It renders nothing, and goes with its page. It wins over the title of
  its page's route and of the layouts around it, but a child page's title (a route title or another
  `PageTitle`) wins over a layout's `PageTitle`, as the innermost title always does. One outside any
  route page (in the app's shell) applies only when no route has a title. Use one per page; with
  several at the same depth, the one built last wins. A function is reactive; while it returns
  null, the route's title shows.

  ```csharp
  Route("/users/{id}", p => Div(PageTitle("User " + p.Get("id")), H1(...)))
  Div(PageTitle(() => user.Value is { } u ? u.Name : null), H1(...))
  ```

  It needs an installed router, whose history sets the title (like Blazor's `<PageTitle>`, which
  needs a `<HeadOutlet>`).
- **`meta`:** any object the app chooses. `Router.Current!.Match` is a signal with the shown routes,
  outermost first, each with `Route` (and its `Title` and `Meta`) and `Params`. The not-found page
  has no entry. With several `Routes` side by side, each one's routes follow in the order they were
  built. A `Routes` that goes away without a navigation (a sidebar hidden by `Show`) drops out at once.
  `Match` changes as the outlets show their pages, just after `Path`: an effect created before the
  `Routes` that reads both can run once with the new path and the old matches, then again with the
  new ones, in the same update.
- The title is set once per update, after the DOM, and only when it changed. It goes through the
  history: `IHistory.SetTitle(string? title)`, with null when no title applies. The built-in
  histories implement it; a custom C# `IHistory` gets titles by implementing it too (the default
  does nothing). A custom history passed to `createDomHost({ history })` in JavaScript can take
  titles over with an optional `setTitle(title)`; without it they go to the document.

## Focus and announcements

After a client-side navigation the page changes, but focus stays on the link that was clicked (or on `body`, if
that link went with the old page) and screen readers hear nothing. A full page load would start focus at the top of
the new page and read its title. Two router options do the same; both are off by default:

```csharp
BrowserApp.Start(new App(), new RouterOptions { Focus = true, Announce = true });
BrowserApp.Start(new App(), services, new RouterOptions { Focus = true, Announce = true });  // with app-wide services
builder.AddRouting(new RouterOptions { Focus = true, Announce = true });               // NetWasmApp
Router.Install(history, new RouterOptions { Focus = true, Announce = true });          // your own history
```

- **When:** after a navigation to another path has committed, once guards allow it, back and forward included. Not
  on the first page, not when only the query or the `#fragment` changes, not for a navigation to the path already
  shown, and not for a reload: the user stays on the same page then. A trailing slash alone is the same path.
- **`Focus`:** moves focus to `main`, or, in a page without `main`, to the first heading (`h1` to `h6`) in document
  order, so an `h2` before the `h1` wins. With neither, focus stays where it is. `FocusTarget` is a CSS selector tried
  first (`FocusTarget = "#content h1"`); when it matches nothing, `main` and the headings follow. The target gets
  `tabindex="-1"` only if it has no `tabindex`, and it is focused without scrolling, since the router has scrolled
  already. A `FocusTarget` that a lazy page or a page still loading its data adds a moment later (within 3 seconds)
  gets focus when it appears, unless the user has moved focus since. Browsers may draw a focus ring on the target;
  `main:focus:not(:focus-visible) { outline: none }` hides it for mouse users only.
- **`Announce`:** writes the new `document.title`, or the first heading's text when the title is empty, into one
  visually hidden `aria-live="polite"` region the router adds to the end of `body`. It clears the region first, so
  the same title twice in a row is read twice.
- **Cost:** the code behind them, and the browser module `nwui.announce`, are only in apps that pass options; the
  router's navigations don't check for them, and an app without options is the same size as before.

## Lazy routes

With NetWasm code splitting (`<NetWasmCodeSplitting>true</NetWasmCodeSplitting>`), a page's code can be a piece of
its own, fetched the first time the page is opened:

```csharp
Route("/reports", LazyPage("reports", _ => new ReportsPage().Render()).Fallback(Spinner), title: "Reports"),
Route("/users/{id}", LazyPage("user", p => new UserPage(p.Get("id")).Render()).Fallback(Spinner)),
```

The route, its title and its meta stay in the main module, so matching, `Router.Match` and nested routes work as
for any page. The piece's name must be a string constant and the body a lambda written at the call. See
[Lazy routes and views](code-splitting.md) for the rules, preloading on hover and failed loads.

## Custom outlets

`Routes` is built on `RouteOutlet`, an abstract class that holds the page lifecycle. Derive from it to
change one step, for example to wrap each page in an error boundary, or to start an enter animation
when a page is inserted. Nesting works the same as for `Routes`: a `Routes` built in a prefix route's
page matches the rest of the path.

| Override | Called | Default |
|---|---|---|
| `Attached()` | Each time the outlet is shown, once `Outer` is known, before the first match | Nothing |
| `GetRoutes()` (required) | To match; inside an effect, so signals it reads are tracked | — |
| `Match(routes, path, out parameters, out rest)` | For the path relative to the outlet | The first route that matches |
| `BuildPage(route, parameters)` | In the new page's scope; `route` is null when nothing matches | `route.Render(parameters)`, or nothing |
| `InsertPage(page)` | When a page is built | Inserts it at the outlet's place |
| `RemovePage(page)` | Before a page's scope is disposed | `page.Remove()` |

`ShownRoute`, `ShownParams`, `Page` and `Outer` tell what the outlet shows and where it's nested.
A page is rebuilt when the matched route or its parameters change, as with `Routes`.

To render the children declared on the route whose page the outlet is in, as `Routes()` does, read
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

`RemovePage` must take the page out of the DOM before it returns: the page's scope is disposed right
after, which releases the page, so an exit animation isn't possible there yet. An outlet is shown in
one place at a time; once that place is gone, it can be shown again and starts afresh.

```csharp
// Wraps each page in an error boundary: a page that throws shows a message, and the rest of the app keeps working.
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

## Query

`Router.Current!.Query` is a signal with the parsed query, modelled on ASP.NET Core's
`IQueryCollection`:

```csharp
var query = Router.Current!.Query;
Text(() => $"Page {query.Value["page"]}")             // ?page=2 → "Page 2"
var tags = query.Value["tag"];                         // ?tag=a&tag=b
foreach (var tag in tags) { … }                        // "a", then "b"
string? joined = tags;                                 // "a,b", as StringValues does
```

- Keys ignore case. A missing key gives `QueryValues.Empty` (`Count` 0; `null` as a string).
- `+` is a space, and names and values are percent-decoded. A malformed escape (`%zz`) is kept as
  it is. `?flag` gives `flag` the value `""`.
- The signal is built the first time it's read, and changes only when the query does, so an
  effect that reads it doesn't re-run for a path or hash change.
- To build a query, pass name and value pairs: `Navigate("/search", [("q", text), ("page", page > 1 ? page.ToString(CultureInfo.InvariantCulture) : null)])`.
  Names and values are encoded. Pairs with a null value are skipped, a name given twice gives two
  values, and existing query and `#fragment` parts of the path are kept.

A change of the query alone keeps the page, as in Vue Router, React Router, Angular and Blazor: a
search box that keeps its text in the URL keeps its focus. `RouteParams.Query` keeps the query the
page was built with.

## Hosting and base path

`BrowserApp.Start` installs the browser router. The server must return `index.html` for every
extension-less path (SPA fallback). See [Publishing](deployment.md#hosting).

To serve the app under a sub-path such as `https://example.com/my-app/`, choose one of these:

- Add `<base href="/my-app/">` to `index.html`. The router reads it.
- Pass the base path explicitly: `BrowserApp.Start(new App(), "#app", basePath: "/my-app/")`.
- Pass it as the `basePath` option of `createDomHost` (see [Embedding](embedding.md)).

Route patterns, `Router.Path`, `Link` and `Navigate` all use app paths without the prefix:
`Link("/todos")` renders `href="/my-app/todos"`. Use `Router.Current!.Href(path)` to build a URL
for anything else. Asset URLs in `index.html` and `app.mjs` must include the prefix, or be
relative to `<base href>`.

There is no hash routing.

## Testing

Tests use `MemoryHistory` instead of the browser history:

```csharp
Router.Install(new MemoryHistory("/todos/3"));
Router.Install(new MemoryHistory("/my-app/todos/3"), basePath: "/my-app");   // with a base path
```
