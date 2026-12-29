// NetWasm.UI publish-time prerendering (see NetWasm.UI.Prerender.targets and docs/deployment.md).
//
// Runs the published app in Node against an in-memory DOM: the bundled "nwui.dom" module picks up
// globalThis.__nwuiPrerenderHost, records the render batches, and the mounted tree is serialized into the
// mount element of the page. The browser shows that HTML at once; when the Wasm app starts it replaces it, or with
// --hydrate hydrates it (nwui.hydrate.js adopts the nodes of the mount target, and replaces those that differ).
//
//   node prerender.mjs --dir <publish dir> --module browser/App.mjs --html index.html
//                      [--export start] [--routes "/;/about=about.html"] [--base /app/] [--shell 404.html] [--hydrate]
//                      [--option name=value]...
//
// Each route renders in its own Node process (a Wasm instance and its static state serve one route).
//
// Packages can contribute to prerendered pages: while a route renders, globalThis.nwuiPrerender is set (it is
// absent in the browser), and a package's own JS module, running inside the app, can put markup into nodes the
// app created. See "contributions from packages" below. --option items (NetWasmUIPrerenderOption in the targets)
// pass settings from a package's build targets to its module; the core doesn't interpret them.

import { spawnSync } from "node:child_process";
import { readFileSync, writeFileSync, mkdirSync, mkdtempSync, rmSync } from "node:fs";
import { readFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import v8 from "node:v8";


function parseArgs(argv) {
  const out = {};
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (!a.startsWith("--")) continue;
    const next = argv[i + 1];
    const value = next === undefined || next.startsWith("--") ? true : (i++, next);
    if (a === "--option") { if (value !== true) (out.option ??= []).push(value); }
    else out[a.slice(2)] = value;
  }
  return out;
}

// ---- parent: render every route and write the pages ----

const START = "<!--nwui:prerender-->";
const END = "<!--/nwui:prerender-->";
// With --hydrate, the hydration script the page gets with its content (see hydrate.js), between these markers. It is
// written next to the page as a file, not inline, so a strict Content Security Policy ('self') allows it. Without it,
// the app replaces the prerendered content, and the page loads nothing more.
const HYDRATE_FILE = "nwui.hydrate.js";
const HYDRATE_START = "<!--nwui:hydrate-->";
const HYDRATE_END = "<!--/nwui:hydrate-->";
// After a route's <title>: the page's own title, which dom.mjs reads (meta[name=nwui-title]).
const TITLE_START = '<meta name="nwui-title" content="';
const TITLE_END = '">';

function main(a) {
  const dir = resolve(a.dir ?? ".");
  const htmlPath = resolve(dir, a.html ?? "index.html");
  let shell;
  try {
    shell = strip(readFileSync(htmlPath, "utf8"));
  } catch {
    console.log(`NetWasm.UI prerender: ${htmlPath} not found, skipped.`);
    return 0;
  }

  const base = normalizeBase(a.base && a.base !== true ? a.base : documentBase(shell));
  const routes = String(a.routes && a.routes !== true ? a.routes : "/")
    .split(";").map(r => r.trim()).filter(Boolean)
    .map(r => {
      const eq = r.indexOf("=");
      const path = eq < 0 ? r : r.slice(0, eq).trim();
      const output = eq < 0 ? "" : r.slice(eq + 1).trim();
      return { path: path.startsWith("/") ? path : "/" + path, output };
    })
    // A route listed twice renders once, with the last output given for it.
    .filter((r, i, all) => all.findLastIndex(o => o.path === r.path) === i);

  if (a.shell && a.shell !== true) writeFileSync(resolve(dir, a.shell), shell);

  // A file from an earlier publish with --hydrate.
  if (!a.hydrate) rmSync(resolve(dir, HYDRATE_FILE), { force: true });

  const work = mkdtempSync(join(tmpdir(), "nwui-prerender-"));
  try {
    for (const route of routes) {
      const result = join(work, "result.json");
      const child = spawnSync(process.execPath, [
        fileURLToPath(import.meta.url), "--render",
        "--dir", dir, "--module", a.module ?? "", "--export", a.export && a.export !== true ? a.export : "start",
        "--path", base + route.path, "--base", base, "--result", result,
        ...(a.hydrate ? ["--hydrate"] : []),
        ...(a.option ?? []).flatMap(o => ["--option", o]),
      ], { encoding: "utf8", timeout: 60_000 });

      let r = null;
      try { r = JSON.parse(readFileSync(result, "utf8")); } catch { /* reported below */ }
      rmSync(result, { force: true });
      if (child.status !== 0 || !r || r.error) {
        const detail = r?.error ?? (child.stderr || child.stdout || child.error?.message || `exit code ${child.status}`).trim();
        warn(`route ${route.path} failed: ${detail.split("\n").slice(0, 6).join(" | ")}`);
        continue;
      }

      const html = inject(shell, r, a.hydrate ? base : null);
      if (html === null) {
        warn(`mount target '${r.selector}' not found in ${htmlPath} (only an empty element selected by #id is supported).`);
        continue;
      }

      const out = resolve(dir, route.output || defaultOutput(route.path, a.html ?? "index.html"));
      mkdirSync(dirname(out), { recursive: true });
      writeFileSync(out, html);
      if (a.hydrate) writeFileSync(resolve(dir, HYDRATE_FILE), hydrateScript());
      console.log(`NetWasm.UI prerender: ${route.path} -> ${out} (${Buffer.byteLength(r.html)} bytes)`);
    }
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
  // Failed routes are reported as warnings (see the targets file); their pages stay as they were.
  return 0;
}

function warn(message) {
  console.log(`NetWasm.UI prerender warning: ${message}`);
}

// Removes a previous prerender, so publishing twice gives the same page and --shell gets the bare page.
function strip(html) {
  return html
    .replace(/<title>[\s\S]*?<\/title><meta name="nwui-title" content="([^"]*)">/i, (_, own) => `<title>${own}</title>`)
    .replace(/<!--nwui:prerender-->[\s\S]*?<!--\/nwui:prerender-->/g, "")
    .replace(/<!--nwui:hydrate-->[\s\S]*?<!--\/nwui:hydrate-->/g, "")
    .replace(/\sdata-nwui-prerender(="[^"]*")?/g, "");
}

function inject(shell, r, base) {
  const m = /^#([\w-]+)$/.exec(r.selector);
  if (!m) return null;
  const open = new RegExp(`<([a-zA-Z][\\w-]*)((?:\\s[^>]*?)?\\sid=(["']?)${m[1]}\\3(?:[\\s/][^>]*)?)>(\\s*)</\\1>`);
  const found = open.exec(shell);
  if (!found) return null;
  const [all, tag, attrs] = found;
  let html = shell.slice(0, found.index)
    + `<${tag}${attrs} data-nwui-prerender>${START}${r.html}${END}</${tag}>`
    + shell.slice(found.index + all.length);
  // The page's own title stays beside the route's: the app restores it when no title applies, and strip() puts it back.
  if (r.title) {
    html = html.replace(/<title>([\s\S]*?)<\/title>/i,
      (_, own) => `<title>${escapeText(r.title)}</title>${TITLE_START}${own.replace(/"/g, "&quot;")}${TITLE_END}`);
  }
  if (base === null) return html;
  // A classic script before </body>: it runs before the app's module scripts, which are deferred.
  const script = `${HYDRATE_START}<script src="${base}/${HYDRATE_FILE}"></script>${HYDRATE_END}`;
  const body = html.toLowerCase().lastIndexOf("</body");
  return body < 0 ? html + script : html.slice(0, body) + script + html.slice(body);
}

// hydrate.js (next to this file) without its comment lines and indentation, as NwUi.Server inlines it.
let hydrateSource = null;
function hydrateScript() {
  hydrateSource ??= readFileSync(join(dirname(fileURLToPath(import.meta.url)), "hydrate.js"), "utf8")
    .split("\n").map(l => l.trim()).filter(l => l !== "" && !l.startsWith("//")).join("\n");
  return hydrateSource;
}

// "/" -> index.html, "/about" -> about.html, "/docs/intro" -> docs/intro.html: hosts such as GitHub Pages,
// Netlify and Cloudflare Pages serve /about from about.html, without redirecting to /about/.
function defaultOutput(path, html) {
  const p = path.split(/[?#]/)[0].replace(/^\/+|\/+$/g, "");
  return p === "" ? html : p + ".html";
}

function documentBase(html) {
  const m = /<base\s[^>]*href=["']?([^"'\s>]*)/i.exec(html);
  if (!m) return "";
  try { return new URL(m[1], "http://x/").pathname; } catch { return ""; }
}

function normalizeBase(b) {
  const t = String(b ?? "").replace(/^\/+|\/+$/g, "");
  return t === "" ? "" : "/" + t;
}

// ---- child: render one route ----

async function renderRoute(a) {
  const write = r => writeFileSync(a.result, JSON.stringify(r));
  try {
    write(await render(a));
    process.exit(0);
  } catch (e) {
    write({ error: e?.stack ?? String(e) });
    process.exit(1);
  }
}

async function render(a) {
  // The page is made for users in any time zone, so its times are in UTC (UserTime) and not in this machine's zone.
  process.env.TZ = "UTC";

  // NetWasm needs Wasm exception handling with exnref; Node 22–24 have it behind a flag.
  const probe = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 4, 1, 96, 0, 0, 3, 2, 1, 0, 10, 8, 1, 6, 0, 31, 64, 0, 11, 11]);
  if (!WebAssembly.validate(probe)) v8.setFlagsFromString("--experimental-wasm-exnref");

  const dir = resolve(a.dir);
  const baseUrl = pathToFileURL(dir + "/").href;
  installPlatformShims();
  // No head: NetWasm's page module adds its modulepreload links only where document.head exists.
  const doc = { title: "", baseURI: baseUrl, head: null, querySelector: () => null, querySelectorAll: () => [], documentElement: { dataset: {} } };
  globalThis.document ??= doc;

  const dom = createPrerenderHost({ path: a.path, base: a.base ?? "" });
  globalThis.__nwuiPrerenderHost = dom.host;
  globalThis.nwuiPrerender = contributions(dom.nodes, parseOptions(a.option ?? []), a.hydrate === true);

  const mod = await import(new URL(a.module, baseUrl).href);
  const app = await mod.open();
  const start = app[a.export];
  if (typeof start !== "function") throw new Error(`the module has no export '${a.export}'`);
  try {
    await start.call(app);
  } catch (e) {
    throw dom.error ?? e;
  }

  // Let effects that settle right away (timers, resolved promises, local fetches) render, then snapshot.
  const began = Date.now();
  while (Date.now() - began < 3000 && Date.now() - dom.lastBatch < 100) await new Promise(r => setTimeout(r, 20));
  if (dom.error) throw dom.error;
  if (dom.batches === 0) throw new Error("the app rendered nothing");
  if (!dom.mount) throw new Error("the app did not mount");

  return { selector: dom.mount.selector, html: dom.mount.nodes.map(n => serialize(n)).join(""), title: globalThis.document.title || "" };
}

function installPlatformShims() {
  const realFetch = globalThis.fetch;
  globalThis.fetch = async (input, init) => {
    const url = new URL(typeof input === "string" || input instanceof URL ? String(input) : input.url);
    if (url.protocol !== "file:") return realFetch(input, init);
    try {
      const body = await readFile(url);
      const type = url.pathname.endsWith(".wasm") ? "application/wasm"
        : url.pathname.endsWith(".json") ? "application/json"
        : url.pathname.endsWith(".mjs") || url.pathname.endsWith(".js") ? "text/javascript" : "application/octet-stream";
      return new Response(body, { status: 200, headers: { "content-type": type } });
    } catch {
      return new Response("Not Found", { status: 404, statusText: "Not Found" });
    }
  };

  // The runtime imports verified modules through blob: URLs, which Node's ESM loader rejects.
  const parts = new WeakMap();
  const NodeBlob = globalThis.Blob;
  globalThis.Blob = class extends NodeBlob {
    constructor(p = [], o) { super(p, o); parts.set(this, p); }
  };
  URL.createObjectURL = blob => {
    const chunks = (parts.get(blob) ?? []).map(x => typeof x === "string" ? Buffer.from(x)
      : ArrayBuffer.isView(x) ? Buffer.from(x.buffer, x.byteOffset, x.byteLength) : Buffer.from(x));
    return `data:${blob.type || "text/javascript"};base64,` + Buffer.concat(chunks).toString("base64");
  };
  URL.revokeObjectURL = () => {};
}

// ---- the in-memory DOM host ----

const VOID = new Set(["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"]);
const RAW_TEXT = new Set(["script", "style"]);
const BOOLEAN_PROPS = new Set(["checked", "selected", "disabled", "hidden", "readonly", "required", "multiple", "open", "autofocus"]);

function element(tag) { return { type: 1, tag: tag.toLowerCase(), attrs: new Map(), children: [], parent: null }; }
function text(data, raw = false) { return { type: 3, data, raw, parent: null }; }
function comment(data) { return { type: 8, data, parent: null }; }

function detach(n) {
  const p = n.parent;
  if (!p) return;
  const i = p.children.indexOf(n);
  if (i >= 0) p.children.splice(i, 1);
  n.parent = null;
}

function append(parent, child) { detach(child); parent.children.push(child); child.parent = parent; }

function insertBefore(ref, child) {
  const p = ref.parent;
  if (!p) return;
  detach(child);
  p.children.splice(p.children.indexOf(ref), 0, child);
  child.parent = p;
}

function clone(n) {
  if (n.type === 3) return text(n.data, n.raw);
  if (n.type === 8) return comment(n.data);
  const c = element(n.tag);
  for (const [k, v] of n.attrs) c.attrs.set(k, v);
  for (const child of n.children) append(c, clone(child));
  return c;
}

function createPrerenderHost({ path, base }) {
  const nodes = new Map();
  const templates = new Map();
  const state = { batches: 0, lastBatch: Date.now(), mount: null, host: null, error: null, nodes };

  const setAttr = (n, name, value, raw = false) => n.attrs.set(name, { value, raw });

  function apply(bytes) {
    const r = new Reader(bytes);
    while (!r.done) {
      const op = r.u8();
      switch (op) {
        case 1: case 30: { const id = r.i32(); nodes.set(id, element(r.str())); break; }
        case 2: { const id = r.i32(); nodes.set(id, text(r.str())); break; }
        case 3: nodes.set(r.i32(), comment("")); break;
        case 4: { const n = nodes.get(r.i32()); n.data = r.str(); n.raw = false; break; }
        case 19: { const n = nodes.get(r.i32()); n.data = "" + r.i32(); n.raw = false; break; }
        case 5: { const n = nodes.get(r.i32()); const name = r.str(); setAttr(n, name, r.str()); break; }
        case 6: { const n = nodes.get(r.i32()); n.attrs.delete(r.str()); break; }
        case 7: {
          const n = nodes.get(r.i32());
          const name = r.str();
          const value = r.str();
          if (name === "value" && n.tag === "textarea") { n.children.length = 0; append(n, text(value)); }
          // A <select> has no value attribute: its option with that value is serialized as selected instead.
          else if (name === "value" && n.tag === "select") n.selectedValues = new Set([value]);
          // A file input's value is the browser's (the file binders clear it): nothing to write.
          else if (name === "value" && n.tag === "input" && n.attrs.get("type")?.value?.toLowerCase() === "file") { }
          else if (name === "value") setAttr(n, "value", value);
          else if (name === "className") setAttr(n, "class", value);
          else if (name === "textContent") { n.children.length = 0; append(n, text(value)); }
          else if (name === "innerText") {
            // As the browser does: each line break becomes a <br>.
            n.children.length = 0;
            value.split("\n").forEach((line, i) => { if (i > 0) append(n, element("br")); if (line) append(n, text(line)); });
          }
          break;
        }
        case 8: {
          const n = nodes.get(r.i32());
          const name = r.str().toLowerCase();
          const on = r.u8() !== 0;
          if (BOOLEAN_PROPS.has(name)) { if (on) setAttr(n, name, ""); else n.attrs.delete(name); }
          else if (name === "inert") n.inert = on;   // not serialized; only hasContent reads it
          break;
        }
        case 9: {
          const parent = nodes.get(r.i32());
          const child = nodes.get(r.i32());
          if (parent.type === 8) insertBefore(parent, child); else append(parent, child);
          break;
        }
        case 10: { const ref = nodes.get(r.i32()); insertBefore(ref, nodes.get(r.i32())); break; }
        // RemoveAnimated (28) has nothing to animate here: remove at once.
        case 11:
        case 28: {
          const n = nodes.get(r.i32());
          if (n) {
            detach(n);
            if (state.mount) state.mount.nodes = state.mount.nodes.filter(m => m !== n);
          }
          break;
        }
        case 12: nodes.delete(r.i32()); break;
        case 20: {
          const first = nodes.get(r.i32());
          const end = nodes.get(r.i32());
          const p = first.parent;
          const from = p.children.indexOf(first);
          for (const c of p.children.splice(from, p.children.indexOf(end) - from)) c.parent = null;
          break;
        }
        // Listeners do nothing here, but their ops must be skipped whole: a PreventDefaultKeys listener (flags & 64)
        // carries its key list after the flags (see Op.cs), so read it or the next op is read from inside the list.
        case 13: r.i32(); r.str(); r.i32(); skipKeys(r, r.u8()); break;
        case 14: r.i32(); r.i32(); break;
        case 15: {
          const n = nodes.get(r.i32());
          const selector = r.str();
          state.mount ??= { selector, nodes: [] };
          if (state.mount.selector === selector) state.mount.nodes.push(n);
          break;
        }
        case 16: r.i32(); break;
        case 29: r.i32(); r.u8(); break;
        // DefineSvgTemplate (31) as DefineTemplate: the page's HTML parser puts the serialized markup, which sits
        // inside its <svg>, in the SVG namespace.
        case 17: case 31: { const id = r.i32(); templates.set(id, defineTemplate(r.str())); break; }
        case 18: {
          const t = templates.get(r.i32());
          const first = r.i32();
          const root = clone(t.root);
          nodes.set(first, root);
          t.paths.forEach((p, h) => {
            let n = root;
            for (const i of p) n = n.children[i];
            nodes.set(first + 1 + h, n);
          });
          break;
        }
        // Element.Call: no DOM methods to run while prerendering.
        case 32: {
          // SetSelectedValues: the options of this <select multiple> with these values are serialized as selected.
          const n = nodes.get(r.i32());
          const set = new Set();
          for (let count = r.i32(); count > 0; count--) set.add(r.str());
          n.selectedValues = set;
          break;
        }
        case 21: { r.i32(); r.str(); const count = r.u8(); for (let i = 0; i < count; i++) r.str(); break; }
        // Document/window listeners and resize observers do nothing here.
        case 22: r.u8(); r.str(); r.i32(); skipKeys(r, r.u8()); r.i32(); break;
        case 23: r.i32(); break;
        case 24: r.i32(); r.i32(); break;
        // Scrolling (Element.ScrollTo, ScrollBy, Html.ScrollWindowTo, ScrollWindowBy) has nothing to scroll while prerendering: id, mode, two doubles.
        case 33: r.i32(); r.u8(); r.pos += 16; break;
        // Portals are not prerendered: their content appears once the app runs.
        case 25: r.i32(); r.str(); break;
        // Template listeners (rows) are skipped like any other listener.
        case 26: r.i32(); r.i32(); r.str(); r.u8(); skipKeys(r, r.u8()); break;
        case 27: {
          const first = r.i32();
          const end = first + r.i32();
          for (let id = first; id < end; id++) nodes.delete(id);
          break;
        }
        default:
          throw new Error(`NetWasm.UI prerender: unknown opcode ${op}`);
      }
    }
  }

  state.host = Object.freeze({
    applyBatch(bytes) {
      state.batches++;
      state.lastBatch = Date.now();
      // An exception here would surface as an anonymous managed error, so keep it for the report.
      try { apply(bytes); } catch (e) { state.error ??= e; throw e; }
    },
    subscribe() { return { dispose() {} }; },
    currentPath: () => path,
    navigate() {},
    onPopState() { return { dispose() {} }; },
    // A route title becomes the prerendered page's <title>; null (none) keeps index.html's.
    setTitle(title) { globalThis.document.title = title ?? ""; },
    // Guards and the unload warning have no meaning without a browser.
    scrollToTop() {},
    historyPosition: () => 0,
    historyGo() {},
    setUnloadWarning() {},
    basePath: () => base,
    baseUri: () => "http://localhost" + base + "/",
    devState: () => "",
    devConnect() { return { dispose() {} }; },
    devPut() {},
    nodeById: () => null,
    getRect: () => new Float64Array(4),
    activeElementId: () => 0,
    contains: () => false,
    getText: () => "",
    comparePosition: () => 0,
    // Slot fallback content asks this after the build: the same rules as dom.mjs's hasContent (elements and
    // non-whitespace text count, comments don't, nor an element leaving through animate-exit).
    hasContent(startId, endId) {
      const s = nodes.get(startId), e = nodes.get(endId), p = s?.parent;
      if (!p || p !== e?.parent) return true;
      for (let i = p.children.indexOf(s) + 1; i < p.children.length && p.children[i] !== e; i++) {
        const n = p.children[i];
        if (n.type === 3 ? n.data.trim() : n.type === 1 && !((n.inert || n.attrs.has("inert")) && n.attrs.get("data-state")?.value === "closed")) return true;
      }
      return false;
    },
    viewport: () => new Float64Array(4),
    dispose() {},
  });
  return state;
}

// ListenerFlags.PreventDefaultKeys: the op has the key list (a str) after the flags byte.
function skipKeys(r, flags) { if (flags & 64) r.str(); }

class Reader {
  constructor(bytes) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.pos = 0;
    this.decoder = new TextDecoder();
  }
  get done() { return this.pos >= this.bytes.length; }
  u8() { return this.bytes[this.pos++]; }
  i32() { const v = this.view.getInt32(this.pos, true); this.pos += 4; return v; }
  str() {
    const len = this.view.getUint32(this.pos, true);
    this.pos += 4;
    const s = this.decoder.decode(this.bytes.subarray(this.pos, this.pos + len));
    this.pos += len;
    return s;
  }
}

// Mirrors defineTemplate in dom.mjs: holes are the root, elements with a `$` attribute, <!--$--> (an empty
// text node) and <!--@--> (an insertion point), in document order. Template text is kept as written.
function defineTemplate(html) {
  const fragment = element("#fragment");
  parseHtml(html, fragment);
  removeBlankText(fragment);
  const first = fragment.children[0];
  if (!first || first.type !== 1 || fragment.children.length !== 1) throw new Error("NetWasm.UI: a template needs exactly one root element");
  first.attrs.delete("$");

  const holes = [];
  (function walk(n) {
    for (const c of n.children) {
      if (c.type === 1) {
        if (c.attrs.has("$")) { c.attrs.delete("$"); holes.push(c); }
        walk(c);
      } else if (c.type === 8 && (c.data === "$" || c.data === "@")) {
        holes.push(c);
      }
    }
  })(first);

  const paths = holes.map(n => {
    const p = [];
    for (; n !== first; n = n.parent) p.unshift(n.parent.children.indexOf(n));
    return p;
  });
  for (const n of holes) {
    if (n.type !== 8) continue;
    if (n.data === "$") { const t = text(""); insertBefore(n, t); detach(n); }
    else n.data = "";
  }
  // Paths were taken before the <!--$--> swaps; the replacement text sits at the same index.
  return { root: first, paths };
}

function removeBlankText(n) {
  if (n.type !== 1) return;
  n.children = n.children.filter(c => !(c.type === 3 && c.data.includes("\n") && c.data.trim() === ""));
  for (const c of n.children) removeBlankText(c);
}

function parseHtml(html, root) {
  let cur = root;
  let i = 0;
  const pushText = s => { if (s) append(cur, text(s, true)); };
  while (i < html.length) {
    const lt = html.indexOf("<", i);
    if (lt < 0) { pushText(html.slice(i)); break; }
    pushText(html.slice(i, lt));
    if (html.startsWith("<!--", lt)) {
      const end = html.indexOf("-->", lt + 4);
      const stop = end < 0 ? html.length : end;
      append(cur, comment(html.slice(lt + 4, stop)));
      i = end < 0 ? html.length : end + 3;
      continue;
    }
    if (html[lt + 1] === "/") {
      const end = html.indexOf(">", lt);
      const tag = html.slice(lt + 2, end < 0 ? html.length : end).trim().toLowerCase();
      for (let n = cur; n && n !== root; n = n.parent) {
        if (n.tag === tag) { cur = n.parent; break; }
      }
      i = end < 0 ? html.length : end + 1;
      continue;
    }
    if (!/[a-zA-Z]/.test(html[lt + 1] ?? "")) { pushText("<"); i = lt + 1; continue; }

    const m = /^<([a-zA-Z][\w:-]*)/.exec(html.slice(lt));
    const el = element(m[1]);
    let p = lt + m[0].length;
    let selfClosing = false;
    for (;;) {
      while (/\s/.test(html[p] ?? "")) p++;
      if (p >= html.length) break;
      if (html[p] === ">") { p++; break; }
      if (html.startsWith("/>", p)) { selfClosing = true; p += 2; break; }
      const nm = /^[^\s"'>/=]+/.exec(html.slice(p));
      if (!nm) { p++; continue; }
      p += nm[0].length;
      while (/\s/.test(html[p] ?? "")) p++;
      let value = "";
      if (html[p] === "=") {
        p++;
        while (/\s/.test(html[p] ?? "")) p++;
        const q = html[p];
        if (q === '"' || q === "'") {
          const end = html.indexOf(q, p + 1);
          value = html.slice(p + 1, end < 0 ? html.length : end);
          p = end < 0 ? html.length : end + 1;
        } else {
          const v = /^[^\s>]*/.exec(html.slice(p))[0];
          value = v;
          p += v.length;
        }
      }
      el.attrs.set(nm[0].toLowerCase(), { value, raw: true });
    }
    append(cur, el);
    i = p;
    if (selfClosing || VOID.has(el.tag)) continue;
    if (RAW_TEXT.has(el.tag) || el.tag === "textarea" || el.tag === "title") {
      const close = html.toLowerCase().indexOf(`</${el.tag}`, i);
      const stop = close < 0 ? html.length : close;
      if (stop > i) append(el, text(html.slice(i, stop), true));
      const gt = close < 0 ? html.length : html.indexOf(">", close);
      i = gt < 0 ? html.length : gt + 1;
      continue;
    }
    cur = el;
  }
}

// ---- contributions from packages ----
//
// globalThis.nwuiPrerender, set only while a route renders:
//   version              1; a package checks `globalThis.nwuiPrerender?.version >= 1` and does nothing otherwise.
//   options              the build's --option name=value pairs, as a frozen object (values are strings).
//   parse(html)          the template parser, returning plain nodes (below) with source: true.
//   insert(id, nodes, { before })
//                        puts plain nodes into the node the app created with that id: as an element's children
//                        (it must be an element with none), or, with before: true, before it (a fragment's anchor).
//                        Returns false, and writes nothing, if the node is unknown or the target is refused, and
//                        always with --hydrate (below).
//
// Plain nodes:
//   { type: "element", tag, attrs: [[name, value], ...], children: [...], source? }
//   { type: "text", data, source? }
//   { type: "comment", data }
// source: true means values are as written in HTML (character references not decoded), as parse() returns them;
// otherwise they are plain text and fully escaped.
//
// Whatever a package inserts, the page stays well-formed, so the rest of it (the app's module script included)
// is parsed as before. These rules are not a sanitizer: handlers and URLs pass; content policy is the package's.
//   - nodes are serialized, never pasted as a string, so every element and comment is closed;
//   - a <script> the package creates is dropped (inserted at runtime it would never run; in a page it would), a
//     <plaintext> unwrapped; <base> and <meta http-equiv> are dropped (they would change where the page's own module
//     script loads from, or reload the page), and so are shadowroot* attributes (a declarative shadow root hides the
//     app's nodes before the app starts);
//   - names that aren't valid tag or attribute names drop the element (with its content) or the attribute;
//   - a comment that could end early or that looks like the prerender or hydration markers is dropped, and so are
//     attribute values with those markers, data-nwui-* attributes and id="nwui-state": strip() and hydration read
//     them (the last as the transfer state). "<" and ">" in contributed attribute values are written as references;
//     the app's own values are written as before;
//   - raw text and escapable raw text elements (style, xmp, iframe, noembed, noframes, noscript, textarea, title)
//     take text only, in any context, whether the package created them or the app did (the insert target); text that
//     contains their end tag, joined, is refused, and so is before: true inside one of them;
//   - so does a <script> the app created (a JSON-LD block for a package to fill, say);
//   - text for an element whose text is written as it is (all of those but textarea and title) is refused if it holds
//     any "<": then nothing in it is markup, whatever the element turns out to be inside. Whether it is written as it
//     is or escaped is decided when the page is written, from the element's ancestors then (inside svg and math all
//     text is escaped), since the app may attach or move the target after the insert;
//   - insert refuses a <plaintext> the app created, as a target and as an anchor's parent, and any node the app put
//     inside a text-only element or a plaintext: the parser reads all of it as text. The page is written by the same
//     rule, so contributed nodes the app moves into one later are left out;
//   - nodes nested deeper than MAX_DEPTH throw a RangeError, and insert writes nothing;
//   - with --hydrate, insert refuses everything: hydration adopts the page's nodes by position against the app's own
//     tree, which has no contributed nodes, so they would be removed and shift the app's nodes out of place.

// Text only, in every context. Inside svg and math these are not raw text, but the HTML parser switches back to HTML
// at foreignObject, desc, an svg title, annotation-xml and any tag that breaks out of foreign content, where they are
// raw text again. Tracking those switches is a guess about the parser; text only is safe either way, and only the
// escaping of the text depends on the guess (escaped text cannot end the element in any context).
// "script" here is only ever the app's: a package's <script> is dropped before its children are looked at.
const TEXT_ONLY = new Set(["style", "xmp", "iframe", "noembed", "noframes", "noscript", "textarea", "title", "script"]);
const VERBATIM = new Set(["style", "xmp", "iframe", "noembed", "noframes", "noscript", "script"]);
const TAG_NAME = /^[a-zA-Z][\w:-]*$/;
const ATTR_NAME = /^[^\s"'>/=\u0000-\u001f\u007f]+$/;
// The page's own markers: the prerender and hydration blocks strip() removes on the next publish, and <!--nw-->, which
// hydration reads as the boundary between two text nodes.
const MARKER = /nwui:(?:prerender|hydrate)/;
const MARKER_COMMENT = /^-?>|<!--|--!?>|<!-?$|nwui:(?:prerender|hydrate)|^nw$/;
// Far deeper than any page, and well within the stack the recursive walks below need.
const MAX_DEPTH = 1000;

function parseOptions(list) {
  const o = Object.create(null);
  for (const item of list) {
    const eq = String(item).indexOf("=");
    if (eq > 0) o[item.slice(0, eq)] = item.slice(eq + 1);
  }
  return Object.freeze(o);
}

function contributions(nodes, options, hydrate) {
  return Object.freeze({
    version: 1,
    options,
    parse(html) {
      const scratch = element("#fragment");
      parseHtml(String(html), scratch);
      return scratch.children.map(n => toPlain(n, 0));
    },
    insert(id, list, { before = false } = {}) {
      // hydrate.js matches the page's nodes to the app's tree by position; nodes the app's tree doesn't have would be
      // removed (with a mismatch warning) and, before an anchor, would shift the app's own nodes so they are replaced
      // rather than adopted.
      if (hydrate) return false;
      const target = nodes.get(id);
      if (!target || !Array.isArray(list)) return false;
      if (before) {
        const parent = target.parent;
        // Inside a text-only element the joined-text check would have to include the neighbours' text; an anchor
        // there is no place for content anyway.
        if (!parent || TEXT_ONLY.has(parent.tag)) return false;
        if (sealed(parent)) return false;
        // One pass over the siblings for the whole list: insertBefore per node would find the anchor again each time.
        const added = fromPlain(list, parent, 0);
        const kids = parent.children;
        const tail = kids.splice(kids.indexOf(target));
        for (const n of added) { n.parent = parent; kids.push(n); }
        for (const n of tail) kids.push(n);
        return true;
      }
      if (target.type !== 1 || target.children.length || VOID.has(target.tag)) return false;
      if (target.tag === "plaintext" || sealed(target.parent)) return false;
      const added = fromPlain(list, target, 0);
      if (added === null) return false;
      for (const n of added) append(target, n);
      return true;
    },
  });
}

function toPlain(n, depth) {
  if (depth > MAX_DEPTH) throw tooDeep();
  if (n.type === 3) return { type: "text", data: n.data, source: true };
  if (n.type === 8) return { type: "comment", data: n.data };
  return { type: "element", tag: n.tag, attrs: [...n.attrs].map(([k, { value }]) => [k, value]),
    children: n.children.map(c => toPlain(c, depth + 1)), source: true };
}

function tooDeep() { return new RangeError(`nwuiPrerender: nodes nested more than ${MAX_DEPTH} deep`); }

const isForeign = n => n?.tag === "svg" || n?.tag === "math";
const seals = n => n.type === 1 && (TEXT_ONLY.has(n.tag) || n.tag === "plaintext");

// Walks up once per insert: whether `n` or an ancestor is text only or plaintext. The app's own nodes inside those are
// read as text, so whatever went into them would be too. serialize() applies the same rule when the page is written.
function sealed(n) {
  for (; n; n = n.parent) if (seals(n)) return true;
  return false;
}

// Plain nodes -> the host's nodes, marked as contributed, applying the page-integrity rules above. `parent` is where
// they will go. Returns null when `parent` is text-only and the text is refused: the caller drops the element or
// refuses the insert. Throws past MAX_DEPTH, before anything is attached.
function fromPlain(list, parent, depth) {
  if (depth > MAX_DEPTH) throw tooDeep();
  const parentTag = parent?.type === 1 ? parent.tag : "";
  if (TEXT_ONLY.has(parentTag)) return textOnly(list, parentTag);
  const out = [];
  for (const p of list) {
    if (!p || typeof p !== "object") continue;
    if (p.type === "text") {
      out.push(contributedText(p));
    } else if (p.type === "comment") {
      const data = String(p.data ?? "");
      if (MARKER_COMMENT.test(data)) continue;
      out.push(contributed(comment(data)));
    } else if (p.type === "element") {
      const tag = String(p.tag ?? "");
      if (!TAG_NAME.test(tag)) continue;
      const lower = tag.toLowerCase();
      if (lower === "script" || lower === "base") continue;
      const el = contributed(element(lower));
      let httpEquiv = false;
      for (const a of Array.isArray(p.attrs) ? p.attrs : []) {
        if (!Array.isArray(a)) continue;
        const name = String(a[0] ?? "").toLowerCase();
        const value = String(a[1] ?? "");
        if (name === "http-equiv") httpEquiv = true;
        if (!ATTR_NAME.test(name) || name.startsWith("data-nwui-") || name.startsWith("shadowroot")) continue;
        if (MARKER.test(value)) continue;
        // A value as written may spell the id with character references (nwui&#45;state); one with none is compared
        // as it is, one with any is refused rather than decoded.
        if (name === "id" && (value === "nwui-state" || (p.source && value.includes("&")))) continue;
        el.attrs.set(name, { value, raw: !!p.source });
      }
      if (lower === "meta" && httpEquiv) continue;
      const kids = VOID.has(lower) ? [] : Array.isArray(p.children) ? p.children : [];
      const children = fromPlain(kids, el, depth + 1);
      if (children === null) continue;
      if (lower === "plaintext") { out.push(...children); continue; }
      for (const c of children) append(el, c);
      out.push(el);
    }
  }
  return out;
}

function contributed(n) { n.contributed = true; return n; }

// Kept as given; serialize() escapes it, or writes it as it is in a raw text element (see contributedTextHtml).
function contributedText(p) {
  const n = contributed(text(String(p.data ?? "")));
  n.source = !!p.source;
  return n;
}

// The text children of a text-only element; other nodes are dropped. Checked on the joined text, so pieces cannot add
// up to a refused one ("<" then "/style>"). Text that may be written as it is holds no "<" at all: CSS and JSON don't
// need one (JSON.stringify doesn't escape "<", so a package replaces it with \u003c itself), and without one nothing
// is markup, whether the parser reads the element as raw text or, inside svg, as an ordinary element. In a script that
// also rules out <!-- and <script, which can keep its end tag from closing it. Escapable raw text is always escaped, so only its end tag is refused: ASCII case-insensitive, as
// the parser matches it (toLowerCase also folds a few non-ASCII letters, which can only refuse more). null: refused.
function textOnly(list, tag) {
  const parts = list.filter(p => p?.type === "text");
  const joined = parts.map(p => String(p.data ?? "")).join("");
  if (VERBATIM.has(tag) ? joined.includes("<") : joined.toLowerCase().includes("</" + tag)) return null;
  if (MARKER.test(joined)) return null;
  return parts.map(contributedText);
}

// A contributed text node's HTML. `verbatim`: its parent is a raw text element in HTML content (decided by serialize()
// from the ancestors the node has when the page is written); textOnly() made sure such text holds no "<".
// Otherwise it is escaped; text as written keeps its character references.
function contributedTextHtml(n, verbatim) {
  if (verbatim) return n.data;
  return n.source ? n.data.replace(/</g, "&lt;").replace(/>/g, "&gt;") : escapeText(n.data);
}

function escapeText(s) { return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;"); }
function escapeAttr(s) { return s.replace(/&/g, "&amp;").replace(/"/g, "&quot;"); }
// A contributed attribute value: "<" and ">" become references too, since strip() looks for the page's markers with a
// regular expression that doesn't know about attributes. Only for contributed nodes: the app's own values are written
// as before, so a page without contributions keeps its bytes ([&>*]:p-2, title="a > b").
function escapeAngles(s) { return s.replace(/</g, "&lt;").replace(/>/g, "&gt;"); }

function textOf(n) { return n.type === 3 ? n.data : n.type === 1 ? n.children.map(textOf).join("") : ""; }

// selected: the selected values of the <select> this node is in, if they were set (its value, or a multiple one's values).
// foreign: an ancestor is svg or math. inText: an ancestor is text only or plaintext. Both are carried down, so the
// contribution rules follow where nodes are when the page is written, at no cost per node beyond the call.
function serialize(n, selected, foreign = false, inText = false) {
  if (n.type === 3) return n.raw || RAW_TEXT.has(n.parent?.tag) ? n.data : escapeText(n.data);
  if (n.type === 8) return `<!--${n.data}-->`;
  if (n.tag === "select") selected = n.selectedValues;
  let s = "<" + n.tag;
  for (const [k, { value, raw }] of n.attrs) {
    if (selected && n.tag === "option" && k === "selected") continue;
    // A value as written keeps its character references; a contributed one also escapes "<" and ">" (escapeAngles).
    if (value === "") { s += " " + k; continue; }
    const v = raw ? value.replace(/"/g, "&quot;") : escapeAttr(value);
    s += ` ${k}="${n.contributed ? escapeAngles(v) : v}"`;
  }
  if (selected && n.tag === "option" && selected.has(n.attrs.get("value")?.value ?? textOf(n).trim())) s += " selected";
  s += ">";
  if (VOID.has(n.tag)) return s;
  // As NwUi.Server's HtmlNode: the HTML parser joins adjacent text and drops empty text, so a <!--nw--> keeps the
  // nodes apart for hydration (dom.mjs). <pre>, <textarea> and <listing> drop one leading newline.
  const rawText = RAW_TEXT.has(n.tag) || n.tag === "textarea" || n.tag === "title";
  const dropsNewline = n.tag === "pre" || n.tag === "textarea" || n.tag === "listing";
  const childForeign = foreign || isForeign(n);
  // Contributed nodes: none below a text-only element or a plaintext, and only text directly in a text-only one.
  const shut = inText || n.tag === "plaintext";
  const textOnlyHere = TEXT_ONLY.has(n.tag);
  const verbatim = VERBATIM.has(n.tag) && !childForeign;
  for (let i = 0; i < n.children.length; i++) {
    const c = n.children[i];
    if (c.contributed && (shut || (textOnlyHere && c.type !== 3))) continue;
    if (c.type === 3) {
      if (i === 0 && dropsNewline && c.data.startsWith("\n")) s += "\n";
      if (!rawText && (c.data === "" || (i > 0 && n.children[i - 1].type === 3))) s += "<!--nw-->";
    }
    s += c.type === 3 && c.contributed ? contributedTextHtml(c, verbatim)
      : serialize(c, selected, childForeign, shut || textOnlyHere);
  }
  return s + `</${n.tag}>`;
}

// Last, so every class and constant above is initialized before the top-level await runs.
const args = parseArgs(process.argv.slice(2));

if (args.render) {
  await renderRoute(args);
} else {
  process.exitCode = main(args);
}
