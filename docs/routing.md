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
  change. A query or hash change alone keeps the page: read [`Router.Query`](#query) to react to
  the query. To rebuild a page on purpose, see [Reloading the current page](#reloading-the-current-page).
- Pages are disposed when you navigate away, unless their route [keeps them](#kept-pages). Keep
  state that should survive in a store provided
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

Several `Routes` can sit side by side, at the top level or in one page: a main area and a sidebar
that both follow the path, say. Each matches the path on its own. Reload, titles and
`Router.Match` take them all into account (see below).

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

The page builds the same way. The difference is that the router knows the whole table before any
page is built, so [names](#route-names) and a guard's `nav.ToMatch` work for nested routes at any
time. Routes in a layout's own `Routes(...)` are known only once that layout has been shown.

### Routes that change: permissions and modules

`Routes` and `children:` also take a function returning the table. It is read like any reactive
value, so when it returns another list, the path is matched again:

```csharp
static readonly Route Home = Route("/", HomePage);
static readonly Route Admin = Route("/admin", AdminLayout, name: "admin", children: [ … ]);

Routes(() => user.Value.IsAdmin ? [Home, Admin] : [Home], notFound: () => user.Value.Loading ? Spinner() : NotFound());
```

- Create the `Route` objects once (fields, as above) and return the same objects each time. A page
  whose route is still in the list, with the same parameters, is kept.
- A deep link to `/admin` that showed the not-found page switches to the admin page as soon as the
  permission arrives; after signing out, the page falls back to not-found.
- A change of table isn't a navigation: the URL stays and guards don't run. Ask about unsaved changes
  in the app's own sign-out flow.
- Hiding routes is for the user's convenience, not security: the server must still check every request.
- When the routes are fixed and only access varies, a guard reading `meta` is simpler (see
  [Navigation guards](#navigation-guards)).

## Route names

Give a route a `name` and build its path with `PathFor`, so links don't repeat path strings:

```csharp
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), name: "user")

Link(Router.Current!.PathFor("user", ("id", "42")), "Ada")     // /users/42
```

- Values are encoded; a catch-all (`{*path}`) keeps its slashes. A missing value, a value for a
  parameter the route doesn't have, or an unknown name throws.
- A nested route's path includes its parents' patterns (`PathFor("billing")` gives `/settings/billing`)
  when it is declared with `children:`. In a reactive children list, from when it's first in the list.
- `Router.Current!.HasRoute("admin")` is true while the route is in its table, and reactive, so a
  menu can show a link only while its route exists.
- The latest route created with a name owns it.

## Route parameters

`RouteParams` (the `p` above):

| Member | Returns |
|---|---|
| `p.Get("id")` | the decoded segment; throws if the pattern has no such parameter |
| `p["id"]` | the decoded segment, or `null` |
| `p.GetInt("id", fallback: 0)` | the segment as `int`, or the fallback |
| `p.Query` | the raw query string without `?` (empty if none), as it was when the page was built |

## Links and navigation

- `Link(href, …)` renders an `<a>` and navigates with the History API on a plain click.
  Ctrl/shift/meta/middle clicks reach the browser untouched, so "open in new tab" works.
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
- `+` is a space, and names and values are percent-decoded. `?flag` gives `flag` the value `""`.
- The signal changes only when the query does, so an effect that reads it doesn't re-run for a
  path or hash change.
- To build a query, pass name and value pairs: `Navigate("/search", [("q", text), ("page", page > 1 ? page.ToString(CultureInfo.InvariantCulture) : null)])`.
  Pairs with a null value are skipped, a name given twice gives two values, and existing query
  and `#fragment` parts of the path are kept.

A change of the query alone keeps the page, as in Vue Router, React Router, Angular and Blazor.
`RouteParams.Query` keeps the query the page was built with.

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
- **Synchronous when possible:** when every guard returns a completed `ValueTask`, the navigation
  happens at once. Otherwise it happens when the last guard answers. A newer navigation cancels the
  `nav.CancellationToken` of one that is waiting, and the older answer is ignored. Read the token only
  in guards that need it: it is created on first read, and apps that never read it are smaller.
- **Back and forward:** the browser has already changed the URL. If a guard refuses, the router
  steps back to the entry it came from, so the history stays intact.
- **`NavigateAsync`** tells whether a navigation happened: `true` once it's done, `false` when a guard
  refused or redirected it, a newer navigation replaced it, or a guard threw.
- A guard added while building is removed with its component. Both methods also return an
  `IDisposable`. A guard that throws cancels the navigation.

## Reloading the current page

A link to the page you're on does nothing by default. To throw the page away and build it again
(fresh state, data loaded again) without reloading the app:

- **From code:** `Router.Current!.Reload()`.
- **Per link:** `Link("/alerts", reload: true, "Alerts")`, or `<Link href="/alerts" reload>` in
  templates (`reload="@expr"` also works). From another page it's a normal navigation.
- **Per route:** `Route("/alerts", Alerts, sameLink: SameLink.Reload)`. Every navigation to the
  current path reloads while that route is the deepest one shown.

A reload rebuilds the deepest shown page and keeps the layouts around it; `Reload(RouteLevel.All)`
rebuilds from the outermost `Routes`. With several `Routes` side by side, each rebuilds its own
deepest page (or, for `All`, each outermost one is rebuilt). It's a navigation of kind `Reload`, so guards run first and
can cancel it, for example to ask before discarding unsaved changes. It adds no history entry, and
scrolls to the top unless the path has a `#fragment`.

## Titles and meta

```csharp
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), title: "User", meta: new Access("admin"))
```

- **`title`:** sets `document.title` while the route's page is shown. The innermost shown route
  with a title wins; a page without one leaves the title of the layout around it, or the last one.
  With several `Routes` side by side, the deepest title wins, and at the same depth the `Routes`
  built first (put the main area before the sidebar).
- **`meta`:** any object the app chooses. `Router.Current!.Match` is a signal with the shown routes,
  outermost first, each with `Route` (and its `Title` and `Meta`) and `Params`. The not-found page
  has no entry. With several `Routes` side by side, each one's routes follow in the order they were
  built.
- **In a guard**, `nav.ToMatch` lists the routes the target matches, outermost first, before any page
  is built, so an access rule can redirect:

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

## Kept pages

A page is disposed when you navigate away. To keep a few pages alive instead (a list with its
filters and scroll position, a half-filled form), give the route `keep:`:

```csharp
Route("/inbox", () => new Inbox().Render(), keep: 1)
Route("/users/{id}", p => new UserPage(p.Get("id")).Render(), keep: 3)
```

- **`keep: n`** keeps up to `n` pages of that route, one per set of parameters (`/users/1` and
  `/users/2` are two). Past the limit, the oldest kept page of that route is disposed.
- **`Routes(…).KeepAtMost(n)`** limits the pages kept by all routes of that `Routes` together. Past
  it, the page put aside longest ago is disposed, whatever its route.
- **A kept page is taken out of the DOM**, with its scope, state, effects and the window's scroll
  position, and put back when its path is shown again, by a link, `Navigate` or the back button.
  Its effects keep running while it's put aside; `Routes` inside it wait and match the path again
  when it comes back.
- **`OnActivated(…)` and `OnDeactivated(…)`**, called while building, run when the page is shown
  (also the first time, once it's in the DOM) and when it's put aside. Use them to stop and restart
  timers or polling. They run in the page's scope, so a timer started in `OnActivated` is also
  disposed with the page. Disposal runs `OnCleanup` as usual. Outside a kept page they never run.

  ```csharp
  IDisposable? polling = null;
  OnActivated(() => polling = SetInterval(Refresh, 5000));
  OnDeactivated(() => polling?.Dispose());
  ```

- **Guards:** a kept page's `BeforeLeave` runs when you leave it, as for any page, but not while it's
  put aside. Its `BeforeUnload` stays on: closing the tab would lose its unsaved changes too.
- **Reload** disposes the shown page, kept or not, and builds it again. Kept pages whose route
  leaves a [reactive table](#routes-that-change-permissions-and-modules) are disposed.

## Custom outlets

`Routes` is built on `RouteOutlet`, an abstract class with the page lifecycle. Derive from it to
change one step: page transitions, an error boundary around each page, a tab strip that keeps
every tab. Nesting, titles, guards, reload, kept pages and `Router.Match` work as for `Routes`.

| Override | Called | Default |
|---|---|---|
| `GetRoutes()` (required) | To match; inside an effect, so a reactive table is tracked | — |
| `Match(routes, path, out parameters, out rest)` | For the path relative to the outlet | The first route that matches |
| `BuildPage(route, parameters)` | In the new page's scope; `route` is null when nothing matches | `route.Render(parameters)`, or nothing |
| `InsertPage(page)` | When a page is built or comes back | Inserts it at the outlet's place |
| `RemovePage(page)` | Before a page is disposed or put aside | `page.Remove()` |
| `ShouldKeep(route)` | When another page is shown | `route.Keep > 0` |
| `IsHidden()` | Before matching; while true, the outlet waits | True inside a page put aside |

An outlet that keeps pages without `keep:` on its routes calls `EnableKeptPages()` in its
constructor, and may set `MaxKeptPages`. `ShownRoute`, `ShownParams`, `Page` and `Outer` tell
what it shows and where it's nested.

```csharp
// Keeps every tab, at most 5, and wraps each page in a panel.
sealed class Tabs : RouteOutlet
{
    private readonly Route[] routes;

    public Tabs(params Route[] routes)
    {
        this.routes = routes;
        EnableKeptPages();
        MaxKeptPages = 5;
    }

    protected override IReadOnlyList<Route> GetRoutes() => routes;
    protected override bool ShouldKeep(Route route) => true;
    protected override Node? BuildPage(Route? route, RouteParams p) =>
        Div(Class("tab-panel"), base.BuildPage(route, p) ?? P("No tab"));
}
```

## Warning before the tab closes

`BeforeLeave` covers navigations inside the app. For closing or reloading the tab, the browser shows
its own prompt:

```csharp
Router.Current!.BeforeUnload(() => form.IsDirty);   // reactive: follows the signals it reads
```

It's removed with the component that added it, or when the returned `IDisposable` is disposed.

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
