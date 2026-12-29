// NetWasm.UI DOM host. Decodes the binary op batch produced by NetWasm.UI.Dom.Renderer
// and applies it to the real DOM. Keep opcodes in sync with src/NetWasm.UI/Dom/Op.cs.
//
// Two ways to use it:
//  - Bundled (default): declare this file as the "nwui.dom" NetWasmJavaScriptModule. The named exports
//    below then drive one default host over `document`.
//  - Per instance: don't bundle it (NetWasmUIAddDomModule=false plus a HostSupplied "nwui.dom" module item);
//    import this file from the page and pass a host per Wasm instance:
//      const host = createDomHost({ root: element });
//      const app = await open({ modules: { "nwui.dom": host } });
//    Each host keeps its own node table, listeners and templates, delegates events from its own root
//    and tags nodes with its own key, so several apps (or several instances of one app) can share a page.

// Opcodes as constants rather than an object: the minifier inlines a constant's number, but keeps an object's property
// names in every case label. DomOpcodeTests compares the numbers with Op in Op.cs.
const OP_CreateElement = 1;
const OP_CreateText = 2;
const OP_CreateAnchor = 3;
const OP_SetText = 4;
const OP_SetAttribute = 5;
const OP_RemoveAttribute = 6;
const OP_SetProperty = 7;
const OP_SetBoolProperty = 8;
const OP_AppendChild = 9;
const OP_InsertBefore = 10;
const OP_Remove = 11;
const OP_Release = 12;
const OP_AddListener = 13;
const OP_RemoveListener = 14;
const OP_Mount = 15;
const OP_Focus = 16;
const OP_DefineTemplate = 17;
const OP_CloneTemplate = 18;
const OP_SetTextInt = 19;
const OP_RemoveRange = 20;
const OP_Call = 21;
const OP_AddGlobalListener = 22;
const OP_RemoveGlobalListener = 23;
const OP_ObserveResize = 24;
const OP_Portal = 25;
const OP_TemplateListener = 26;
const OP_ReleaseBlock = 27;
const OP_RemoveAnimated = 28;
const OP_FocusEdge = 29;
const OP_CreateSvgElement = 30;
const OP_DefineSvgTemplate = 31;
const OP_SetSelectedValues = 32;
const OP_ScrollTo = 33;

const FLAG_PREVENT_DEFAULT = 1;
const FLAG_STOP_PROPAGATION = 2;
const SVG_NS = "http://www.w3.org/2000/svg";
const FLAG_PREVENT_DEFAULT_PLAIN_CLICK = 4;
const FLAG_CAPTURE = 8;
const FLAG_PASSIVE = 16;
// preventDefault only when the event carries files (a drag of files, a paste with files): a drop zone takes dropped
// files without stopping text from being dragged or pasted as usual.
const FLAG_PREVENT_DEFAULT_FILES = 32;
// preventDefault only for the keys in the listener's key list, which the op carries after the flags (keyList).
const FLAG_PREVENT_DEFAULT_KEYS = 64;
// The listener asks for the scroll position (ListenerFlags.ScrollPosition); every other listener's payload goes without it.
const FLAG_SCROLL_POSITION = 128;
// The input flag that marks the scroll position at the end of the payload (DomEvent.ScrollFlag).
const INPUT_SCROLL = 16;
const TABBABLE = 'a[href],area[href],button,input:not([type=hidden]),select,textarea,iframe,summary,audio[controls],video[controls],[contenteditable]:not([contenteditable=false]),[tabindex]';
const isTabbable = (el) => el.tabIndex >= 0 && !el.matches(':disabled') && !el.closest('[inert]') &&
  (el.checkVisibility ? el.checkVisibility({ visibilityProperty: true }) : el.getClientRects().length > 0);
// Focuses the first (or last) tabbable descendant of n, or n itself when it has none.
function focusEdge(n, last) {
  if (!n?.querySelectorAll) return;
  const all = n.querySelectorAll(TABBABLE);
  for (let i = last ? all.length - 1 : 0; last ? i >= 0 : i < all.length; i += last ? -1 : 1) {
    if (isTabbable(all[i])) { all[i].focus(); return; }
  }
  n.focus?.();
}
// Puts child before ref. A node that is already in the page (a keyed row moving) goes through moveBefore where the
// browser has it: insertBefore detaches the node first, which blurs a focused element inside it, and a keyboard user
// who reorders a list loses their place. moveBefore keeps focus, the caret and an IME composition, and also keeps
// running CSS animations and iframes. It refuses some moves (the node and its new parent must share a root).
function placeBefore(parent, child, ref) {
  if (child.isConnected && parent.moveBefore) {
    try { parent.moveBefore(child, ref); return; } catch { /* not movable: handled below as without moveBefore */ }
  }
  const active = child.isConnected ? child.ownerDocument.activeElement : null;
  if (!active || active === child.ownerDocument.body || !child.contains(active)) {
    parent.insertBefore(child, ref);
  } else if (child.parentNode === parent) {
    shiftAround(parent, child, ref);
  } else {
    reinsertFocused(parent, child, ref);
  }
}
// Moves child before ref, both in parent, without detaching child: the siblings between them go to its other side,
// which gives the same order. The focused element in child is never taken out of the page, so no blur, focus,
// focusout or focusin fires, a screen reader hears no focus change, and the caret and an IME composition are kept.
// It costs one move per sibling in between instead of one; only the row that holds focus takes this path, and a keyed
// list moves each row at most once per update, so an update stays linear in the number of rows.
function shiftAround(parent, child, ref) {
  if (ref === child) return;
  if (ref === null || child.compareDocumentPosition(ref) & 4 /* DOCUMENT_POSITION_FOLLOWING */) {
    // Moving down: the siblings from child up to ref go before child, in their order.
    for (let n = child.nextSibling; n !== ref;) { const next = n.nextSibling; parent.insertBefore(n, child); n = next; }
  } else {
    // Moving up: the siblings from ref up to child go after child; walking back keeps their order.
    for (let n = child.previousSibling; ;) {
      const prev = n.previousSibling;
      parent.insertBefore(n, child.nextSibling);
      if (n === ref) break;
      n = prev;
    }
  }
}
// Moves child, which holds focus, to another parent: it has to leave the page, so focus is put back on the same
// element afterwards, with preventScroll so the page does not jump to it. The selection of a text field is set again
// only if the move lost it: WebKit scrolls a focused field into view on setSelectionRange, preventScroll or not.
function reinsertFocused(parent, child, ref) {
  let active = child.ownerDocument.activeElement;
  while (active.shadowRoot?.activeElement) active = active.shadowRoot.activeElement;
  let selection = null;
  try {
    if (active.selectionStart != null) selection = [active.selectionStart, active.selectionEnd, active.selectionDirection];
  } catch { /* an input type without a text selection */ }
  parent.insertBefore(child, ref);
  if (active.getRootNode().activeElement === active) return;
  active.focus({ preventScroll: true });
  if (selection && (active.selectionStart !== selection[0] || active.selectionEnd !== selection[1] ||
    active.selectionDirection !== selection[2])) {
    try { active.setSelectionRange(...selection); } catch { /* the value changed type meanwhile */ }
  }
}
// Marks n closed and detaches it once the (finite) animations and transitions that starts have finished. C# has
// already let go of n, so it is inert meanwhile. Nothing to wait for: it goes at once.
function removeAnimated(n) {
  if (!n?.parentNode) return;
  let running = [];
  if (n.nodeType === 1 && n.getAnimations) {
    n.setAttribute("data-state", "closed");
    n.inert = true;
    running = n.getAnimations({ subtree: true }).filter(a => a.effect?.getComputedTiming().endTime !== Infinity);
  }
  if (running.length === 0) { n.remove(); return; }
  Promise.all(running.map(a => a.finished.catch(() => {}))).then(() => n.remove());
}
// getText: n's text, without aria-hidden="true" (any case) subtrees; a TreeWalker, so a deep tree can't overflow the stack.
function textOf(n) {
  let s = "", c, w = document.createTreeWalker(n, 5, e => /^true$/i.test(e.getAttribute?.("aria-hidden")) ? 2 : 1);
  while (c = w.nextNode()) if (c.nodeType === 3) s += c.data;
  return s;
}

const listenOptions = (flags) => (flags & (FLAG_CAPTURE | FLAG_PASSIVE)) ? { capture: !!(flags & FLAG_CAPTURE), passive: !!(flags & FLAG_PASSIVE) } : undefined;

const EV_CTRL = 1, EV_SHIFT = 2, EV_ALT = 4, EV_META = 8, EV_CHECKED = 16, EV_REPEAT = 32, EV_INSIDE = 64, EV_RELATED_INSIDE = 128;
// Model binding support (binding.mjs, the "nwui.binding" module): an event's input data and the value or selection
// of a bound <select>. Bundled only into apps that bind; without it, none of this happens.
const bindingSupport = () => globalThis[Symbol.for("nwui.binding")];

const decoder = new TextDecoder();
const encoder = new TextEncoder();
const EMPTY = new Uint8Array(0);

// Bubbling events get one listener on the host root per type; the handlers live on the node itself
// (node[key][type] = [handlerId, flags, ...]) and are found by walking up from the target.
// Delegated handlers therefore run after native listeners added directly on ancestors.
// Template.CanListen and the template compiler (TemplateEmitter.DelegatedEvents) have the same list; a unit test
// compares the three.
const DELEGATED = new Set([
  "click", "dblclick", "contextmenu", "input", "change", "beforeinput", "submit",
  "keydown", "keyup", "mousedown", "mouseup", "pointerdown", "pointerup", "focusin", "focusout",
]);

class Reader {
  constructor(bytes) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.pos = 0;
  }
  /** Starts reading another batch. */
  reset(bytes) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.pos = 0;
    return this;
  }
  get done() { return this.pos >= this.bytes.length; }
  u8() { return this.bytes[this.pos++]; }
  i32() { const v = this.view.getInt32(this.pos, true); this.pos += 4; return v; }
  str() {
    const len = this.view.getUint32(this.pos, true);
    this.pos += 4;
    const bytes = this.bytes;
    const start = this.pos;
    const end = start + len;
    this.pos = end;
    // Most strings in a batch are short ASCII (ids, labels, attribute and event names): building them
    // directly is several times faster than a TextDecoder call with its subarray.
    if (len <= 32) {
      let s = "";
      for (let i = start; i < end; i++) {
        const c = bytes[i];
        if (c > 0x7f) return decoder.decode(bytes.subarray(start, end));
        s += String.fromCharCode(c);
      }
      return s;
    }
    return decoder.decode(bytes.subarray(start, end));
  }
}

function isPlainClick(e) {
  return (e.button ?? 0) === 0 && !e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey;
}

// File support (files.mjs, the "nwui.files" module): which files an event brings, the table of files .NET names by
// id, and the walk of dropped folders. The build bundles that module only into apps that read files, and it plugs
// itself in here when the page loads it; without it, events report no files and the page carries no file code.
const fileSupport = () => globalThis[Symbol.for("nwui.files")];

// The scroll position a listener asks for (scroll.mjs, the "nwui.scroll" module), in apps that read it.
const scrollSupport = () => globalThis[Symbol.for("nwui.scroll")];

// Element.ScrollTo and ScrollBy, Html.ScrollWindowTo and ScrollWindowBy (scrollto.mjs, the "nwui.scrollto" module),
// in apps that scroll in code.
const scrollToSupport = () => globalThis[Symbol.for("nwui.scrollto")];

// The rect of a resize observation (resize.mjs, the "nwui.resize" module), in apps that observe sizes.
const resizeSupport = () => globalThis[Symbol.for("nwui.resize")];

const MODIFIER_BITS = { Ctrl: 1, Alt: 2, Shift: 4, Meta: 8 };
// A one-character key in lower case, on both sides of the match: e.key is "k" for Ctrl+K and "K" with Shift or Caps
// Lock, so "Ctrl+K" must match either, as a plain key matches with or without Shift.
// e.key is undefined on events that are not keyboard events (a key list on a click listener matches nothing).
const foldKey = (k) => k?.length === 1 ? k.toLowerCase() : k;
// A PreventDefaultKeys listener's key list ("ArrowDown Alt+ArrowDown Space"), read after its flags, as a set of
// modifier bits (Ctrl 1, Alt 2, Shift 4, Meta 8) followed by the key. Null for other listeners. .NET has checked the
// list (Listener.CheckKeys, or the template compiler for :preventKeys).
function keyList(r, flags) {
  if (!(flags & FLAG_PREVENT_DEFAULT_KEYS)) return null;
  const keys = new Set();
  // Split on exactly the separators .NET checked the list with (/\s/ also takes U+FEFF and others it rejects).
  next: for (const k of r.str().split(/[ \t\r\n]+/)) {
    if (!k) continue;
    // The last "+" that is not the final character ends the modifiers, so "+" and "Ctrl++" name the plus key.
    const at = k.length > 1 ? k.lastIndexOf("+", k.length - 2) : -1;
    let m = 0;
    if (at > 0) for (const mod of k.slice(0, at).split("+")) {
      // An unknown modifier skips the key rather than counting as none, which would prevent the bare key. (> 0, not a
      // truthiness test, so inherited names such as "toString" are unknown too.)
      const bit = MODIFIER_BITS[mod];
      if (!(bit > 0)) continue next;
      m |= bit;
    }
    const key = k.slice(at + 1);
    keys.add(m + (key === "Space" ? " " : foldKey(key)));
  }
  return keys;
}

// Whether a key list names the key of e: a key without Shift in the list also matches with Shift held. Never while an
// input method composes text (229: the keydown that starts it, in browsers without isComposing on it).
function namesKey(keys, e) {
  if (e.isComposing || e.keyCode === 229) return false;
  const m = (e.ctrlKey ? 1 : 0) | (e.altKey ? 2 : 0) | (e.metaKey ? 8 : 0);
  const key = foldKey(e.key);
  return keys.has(m + key) || (e.shiftKey && keys.has((m | 4) + key));
}

// What a listener's flags do to the event before its handler runs.
function applyFlags(e, flags, keys) {
  if (flags & FLAG_PREVENT_DEFAULT) e.preventDefault();
  if (keys && namesKey(keys, e)) e.preventDefault();
  if ((flags & FLAG_PREVENT_DEFAULT_PLAIN_CLICK) && isPlainClick(e)) e.preventDefault();
  if ((flags & FLAG_PREVENT_DEFAULT_FILES) && fileSupport()?.carries(e)) e.preventDefault();
  if (flags & FLAG_STOP_PROPAGATION) e.stopPropagation();
}

function containsNode(scope, n) {
  return !!(scope && n && typeof n.nodeType === "number" && scope.contains(n));
}

// Encodes the event as the record NetWasm.UI.DomEvent.Decode expects:
// u8 flags, i32 button, i32 clientX, i32 clientY, str key, str value, then, only when one is set,
// i32 targetId, i32 relatedTargetId, str newState, then, only when set or when input data follows, str pointerType, then
// input data (u8 inputFlags, u32 count, values, then the files, as files.mjs reports them). `idKey` reads a node's renderer id; `scope` is the node the listener is
// on (for relatedTarget containment); `within` is the element of a document/window listener. With
// FLAG_SCROLL_POSITION in `listenerFlags`, the payload ends with the scroll position of `scope`, or of the page when there is none.
function payloadFor(e, idKey, scope, within, listenerFlags) {
  const t = e.target;
  let key = "", value = "", flags = 0, button = 0, x = 0, y = 0;
  const targetId = (idKey && t?.[idKey]) | 0;
  const related = e.relatedTarget;
  const relatedId = (idKey && related?.[idKey]) | 0;
  const newState = typeof e.newState === "string" ? e.newState : "";
  const pointerType = typeof e.pointerType === "string" ? e.pointerType : "";

  if (within && containsNode(within, t)) flags |= EV_INSIDE;
  if (related && containsNode(within ?? scope, related)) flags |= EV_RELATED_INSIDE;
  if (e.ctrlKey) flags |= EV_CTRL;
  if (e.shiftKey) flags |= EV_SHIFT;
  if (e.altKey) flags |= EV_ALT;
  if (e.metaKey) flags |= EV_META;
  if (e.repeat) flags |= EV_REPEAT;

  if (typeof e.button === "number") { button = e.button; x = e.clientX | 0; y = e.clientY | 0; }
  if (typeof e.key === "string") key = e.key;

  const reads = t && (e.type === "input" || e.type === "change" || e.type === "blur" || e.type === "keydown" || e.type === "keyup");
  if (reads) {
    if (t.type === "checkbox" || t.type === "radio") { if (t.checked) flags |= EV_CHECKED; }
    if ("value" in t) value = String(t.value ?? "");
  }
  // binding.mjs: a contenteditable element's text in place of the value, and the input flags and values (the selection
  // of a <select multiple>) that go after the extended fields. The two modules share the input flags: composing (1) and
  // hasValues (2) are binding.mjs's, files (4) and filesCut (8) are files.mjs's.
  const input = bindingSupport()?.input(e, t, reads), values = input?.values;
  let inputFlags = input ? input.flags : 0;
  if (input?.value !== undefined) value = input.value;

  // Files, when file support is loaded: the input flags to add and the fields to append.
  const files = fileSupport()?.report(e);
  if (files) inputFlags |= files.flags;

  const scroll = (listenerFlags & FLAG_SCROLL_POSITION) ? scrollSupport()?.(scope) : null;
  if (scroll) inputFlags |= INPUT_SCROLL;

  const extended = targetId !== 0 || relatedId !== 0 || newState !== "" || pointerType !== "" || inputFlags !== 0;
  if (!extended && flags === 0 && button === 0 && x === 0 && y === 0 && key === "" && value === "") return EMPTY;

  // The input data, for the few events that have any (only with binding.mjs or files.mjs loaded): laid out field by
  // field after the extended fields. Every other event is written directly, with no temporary fields.
  let tail = null;
  if (inputFlags !== 0) {
    const fields = [{ u8: inputFlags }, values ? values.length : 0];
    if (values) fields.push(...values);
    if (files) fields.push(...files.fields);
    if (scroll) fields.push(...scroll);
    tail = encodeRecord(fields);
  }

  // Empty strings (most of them, for most events) skip the encoder and its Uint8Array.
  const keyBytes = key === "" ? EMPTY : encoder.encode(key);
  const valueBytes = value === "" ? EMPTY : encoder.encode(value);
  const stateBytes = newState === "" ? EMPTY : encoder.encode(newState);
  // pointerType is left out when empty, unless the input data follows it.
  const pointer = pointerType !== "" || !!tail;
  const pointerBytes = pointerType !== "" ? encoder.encode(pointerType) : EMPTY;
  const out = new Uint8Array(1 + 12 + 4 + keyBytes.length + 4 + valueBytes.length
    + (extended ? 12 + stateBytes.length + (pointer ? 4 + pointerBytes.length : 0) : 0) + (tail ? tail.length : 0));
  const view = new DataView(out.buffer);
  let p = 0;
  out[p++] = flags;
  view.setInt32(p, button, true); p += 4;
  view.setInt32(p, x, true); p += 4;
  view.setInt32(p, y, true); p += 4;
  view.setUint32(p, keyBytes.length, true); p += 4;
  out.set(keyBytes, p); p += keyBytes.length;
  view.setUint32(p, valueBytes.length, true); p += 4;
  out.set(valueBytes, p); p += valueBytes.length;
  if (extended) {
    view.setInt32(p, targetId, true); p += 4;
    view.setInt32(p, relatedId, true); p += 4;
    view.setUint32(p, stateBytes.length, true); p += 4;
    out.set(stateBytes, p); p += stateBytes.length;
    if (pointer) {
      view.setUint32(p, pointerBytes.length, true); p += 4;
      out.set(pointerBytes, p); p += pointerBytes.length;
    }
    if (tail) out.set(tail, p);
  }
  return out;
}

// Lays out the input data's fields in order (files.mjs gives its fields in the same form), little endian: a number as
// i32 (counts too, which are never negative), a string as u32 length + UTF-8 bytes, { u8 } as one byte and { f64 } as a
// double.
function encodeRecord(fields) {
  const parts = fields.map(v => typeof v === "string" ? encoder.encode(v) : v);
  let size = 0;
  for (const v of parts) size += typeof v === "number" ? 4 : v.u8 !== undefined ? 1 : v.f64 !== undefined ? 8 : 4 + v.length;
  const out = new Uint8Array(size);
  const view = new DataView(out.buffer);
  let p = 0;
  for (const v of parts) {
    if (typeof v === "number") { view.setInt32(p, v, true); p += 4; }
    else if (v.u8 !== undefined) out[p++] = v.u8;
    else if (v.f64 !== undefined) { view.setFloat64(p, v.f64, true); p += 8; }
    else { view.setUint32(p, v.length, true); out.set(v, p + 4); p += 4 + v.length; }
  }
  return out;
}

function windowHistory() {
  const currentPath = () => {
    const l = window.location;
    return l.pathname + l.search + l.hash;
  };
  // Entry indexes, for undoing a refused back step with history.go. An entry without one (the first, when the
  // router starts listening; a #fragment link's) gets the next.
  let last = -1;
  const position = () => last = history.state?.nwuiPos ?? (history.replaceState({ ...history.state, nwuiPos: ++last }, ""), last);
  return {
    currentPath,
    position,
    go: d => history.go(d),
    navigate(path, replace) {
      if (replace) {
        history.replaceState({ nwuiPos: position() }, "", path);
      } else {
        history.pushState({ nwuiPos: last = position() + 1 }, "", path);
        // A new page starts at the top, like a normal navigation; links to #fragments keep their position.
        if (!path.includes("#")) window.scrollTo(0, 0);
      }
    },
    onPopState(fn) {
      const handler = () => (position(), fn(currentPath()));
      position();
      window.addEventListener("popstate", handler);
      return { dispose() { window.removeEventListener("popstate", handler); } };
    },
  };
}

// The path of <base href>, without a trailing slash, or "" when the document has no <base>.
function documentBasePath(doc) {
  if (!doc.querySelector("base[href]")) return "";
  const p = new URL(doc.baseURI).pathname;
  return p.endsWith("/") ? p.slice(0, -1) : p;
}

// Trusted Types (CSP `require-trusted-types-for 'script'`): template HTML is the compile-time text
// from the .nwui generator, never user data, so the "nwui" policy passes it through unchanged.
// Allow it with `trusted-types nwui`. Created once, on the first template; null without Trusted Types.
let templatePolicy;
function trustedTemplateHtml(html) {
  if (templatePolicy === undefined) {
    try {
      templatePolicy = globalThis.trustedTypes?.createPolicy("nwui", { createHTML: s => s }) ?? null;
    } catch {
      templatePolicy = null; // The CSP does not allow the "nwui" policy; innerHTML reports the violation.
    }
  }
  return templatePolicy ? templatePolicy.createHTML(html) : html;
}

/**
 * Creates an independent DOM host: the import module "nwui.dom" for one Wasm instance.
 * @param {{ root?: Document | Element, basePath?: string, history?: { currentPath(): string, navigate(path: string, replace: boolean): void, onPopState(fn: (path: string) => void): { dispose(): void }, setTitle?(title: string | null): void, position?(): number, go?(delta: number): void } }} [options]
 *   `root`: where events are delegated from and mount selectors are resolved (default: `document`).
 *   An empty mount selector mounts directly into `root`.
 *   `history`: replaces the browser History API, e.g. when a shell owns the URL.
 *   `basePath`: the path the app is served under (default: the path of `<base href>`, or the site root).
 */
export function createDomHost(options = {}) {
  const root = options.root ?? document;
  const doc = root.nodeType === 9 ? root : root.ownerDocument;
  const hist = options.history ?? windowHistory();
  // Router.BeforeUnload. One per host: the window adds a function only once, so removing a shared one would end every host's warning.
  const warnOnUnload = e => e.preventDefault();
  // The live popstate subscriptions, for dispose(): on the window, a handler keeps the whole app in memory.
  const popStates = new Set();
  // The document's own title, saved before the first route title replaces it. A prerendered page has the route's
  // title, and keeps its own in <meta name="nwui-title"> (see prerender.mjs).
  let originalTitle;
  const key = Symbol("nwui");
  // The renderer's id of an element, so events can report their target and focus reads can answer with an id.
  const idKey = Symbol("nwui.id");
  // An element of a template clone that listens through the template (OP_TemplateListener): the listeners of
  // its hole, one object shared by every clone.
  const rowKey = Symbol("nwui.row");
  // Properties the renderer sets while the page is still server-rendered HTML (see hydrate.js).
  const propKey = Symbol("nwui.props");

  // Node ids are small integers that the renderer reuses once released, so an array indexes them without hashing
  // and stays dense however long the app runs.
  /** @type {(Node | undefined)[]} */
  const nodes = [];
  /** @type {Map<number, { node: Node, event: string, fn: EventListener }>} */
  const listeners = new Map();
  // Handler ids per node, so releasing a node only visits its own listeners.
  /** @type {WeakMap<Node, number[]>} */
  const nodeListeners = new WeakMap();
  /** @type {Map<number, { root: Node, paths: number[][] }>} */
  const templates = new Map();
  const delegatedTypes = new Set();
  const mounted = new Set();
  /** @type {Map<number, { target: EventTarget, event: string, fn: EventListener }>} */
  const globals = new Map();
  /** @type {ResizeObserver | null} */
  let resizeObserver = null;
  /** @type {Map<number, Element>} */
  const resized = new Map();
  // The same observations by element, so a callback and a removal touch only that element's handlers, not all of them.
  /** @type {Map<Element, Set<number>>} */
  const resizedByNode = new Map();
  // The event whose handler is running: a document/window listener added meanwhile must not see that same event.
  let dispatching = null;
  // True until the first mount when the page has server-rendered or prerendered HTML: their hydrate.js is loaded.
  let hydrating = typeof globalThis.__nwuiHydrate === "function";

  /** @type {((handlerId: number, payload: Uint8Array) => void) | null} */
  let dispatch = null;
  let rendered = false;
  /** @type {number | undefined} */
  let devId;
  let devCaptured = "";

  // The batch is a view of Wasm memory that is only valid while applyBatch runs. Events the DOM fires
  // synchronously while a batch is applied (focus, blur on removal, ...) are queued and delivered after
  // the batch has been read, so managed code never runs (and never grows memory) mid-batch.
  let applying = false;
  const pending = [];

  // globalThis.__nwuiEvent is the event whose handler is running, for events.mjs (DomEvent.PreventDefault() and the
  // members that read the event). Unlike `dispatching` it is never inherited: a queued event, a resize and a folder
  // drop sent after its walk have no live event, so they can't cancel or read the event that happens to be running
  // around them. It is a global rather than per host so every host and every copy of this module agree on it.
  function send(handlerId, payload, e) {
    if (applying) { pending.push(handlerId, payload); return; }
    const previous = dispatching, live = globalThis.__nwuiEvent;
    dispatching = e ?? previous;
    globalThis.__nwuiEvent = e;
    try {
      dispatch?.(handlerId, payload);
    } finally {
      dispatching = previous;
      globalThis.__nwuiEvent = live;
    }
  }

  // Sends an event from a listener on the element itself or on document/window (the listeners a drop reaches: drop
  // isn't delegated). A drop that holds a folder is sent once file support has read the folder's files.
  function sendEvent(handlerId, e, scope, within, flags) {
    const walk = e.type === "drop" ? fileSupport()?.walk(e, scope) : null;
    if (walk) walk.then(() => send(handlerId, payloadFor(e, idKey, scope, within, flags), null));
    else send(handlerId, payloadFor(e, idKey, scope, within, flags), e);
  }

  function sendRow(first, slot, payload, e) {
    const out = new Uint8Array(5 + payload.length);
    out[0] = first; out[1] = first >> 8; out[2] = first >> 16; out[3] = first >> 24;
    out[4] = slot;
    out.set(payload, 5);
    send(0, out, e);
  }

  function onDelegated(e) {
    settleEvent(e);
    const type = e.type;
    let payload = null;
    // relatedTarget containment depends on the listener's node, so such payloads are built per level.
    const perNode = !!e.relatedTarget;
    for (let n = e.target; n; n = n.parentNode) {
      const list = n[key]?.[type];
      if (list) {
        if (perNode) payload = null;
        for (const [handlerId, flags, keys] of list.slice()) {
          applyFlags(e, flags, keys);
          // A listener that asks for the scroll position gets a payload of its own; the others share one.
          if (flags & FLAG_SCROLL_POSITION) send(handlerId, payloadFor(e, idKey, n, null, flags), e);
          else send(handlerId, payload ??= payloadFor(e, idKey, n, null, 0), e);
        }
        if (e.cancelBubble) return;
      }
      // Template listeners: the row is the clone this hole belongs to, named by its first node id.
      const rows = n[rowKey]?.[type];
      if (rows) {
        if (perNode) payload = null;
        for (let i = 0; i < rows.length; i++) {
          const [slot, flags, hole, keys] = rows[i];
          applyFlags(e, flags, keys);
          if (flags & FLAG_SCROLL_POSITION) sendRow(n[idKey] - hole, slot, payloadFor(e, idKey, n, null, flags), e);
          else sendRow(n[idKey] - hole, slot, payload ??= payloadFor(e, idKey, n, null, 0), e);
        }
        if (e.cancelBubble) return;
      }
      if (n === root) return;
    }
  }

  function addDelegated(n, event, handlerId, flags, keys) {
    if (!delegatedTypes.has(event)) {
      delegatedTypes.add(event);
      root.addEventListener(event, onDelegated);
    }
    const map = n[key] ??= {};
    (map[event] ??= []).push([handlerId, flags, keys]);
  }

  function removeDelegated(n, handlerId) {
    const map = n?.[key];
    if (!map) return false;
    for (const event in map) {
      const list = map[event];
      const i = list.findIndex(h => h[0] === handlerId);
      if (i >= 0) { list.splice(i, 1); return true; }
    }
    return false;
  }

  // Parses the HTML once. Holes (see NetWasm.UI.Template): the root, elements with a `$` attribute,
  // <!--$--> (becomes an empty text node) and <!--@--> (an insertion point), in document order.
  // The HTML is the compile-time template text from the .nwui generator, never user data.
  // SVG content (Template.Svg) is parsed inside an <svg> element, so the parser puts it in the SVG namespace (and a
  // <foreignObject> back in HTML); the wrapper is then dropped.
  function defineTemplate(id, html, svg) {
    const t = doc.createElement("template");
    t.innerHTML = trustedTemplateHtml(svg ? `<svg>${html}</svg>` : html);
    const content = t.content;
    if (svg) {
      // An HTML element such as <div> ends the parser's SVG content, so it lands outside the wrapper.
      if (content.childNodes.length !== 1) throw new Error("NetWasm.UI: inside <svg>, a block's root must be an SVG element; put HTML in a <foreignObject>");
      content.replaceChildren(...content.firstChild.childNodes);
    }

    // JSX-like whitespace: text that is only whitespace and spans lines is layout, not content.
    const blank = [];
    const texts = doc.createTreeWalker(content, NodeFilter.SHOW_TEXT);
    while (texts.nextNode()) {
      const d = texts.currentNode.data;
      if (d.includes("\n") && d.trim() === "") blank.push(texts.currentNode);
    }
    for (const n of blank) n.remove();

    const first = content.firstChild;
    if (!first || first.nodeType !== 1 || first.nextSibling) throw new Error("NetWasm.UI: a template needs exactly one root element");
    first.removeAttribute("$");

    const holes = [];
    const walker = doc.createTreeWalker(first, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_COMMENT);
    let custom = first.localName.includes("-") || first.hasAttribute("is");
    while (walker.nextNode()) {
      const n = walker.currentNode;
      if (n.nodeType === 1) {
        custom ||= n.localName.includes("-") || n.hasAttribute("is");
        if (n.hasAttribute("$")) { n.removeAttribute("$"); holes.push(n); }
      } else if (n.data === "$" || n.data === "@") {
        holes.push(n);
      }
    }

    for (let i = 0; i < holes.length; i++) {
      const n = holes[i];
      if (n.nodeType !== 8) continue;
      if (n.data === "$") { const text = doc.createTextNode(""); n.replaceWith(text); holes[i] = text; }
      else n.data = "";
    }

    const paths = holes.map(n => {
      const path = [];
      for (; n !== first; n = n.parentNode) {
        let i = 0;
        for (let s = n.previousSibling; s; s = s.previousSibling) i++;
        path.unshift(i);
      }
      return path;
    });

    // Clones are made from the parsed template itself: a clone then stays in the template's inert document
    // until it is inserted, which costs the browser less than cloning a node of this document. A template with
    // custom elements is imported first, so that its clones are created upgraded and a property set on them
    // before they are inserted reaches the element's own setter.
    // `shape` is one node shaped like the root of every clone once it has its id (see `reader` below for why the
    // shape has to stay alive). It is cloned from the inert template, so it never runs a custom element's code.
    const shape = first.cloneNode(false);
    shape[idKey] = 0;
    templates.set(id, { root: custom ? doc.importNode(first, true) : first, paths, rows: null, shape });
  }

  // A clone's text holes are found when something first writes to them. Until then a hole's entry in `nodes`
  // is the clone's first id (a number), and `cloneOf` has the clone's template. A list of thousands of rows
  // then walks only to the text it sets, and tags no element it never needs by id. Asking for any other hole
  // (an element or an insertion point) finds all holes of the clone at once: what is done with those can
  // change the clone's structure, and a hole's path is only valid while the structure is the template's.
  const cloneOf = [];

  function cloneTemplate(id, firstId) {
    const t = templates.get(id);
    const clone = t.root.cloneNode(true);
    nodes[firstId] = clone;
    clone[idKey] = firstId;
    const count = t.paths.length;
    if (count > 0 || t.rows) cloneOf[firstId] = t;
    for (let h = 1; h <= count; h++) nodes[firstId + h] = firstId;
  }

  function node(id) {
    const n = nodes[id];
    return typeof n === "number" ? resolveHole(id, n) : n;
  }

  function walk(clone, path) {
    let n = clone;
    for (let k = 0; k < path.length; k++) {
      n = n.firstChild;
      for (let j = path[k]; j > 0; j--) n = n.nextSibling;
    }
    return n;
  }

  function resolveHole(id, firstId) {
    const n = walk(nodes[firstId], cloneOf[firstId].paths[id - firstId - 1]);
    if (n.nodeType !== 3) {
      settleClone(firstId);
      return nodes[id];
    }
    nodes[id] = n;
    return n;
  }

  // Finds every hole of a clone that is still unresolved and gives its elements their ids and the listeners
  // of their template.
  function settleClone(firstId) {
    const t = cloneOf[firstId];
    cloneOf[firstId] = undefined;
    const clone = nodes[firstId];
    const paths = t.paths;
    for (let h = 0; h < paths.length; h++) {
      const id = firstId + 1 + h;
      if (typeof nodes[id] !== "number") continue;
      const n = walk(clone, paths[h]);
      nodes[id] = n;
      if (n.nodeType === 1) n[idKey] = id;
    }
    const rows = t.rows;
    if (rows) {
      for (let h = 0; h < rows.length; h++) {
        if (rows[h]) nodes[firstId + h][rowKey] = rows[h];
      }
    }
  }

  // Before an event is dispatched or a node is asked for its id: every clone around the node is settled, so
  // its elements carry their ids and the listeners of their template.
  function settle(n) {
    for (; n; n = n.parentNode) {
      const id = n[idKey];
      if (id !== undefined && cloneOf[id] && nodes[id] === n) settleClone(id);
      if (n === root) return;
    }
  }

  function settleEvent(e) {
    settle(e.target);
    if (e.relatedTarget) settle(e.relatedTarget);
  }

  function addGlobal(target, event, handlerId, flags, keys, within) {
    const addedAt = performance.now();
    const skip = dispatching;
    const fn = (e) => {
      if (e === skip || e.timeStamp < addedAt) return;
      applyFlags(e, flags, keys);
      settleEvent(e);
      sendEvent(handlerId, e, null, g.within, flags);
    };
    target.addEventListener(event, fn, listenOptions(flags));
    // `within` is read per event: hydration moves it to the server-rendered node.
    const g = { target, event, fn, capture: !!(flags & FLAG_CAPTURE), within };
    globals.set(handlerId, g);
  }

  function observeResize(n, handlerId) {
    resizeObserver ??= new ResizeObserver(entries => {
      for (const entry of entries) {
        const ids = resizedByNode.get(entry.target);
        if (!ids) continue;
        // With resize.mjs loaded, the rect travels with the event, so the handler doesn't call back for it.
        const payload = resizeSupport()?.(entry.target) ?? EMPTY;
        for (const handlerId of ids) send(handlerId, payload);
      }
    });
    resized.set(handlerId, n);
    const ids = resizedByNode.get(n);
    if (ids) ids.add(handlerId);
    else {
      resizedByNode.set(n, new Set([handlerId]));
      resizeObserver.observe(n);
    }
  }

  function removeGlobal(handlerId) {
    const g = globals.get(handlerId);
    if (g) {
      g.target.removeEventListener(g.event, g.fn, g.capture);
      globals.delete(handlerId);
      return;
    }
    const n = resized.get(handlerId);
    if (n) {
      resized.delete(handlerId);
      // Always there: both maps change together, here and in hydrate.js.
      const ids = resizedByNode.get(n);
      ids.delete(handlerId);
      if (!ids.size) {
        resizedByNode.delete(n);
        resizeObserver.unobserve(n);
      }
    }
  }

  // Element.Call: a DOM method with string arguments. A failing call (showModal on an open dialog...) is reported
  // without aborting the rest of the batch.
  function callMethod(n, method, args) {
    if (!n) return;
    try {
      if (method === "scrollIntoView" && args.length === 1) n.scrollIntoView({ block: args[0] });
      else if (typeof n[method] === "function") n[method](...args);
      else console.error(`NetWasm.UI: '${method}' is not a method of <${n.nodeName?.toLowerCase()}>`);
    } catch (err) {
      console.error(`NetWasm.UI: ${method}() failed`, err);
    }
  }

  function releaseListeners(node) {
    const ids = nodeListeners.get(node);
    if (!ids) return;
    nodeListeners.delete(node);
    for (const id of ids) {
      const l = listeners.get(id);
      if (l && l.node === node) {
        node.removeEventListener(l.event, l.fn, l.capture);
        listeners.delete(id);
      }
    }
  }

  function release(id) {
    const n = nodes[id];
    if (cloneOf[id]) cloneOf[id] = undefined;
    // A hole nothing asked for is still the number of its clone.
    if (n && typeof n === "object") {
      releaseListeners(n);
      if (n[key]) n[key] = undefined;
      if (n[rowKey]) n[rowKey] = undefined;
      if (n[idKey] === id) n[idKey] = undefined;
    }
    nodes[id] = undefined;
  }

  function mountTarget(selector) {
    if (selector === "") return root.nodeType === 9 ? root.body : root;
    if (root.nodeType === 1 && root.matches(selector)) return root;
    return root.querySelector(selector);
  }

  // The browser compiles the loop below and what it calls for the shapes of the objects they see. A shape that
  // only short-lived objects have is freed by the browser's next full collection, and the code compiled for it is
  // thrown away with it: a reader created per batch, or the clones of a template after a list was cleared. The
  // next batch then runs in the browser's slowest tiers while it compiles the loop again (about a millisecond for
  // 1,000 rows). So one reader reads every batch, and each template keeps one node shaped like its clones' root.
  const reader = new Reader(EMPTY);

  // binding.mjs (bound selects), or undefined; looked up for each batch.
  let binding;

  // Where removing many rows costs least differs by engine, in opposite ways. WebKit renumbers every list item after a
  // removed <li>, whatever removes it (removeChild, a Range, textContent), so a long <li> list emptied from the front is
  // quadratic there: 40 s for 10,000 rows, against 40 ms from the back. Firefox pays instead for every block before a
  // removed one (10,000 <div> rows: 9 ms from the front, over 400 ms from the back). Engine behaviour cannot be detected
  // without timing it, so WebKit is recognised by its navigator.vendor, which every WebKit browser reports (iOS ones
  // included): there the nodes of a run, and of the single removals that follow it or each other (a keyed list's leaving
  // rows, from first to last), are held and go last first, which leaves the same page. Elsewhere each goes as it comes, front to back.
  const removeFromEnd = globalThis.navigator?.vendor === "Apple Computer, Inc.";
  let held = [];
  const remove = (n) => { removeFromEnd ? held.push(n) : n.parentNode?.removeChild(n); };

  function apply(bytes) {
    // A batch applied while another one is (it cannot happen today) gets a reader of its own.
    const r = reader.bytes === EMPTY ? reader.reset(bytes) : new Reader(bytes);
    binding = bindingSupport();
    try {
      read(r);
    } finally {
      // Holds no view of the module's memory between batches.
      if (r === reader) reader.reset(EMPTY);
      // A batch that threw keeps none of its removals for the next one.
      held = [];
      binding?.flush();
    }
  }

  function read(r) {
    while (!r.done) {
      const op = r.u8();
      if (held.length !== 0 && op !== OP_Remove) removeHeld();
      switch (op) {
        case OP_CreateElement:
        case OP_CreateSvgElement: {
          const id = r.i32();
          const tag = r.str();
          const n = op === OP_CreateElement ? doc.createElement(tag) : doc.createElementNS(SVG_NS, tag);
          n[idKey] = id;
          nodes[id] = n;
          break;
        }
        case OP_CreateText: {
          const id = r.i32();
          nodes[id] = doc.createTextNode(r.str());
          break;
        }
        case OP_CreateAnchor: {
          nodes[r.i32()] = doc.createComment("");
          break;
        }
        case OP_SetText: {
          const n = node(r.i32());
          n.data = r.str();
          binding?.touch(n);
          break;
        }
        case OP_SetTextInt: {
          const n = node(r.i32());
          n.data = "" + r.i32();
          break;
        }
        case OP_SetAttribute: {
          const n = node(r.i32());
          const name = r.str();
          n.setAttribute(name, r.str());
          if (name === "value") binding?.touch(n);
          break;
        }
        case OP_RemoveAttribute: {
          const n = node(r.i32());
          n.removeAttribute(r.str());
          break;
        }
        case OP_SetProperty: {
          const n = node(r.i32());
          const name = r.str();
          const value = r.str();
          n[name] = value;
          if (hydrating) (n[propKey] ??= {})[name] = value;
          if (name === "value") binding?.value(n, value);
          break;
        }
        case OP_SetBoolProperty: {
          const n = node(r.i32());
          const name = r.str();
          const value = r.u8() !== 0;
          n[name] = value;
          if (hydrating) (n[propKey] ??= {})[name] = value;
          break;
        }
        case OP_AppendChild: {
          const parent = node(r.i32());
          const child = node(r.i32());
          // A comment parent is an insertion point (template <!--@--> hole): the child goes before it.
          if (parent.nodeType === 8) parent.parentNode.insertBefore(child, parent);
          else parent.appendChild(child);
          binding?.touch(child);
          break;
        }
        case OP_InsertBefore: {
          const ref = node(r.i32());
          const child = node(r.i32());
          placeBefore(ref.parentNode, child, ref);
          binding?.touch(child);
          break;
        }
        case OP_Remove: {
          const n = node(r.i32());
          remove(n);
          mounted.delete(n);
          break;
        }
        case OP_RemoveAnimated: {
          const n = node(r.i32());
          mounted.delete(n);
          removeAnimated(n);
          break;
        }
        case OP_RemoveRange: {
          removeRange(node(r.i32()), node(r.i32()));
          break;
        }
        case OP_Release: {
          release(r.i32());
          break;
        }
        case OP_ReleaseBlock: {
          const first = r.i32();
          const end = first + r.i32();
          for (let id = first; id < end; id++) release(id);
          break;
        }
        case OP_AddListener: {
          const n = node(r.i32());
          const event = r.str();
          const handlerId = r.i32();
          const flags = r.u8();
          const keys = keyList(r, flags);
          if (DELEGATED.has(event) && !(flags & (FLAG_CAPTURE | FLAG_PASSIVE))) {
            addDelegated(n, event, handlerId, flags, keys);
            break;
          }
          const fn = (e) => {
            applyFlags(e, flags, keys);
            settleEvent(e);
            // currentTarget, not n: hydration may move the listener to the server-rendered node.
            sendEvent(handlerId, e, e.currentTarget, null, flags);
          };
          const options = listenOptions(flags);
          n.addEventListener(event, fn, options);
          listeners.set(handlerId, { node: n, event, fn, capture: !!(flags & FLAG_CAPTURE), options });
          const ids = nodeListeners.get(n);
          if (ids) ids.push(handlerId);
          else nodeListeners.set(n, [handlerId]);
          break;
        }
        case OP_RemoveListener: {
          const n = node(r.i32());
          const handlerId = r.i32();
          if (removeDelegated(n, handlerId)) break;
          const l = listeners.get(handlerId);
          if (l) {
            l.node.removeEventListener(l.event, l.fn, l.capture);
            listeners.delete(handlerId);
          }
          break;
        }
        case OP_Mount: {
          const n = node(r.i32());
          const selector = r.str();
          const target = mountTarget(selector);
          if (!target) throw new Error(`NetWasm.UI: mount target '${selector}' not found`);
          // Server-rendered (NwUi.Server) and publish-time prerendered (NetWasmUIPrerender) HTML is adopted by their
          // hydrate.js: no blank frame, and the page keeps its DOM. Without it, the content is replaced.
          if (target.nodeType === 1
            && (target.hasAttribute("data-nwui-hydrate") || target.hasAttribute("data-nwui-prerender"))) {
            const hydrate = hydrating && globalThis.__nwuiHydrate;
            hydrating = false;
            if (hydrate) {
              mounted.add(hydrate(n, target,
                { nodes, key, idKey, rowKey, propKey, listeners, nodeListeners, globals, resized, resizedByNode, resizeObserver }));
              break;
            }
            target.removeAttribute("data-nwui-hydrate");
            target.removeAttribute("data-nwui-prerender");
            target.replaceChildren(n);
          } else {
            target.appendChild(n);
          }
          mounted.add(n);
          break;
        }
        case OP_Focus: {
          node(r.i32())?.focus?.();
          break;
        }
        case OP_SetSelectedValues: {
          // Only the binders send it, and they bring binding.mjs.
          binding.select(node(r.i32()), r);
          break;
        }
        case OP_FocusEdge: {
          const n = node(r.i32());
          focusEdge(n, r.u8() === 1);
          break;
        }
        case OP_Call: {
          const n = node(r.i32());
          const method = r.str();
          const count = r.u8();
          const args = [];
          for (let i = 0; i < count; i++) args.push(r.str());
          callMethod(n, method, args);
          break;
        }
        case OP_ScrollTo: {
          // id 0 is the window. scrollto.mjs applies it; .NET loads that module before it sends this op, and a page
          // without it skips the op's mode and two doubles.
          const id = r.i32();
          const apply = scrollToSupport();
          if (apply) apply(id === 0 ? doc.defaultView : node(id), r);
          else r.pos += 17;
          break;
        }
        case OP_AddGlobalListener: {
          const which = r.u8();
          const event = r.str();
          const handlerId = r.i32();
          const flags = r.u8();
          const keys = keyList(r, flags);
          const withinId = r.i32();
          addGlobal(which === 1 ? doc.defaultView : doc, event, handlerId, flags, keys, withinId ? node(withinId) ?? null : null);
          break;
        }
        case OP_RemoveGlobalListener: {
          removeGlobal(r.i32());
          break;
        }
        case OP_ObserveResize: {
          const n = node(r.i32());
          const handlerId = r.i32();
          if (n && typeof ResizeObserver === "function") observeResize(n, handlerId);
          break;
        }
        case OP_Portal: {
          const n = node(r.i32());
          const selector = r.str();
          const target = mountTarget(selector);
          if (!target) throw new Error(`NetWasm.UI: portal target '${selector}' not found`);
          target.appendChild(n);
          mounted.add(n);
          break;
        }
        case OP_DefineTemplate:
        case OP_DefineSvgTemplate: {
          const id = r.i32();
          defineTemplate(id, r.str(), op === OP_DefineSvgTemplate);
          break;
        }
        case OP_CloneTemplate: {
          const id = r.i32();
          cloneTemplate(id, r.i32());
          break;
        }
        case OP_TemplateListener: {
          const t = templates.get(r.i32());
          const hole = r.i32();
          const event = r.str();
          const slot = r.u8();
          const flags = r.u8();
          const keys = keyList(r, flags);
          if (!DELEGATED.has(event)) throw new Error(`NetWasm.UI: a template cannot listen for '${event}'`);
          if (!delegatedTypes.has(event)) {
            delegatedTypes.add(event);
            root.addEventListener(event, onDelegated);
          }
          (((t.rows ??= [])[hole] ??= {})[event] ??= []).push([slot, flags, hole, keys]);
          break;
        }
        default:
          throw new Error(`NetWasm.UI: unknown opcode ${op} at ${r.pos - 1}`);
      }
    }
    if (held.length !== 0) removeHeld();
  }

  // Removes first and its next siblings up to, not including, end. When end is not a later sibling of first (other code
  // detached first, or moved end before it or into another parent), nothing is removed: what lies between is not the
  // list's.
  function removeRange(first, end) {
    const parent = first.parentNode;
    if (!parent || end.parentNode !== parent) return;
    if (!first.previousSibling && !end.nextSibling && !(removeFromEnd && first.localName === "li")) {
      // The run is everything but the end marker (a list that is its parent's only content). Not for <li> in WebKit,
      // which renumbers them one by one this way too.
      parent.textContent = "";
      parent.appendChild(end);
      return;
    }
    // The nodes are fixed before the first one goes: removing one can run page code (a custom element's
    // disconnectedCallback) that removes, moves or adds siblings, and only the run may leave.
    const run = [];
    for (let n = first; n !== end; n = n.nextSibling) {
      if (n === null) return;
      run.push(n);
    }
    run.forEach(remove);
  }

  // The held nodes go last first, so none has another leaving row after it. The list is taken first: a batch applied by
  // page code that a removal runs then holds and does its own, and this one goes on.
  function removeHeld() {
    const nodes = held.reverse();
    held = [];
    for (const n of nodes) n.parentNode?.removeChild(n);
  }

  return Object.freeze({
    applyBatch(bytes) {
      const outer = !applying;
      applying = true;
      try {
        apply(bytes);
      } finally {
        if (outer) applying = false;
      }
      if (outer) {
        // Through send, with no event: the queued event's own dispatch is over, so it has no live event (above).
        while (pending.length > 0) {
          const handlerId = pending.shift();
          const payload = pending.shift();
          send(handlerId, payload);
        }
        if (!rendered) {
          rendered = true;
          globalThis.__nwuiDev?.onRendered?.();
        }
      }
    },

    subscribe(fn) {
      dispatch = fn;
      return { dispose() { if (dispatch === fn) dispatch = null; } };
    },

    currentPath: () => hist.currentPath(),
    navigate: (path, replace) => hist.navigate(path, replace),
    onPopState(fn) {
      const s = hist.onPopState(fn);
      if (!s?.dispose) return s; // the runtime reports it
      // The runtime disposes it in app.close(), and dispose() below does too. A custom history must see one call: a
      // second one could remove another app's handler.
      const sub = { dispose() { if (popStates.delete(sub)) s.dispose(); } };
      popStates.add(sub);
      return sub;
    },
    // Route titles. A custom history may take them over with setTitle(title); otherwise they go to the document.
    // null: no shown route has a title, so the document's own (saved on the first call) comes back.
    setTitle: title => hist.setTitle ? hist.setTitle(title) : (originalTitle ??= doc.querySelector('meta[name="nwui-title"]')?.content ?? doc.title, doc.title = title ?? originalTitle),
    scrollToTop: () => doc.defaultView?.scrollTo(0, 0),
    // -1: a refused back step replaces the URL instead.
    historyPosition: () => hist.position?.() ?? -1,
    historyGo: d => hist.go?.(d),
    setUnloadWarning: on => doc.defaultView?.[on ? "addEventListener" : "removeEventListener"]("beforeunload", warnOnUnload),
    basePath: () => options.basePath ?? documentBasePath(doc),
    // NetWasmAppBuilder.BaseUri. Pages that pass this host to open() as "nwui.dom" call it directly.
    baseUri: () => new URL(("/" + (options.basePath ?? documentBasePath(doc)) + "/").replace(/\/+/g, "/"), doc.baseURI).href,

    // Dev-server state across reloads; `globalThis.__nwuiDev` only exists when the reload client runs.
    // Hosts are numbered in start order, so several apps on one page keep their own state.
    devState() {
      const dev = globalThis.__nwuiDev;
      if (!dev) return "";
      devId ??= dev.nextId++;
      return "1" + (dev.restored?.signals?.[devId] ?? "");
    },
    devConnect(fn) {
      const dev = globalThis.__nwuiDev;
      if (!dev || devId === undefined) return { dispose() {} };
      const save = () => {
        devCaptured = "";
        fn(0);
        return devCaptured;
      };
      dev.savers[devId] = save;
      return { dispose() { if (dev.savers[devId] === save) delete dev.savers[devId]; } };
    },
    devPut(state) { devCaptured = state; },

    // Synchronous reads (NetWasm.UI.Dom.IDomQueries) and element handles (BrowserDom.GetHandle).
    // double[] results must be Float64Arrays: NetWasm rejects plain arrays.
    nodeById: id => node(id) ?? null,
    getRect(id) {
      const n = node(id);
      if (!n || typeof n.getBoundingClientRect !== "function") return new Float64Array(4);
      const b = n.getBoundingClientRect();
      return Float64Array.of(b.x, b.y, b.width, b.height);
    },
    activeElementId() {
      let a = doc.activeElement;
      while (a?.shadowRoot?.activeElement) a = a.shadowRoot.activeElement;
      settle(a);
      return (a?.[idKey]) | 0;
    },
    contains(parentId, childId) {
      const p = node(parentId), c = node(childId);
      return !!(p && c && p.contains(c));
    },
    // Element.GetText, for typeahead: the text a person reads, white space runs made one space and trimmed, as in
    // FakeDomHost.GetText.
    getText(id) { const n = node(id); return n ? textOf(n).replace(/\s+/g, " ").trim() : ""; },
    // Slot fallback content: does anything render between two sibling anchors? Comments (empty @if, @foreach and
    // components leave only their anchors) and whitespace text don't count; elements and other text do. An element
    // leaving through animate-exit doesn't count either: removeAnimated marks it inert and data-state="closed" in
    // the same batch, and it stays in place only until its animation ends. `inert` is read as a property and as an
    // attribute: on an SVG element removeAnimated's `n.inert = true` is a plain property, and an `inert` attribute
    // there has no property. Only the anchors' own siblings are looked at (a leaving element inside one that stays
    // doesn't matter). Anchors that aren't siblings (never the case for a live region) answer "content", so no
    // fallback is added. FakeDomHost.HasContent has the same rules.
    hasContent(startId, endId) {
      const s = node(startId), e = node(endId), p = s?.parentNode;
      if (!p || p !== e?.parentNode) return true;
      for (let n = s.nextSibling; n && n !== e; n = n.nextSibling) {
        if (n.nodeType === 3 ? n.data.trim() : n.nodeType === 1 && !((n.inert || n.hasAttribute("inert")) && n.getAttribute("data-state") === "closed")) return true;
      }
      return false;
    },
    // Keyboard order (Html.DocumentOrder sorts with it): -1 when node a comes first, 1 when b does, 0 for the same
    // node, a missing one, or nodes under different roots (DISCONNECTED). FakeDomHost does the same.
    comparePosition(a, b) {
      const x = node(a), y = node(b), p = x && y && x !== y ? x.compareDocumentPosition(y) : 1;
      return p & 1 ? 0 : p & 4 ? -1 : 1;
    },
    viewport() {
      const w = doc.defaultView;
      return Float64Array.of(0, 0, w?.innerWidth ?? 0, w?.innerHeight ?? 0);
    },

    /** Removes everything this host mounted and all its listeners. Call after the Wasm instance is closed. */
    dispose() {
      const dev = globalThis.__nwuiDev;
      if (dev && devId !== undefined) delete dev.savers[devId];
      for (const type of delegatedTypes) root.removeEventListener(type, onDelegated);
      delegatedTypes.clear();
      for (const l of listeners.values()) l.node.removeEventListener(l.event, l.fn, l.capture);
      listeners.clear();
      for (const g of globals.values()) g.target.removeEventListener(g.event, g.fn, g.capture);
      globals.clear();
      doc.defaultView?.removeEventListener("beforeunload", warnOnUnload);
      resizeObserver?.disconnect();
      resizeObserver = null;
      resized.clear();
      resizedByNode.clear();
      for (const n of mounted) n.parentNode?.removeChild(n);
      mounted.clear();
      nodes.length = 0;
      templates.clear();
      pending.length = 0;
      dispatch = null;
      for (const s of popStates) s.dispose();
    },
  });
}

// ---- default host (bundled use) ----

let defaultHost = null;
// The publish-time prerenderer (build/prerender.mjs) runs the app in Node and supplies its own host here.
const host = () => defaultHost ??= (globalThis.__nwuiPrerenderHost ?? createDomHost());

export function applyBatch(bytes) { host().applyBatch(bytes); }
export function subscribe(fn) { return host().subscribe(fn); }
export function currentPath() { return host().currentPath(); }
export function navigate(path, replace) { host().navigate(path, replace); }
export function onPopState(fn) { return host().onPopState(fn); }
export function setTitle(title) { host().setTitle(title); }
export function scrollToTop() { host().scrollToTop(); }
export function historyPosition() { return host().historyPosition(); }
export function historyGo(delta) { host().historyGo(delta); }
export function setUnloadWarning(on) { host().setUnloadWarning(on); }
export function basePath() { return host().basePath(); }
// The absolute URL the app is served under, with a trailing slash (NetWasmAppBuilder.BaseUri). The prerender host has its own.
export function baseUri() { const h = host(); return h.baseUri?.() ?? new URL(("/" + h.basePath() + "/").replace(/\/+/g, "/"), globalThis.document.baseURI).href; }
export function devState() { return host().devState(); }
export function devConnect(fn) { return host().devConnect(fn); }
export function devPut(state) { host().devPut(state); }
export function nodeById(id) { return host().nodeById(id); }
export function getRect(id) { return host().getRect(id); }
export function activeElementId() { return host().activeElementId(); }
export function contains(parentId, childId) { return host().contains(parentId, childId); }
export function getText(id) { return host().getText(id); }
// A batch: (start, end) int32 pairs in, one byte per pair out (1 = content). One call per check round, not per region.
export function hasContent(anchors) {
  const h = host(), v = new DataView(anchors.buffer, anchors.byteOffset, anchors.byteLength);
  const out = new Uint8Array(anchors.byteLength >> 3);
  for (let i = 0; i < out.length; i++) out[i] = h.hasContent(v.getInt32(i * 8, true), v.getInt32(i * 8 + 4, true)) ? 1 : 0;
  return out;
}
export function comparePosition(a, b) { return host().comparePosition(a, b); }
export function viewport() { return host().viewport(); }

// The transfer state of a server-rendered page (hydrate.js), or "".
export function readState() { return globalThis.__nwuiHydrate?.state?.() ?? ""; }
