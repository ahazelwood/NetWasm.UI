# Security

NetWasm.UI escapes what it renders and never evaluates JavaScript at run time. This page lists what
it protects against, what you still have to do yourself, how to secure Server Functions, and a
Content Security Policy that works.

## What NetWasm.UI does for you

- **Text is text.** Everything that `Text(...)` and `@expression` render, attribute values and
  form values are set with `textContent`, `setAttribute` or the DOM property, never as HTML. User
  input cannot inject markup. The E2E tests (`SecurityTests`) check this with route parameters and
  typed input.
- **No `eval`.** The renderer sends a binary batch of DOM operations to `dom.mjs`. There is no
  JavaScript generated at run time and no `new Function`.
- **Templates are compile-time HTML.** The static HTML of a `.nwui` template is a string the source
  generator produced. It is parsed once with `innerHTML` and never contains run-time data.

## What you must do yourself

- **Check URLs from users.** `href` and `src` are set as attributes, so a user-supplied
  `javascript:` URL still runs a script when clicked. Allow only `http:`, `https:` or paths on
  your own site. A path must not start with two slashes: `//evil.example/x` is a link to another
  site (protocol-relative). Browsers also read `\` as `/` in such URLs and drop tabs and line
  breaks anywhere in them, so `/\evil.example` and `/<tab>/evil.example` are the same link:

  ```csharp
  static string SafeUrl(string url)
  {
      if (url.IndexOfAny(['\t', '\n', '\r']) >= 0)
      {
          return "#";
      }

      if (url.StartsWith("https://", StringComparison.Ordinal) || url.StartsWith("http://", StringComparison.Ordinal))
      {
          return url;
      }

      // A path on this site: one slash, not followed by another slash or a backslash.
      return url.Length > 0 && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\')) ? url : "#";
  }
  ```

- **Use `@onclick`, not `onclick`.** `@onclick="Flip(post)"` runs C#. `onclick="…"` without the
  `@` is the browser's attribute: its value is JavaScript, which the policy below blocks. Never put
  data in one (`onclick="@text"`): without that policy, the text runs as a script.
- **Sanitize raw HTML.** There is no `innerHTML` binding. The community package
  [`NwUi.Contrib.RawHtml`](https://github.com/ahazelwood/NetWasm.UI.Contrib.RawHtml) adds one that
  sanitizes by default; under the policy below, add its `nwui-sanitize` policy to `trusted-types`.
  If you write your own through `[JSImport]`, sanitize the HTML first (for example with DOMPurify).
- **Treat `Template(html)` like code.** If you call the low-level `Template` API from C#, its HTML
  is trusted. Never build it from user data.
- **Keep `Element.Call` names constant.** `element.Call(method, args)` calls any method on the
  element, and the name is not checked against a list. Pass a fixed name (or use a helper such as
  `ShowModal()`), never a name that comes from user data. The arguments are always strings.
- **Keep secrets on the server.** Anyone who downloads the `.wasm` file can read everything in
  it, including strings and constants. API keys belong on the server.

## Secure Server Functions

[Server Functions](server-functions.md) are HTTP endpoints like any other. The package does part of
the work; the rest is yours.

### What the package does

- **Commands are protected against cross-site request forgery.** A command (`POST`, `PUT`, `PATCH`
  or `DELETE`) needs the `NwUi-Contract` header (400 without it), and a body must be JSON or
  MessagePack (415 otherwise). A form or a script on another site can't send that without a CORS
  preflight, which the server refuses unless you allow that origin. Both hosts, ASP.NET Core and
  `ServerFunctionHost`, check the same rules.
- **Bodies are limited** to `MaxRequestBodySize` (1 MiB by default; 413 above it).
- **Arguments are validated** before authorization and the implementation run, on HTTP and
  in-process calls alike: types, path segments and the `[Range]`, `[Required]`, `[StringLength]`,
  `[MinLength]` and `[MaxLength]` attributes on arguments and object properties.
- **No internals leak.** Exception messages and stack traces are never sent, except the message of
  a `ServerFunctionException` the implementation throws on purpose.
- **No caching unless you ask.** Commands, streams, errors and every query without
  `[Query(HttpCache = …)]` answer with `Cache-Control: no-store`.
- **Retried commands run once.** Only queries and idempotent commands (`PUT`, `DELETE`,
  `Idempotent = true`) are retried. Each call of an idempotent command carries an
  `NwUi-Idempotency-Key`. The server checks it after authorization and keeps it per user (the
  `NameIdentifier` claim, else the authenticated name) and operation. It refuses a key reused with
  other arguments (400) or that is not 1 to 128 printable ASCII characters (400). See
  [Retries and idempotency](server-functions.md#retries-and-idempotency).

### What you must do

- **Authorize every contract** with `RequireAuthorization(...)` or `Authorize(...)`, or say
  `AllowAnonymous()` on purpose. In the implementation, check that the caller may read or change
  the record it names: an ID in a URL or a body is user input.
- **Allow cross-origin calls only from origins you trust.** Never combine `AllowAnyOrigin` (or a
  reflected origin) with cookie authentication.
- **Detect lost updates.** When two users can edit the same record, send a version with the edit
  and throw `ServerConflictException` (409 `Conflict`) when it no longer matches. See
  [Optimistic concurrency](server-functions.md#optimistic-concurrency-409-conflict).
- **Mark a command idempotent only if running it twice is safe.** `PUT` and `DELETE` are
  idempotent by default and retried. Use `POST` for anything that appends, charges or sends.
- **Plan the idempotency store.** The default keeps keys and stored responses in memory, for 10
  minutes, per server instance. Stored responses hold the caller's result, so a shared store
  ([Redis](server-functions.md#redis) or your own `IServerIdempotencyStore`) must be as private as
  the data itself. Your own must also expire entries, and check the claim's token before it
  completes or releases a key; see
  [the idempotency store](server-functions.md#the-idempotency-store). With several instances and the
  memory store, a retry that reaches another instance runs the command again. Anonymous callers share one scope: a key is random, but don't rely on it as a
  secret.
- **Keep side effects out of queries.** A `[Query]` is a `GET`: browsers, proxies and the client
  may call it again or ahead of time, and it has no CSRF check. Anything that changes data is a
  command.

### Caching

A query can opt in to [HTTP caching](server-functions.md#http-caching) and to the
[client cache](data.md#caching). Both keep a result after the user saw it, so choose with care:

- **`HttpCacheMode.Public` is for data that is the same for everyone.** A CDN, a company proxy or
  a shared browser may keep a public response and give it to another user. It is a build error
  (`NWUI212`) on a contract that does not call `AllowAnonymous()` or that requires authorization,
  and registration throws when the generator could not check it. That is not enough on its own: a
  public query must also not read the user, cookies or headers to shape its result. Use
  `HttpCacheMode.Private` when in doubt; only the user's browser keeps a private response.
- **`MaxAge` delays changes.** Within it the browser answers from its cache without asking the
  server, even after a command invalidated the query, and even after the user lost access. Keep it
  short, or use `Private` without `MaxAge`: the browser then asks each time and gets a cheap `304`.
- **The client cache outlives the page that read it.** Call `QueryClient.Clear()` after sign-in,
  sign-out and tenant switches, so a kept result of another identity is never shown. Server
  renders never use the client cache.

## Content Security Policy

This strict policy works. `SecurityTests` runs `samples/Counter` under it in the CI browsers:

```
default-src 'self';
script-src 'self' 'wasm-unsafe-eval' blob:;
style-src 'self' 'unsafe-inline';
object-src 'none';
base-uri 'self';
frame-ancestors 'none';
require-trusted-types-for 'script';
trusted-types nwui
```

Send it from your host as a `Content-Security-Policy` HTTP header. A `<meta>` tag works too, but it
cannot set `frame-ancestors`. Where to set headers on each host: [Hosting](deployment.md#hosting).

| Directive | Why |
|---|---|
| `'wasm-unsafe-eval'` | Lets the page compile WebAssembly. It does not allow JavaScript `eval`. |
| `blob:` in `script-src` | The NetWasm runtime loads part of itself as a module from a `blob:` URL. |
| `trusted-types nwui` | `dom.mjs` creates a Trusted Types policy named `nwui` for template HTML. |
| `require-trusted-types-for 'script'` | Optional. The browser then rejects any other `innerHTML`. |
| `style-src 'unsafe-inline'` | `Style(...)` and `style="@…"` set inline `style` attributes. Without dynamic styles you can use `style-src 'self'`, or relax only `style-src-attr`. |
| `connect-src` | Covered by `default-src 'self'`. Add your API origins if `HttpClient` calls other hosts. |
| `worker-src` | Not needed: without it, [Web Workers](workers.md) fall back to `script-src`. If you set it, give it the same sources. |

### Test the policy

Test against a published build. The dev server (`nwui-dev`) injects a small live-reload script and
opens a WebSocket, which a strict policy blocks. You can also run the dev server with `--no-watch`.

## Report a vulnerability

Please report security issues privately through
[GitHub security advisories](https://github.com/matengo/NetWasm.UI/security/advisories/new), not in
public issues.
