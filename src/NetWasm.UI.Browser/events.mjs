// Live event support for NetWasm.UI, the "nwui.events" module: DomEvent's members that read or cancel the event whose
// handler is running (NetWasm.UI.Dom.IEventHost).
//
// Only BrowserDomHost's IEventHost calls import from it, and only an app whose code calls one of those DomEvent
// members reaches them, so the build bundles this module into such apps only: an app that never calls them carries
// none of it. It reaches the event through dom.mjs's "nwui.dom" hook, which is the event `send` is dispatching while
// the synchronous call into .NET runs, and null for queued events and after the handler returned: those get nothing.

const live = () => globalThis[Symbol.for("nwui.dom")]?.liveEvent() ?? null;
const none = () => new Float64Array(0); // double[] results must be Float64Arrays: NetWasm rejects plain arrays

export function eventPreventDefault() {
  const e = live();
  if (!e || !e.cancelable) return false;
  // Never while an input method composes text (229: the keydown that starts it, in browsers without isComposing on
  // it), as for #189's key lists: cancelling Enter or Space there would stop the IME from committing.
  if (e.isComposing || e.keyCode === 229) return false;
  e.preventDefault();
  return e.defaultPrevented; // stays false on a passive listener
}

// kind: 0 dataTransfer, 1 clipboardData, 2 the physical key (eventText only) (NetWasm.UI.Dom.EventStrings).
export function eventStrings(kind) {
  const e = live();
  return Array.from((kind === 0 ? e?.dataTransfer : e?.clipboardData)?.types ?? []);
}

// maxLength >= 0 cuts the text here, so only that much crosses into .NET (a huge paste read for its start).
export function eventText(kind, maxLength) {
  const e = live();
  const text = kind === 2 ? (typeof e?.code === "string" ? e.code : "")
    : (kind === 0 ? e?.dataTransfer : e?.clipboardData)?.getData("text/plain") ?? "";
  return maxLength >= 0 && text.length > maxLength ? text.slice(0, maxLength) : text;
}

// kind: NetWasm.UI.Dom.EventNumbers. Read only when a handler asks: scroll sizes force a layout.
export function eventNumbers(kind) {
  const e = live();
  if (!e) return none();
  switch (kind) {
    case 0: {
      // A scroll on the document targets the document itself; its numbers live on scrollingElement.
      const t = e.target?.nodeType === 9 ? e.target.scrollingElement : e.target;
      return t && "scrollTop" in t
        ? Float64Array.of(t.scrollTop, t.scrollLeft, t.scrollWidth, t.scrollHeight, t.clientWidth, t.clientHeight)
        : none();
    }
    case 1: return "offsetX" in e ? Float64Array.of(e.offsetX, e.offsetY) : none();
    case 2: return "pageX" in e ? Float64Array.of(e.pageX, e.pageY) : none();
    case 3: return "deltaX" in e ? Float64Array.of(e.deltaX, e.deltaY, e.deltaMode) : none();
    case 4: case 5: {
      const list = kind === 4 ? e.touches : e.changedTouches;
      if (!list) return none();
      const out = new Float64Array(list.length * 5); // one pass, fixed stride: no per-touch arrays
      for (let i = 0; i < list.length; i++) {
        const p = list[i], j = i * 5;
        out[j] = p.identifier; out[j + 1] = p.clientX; out[j + 2] = p.clientY; out[j + 3] = p.pageX; out[j + 4] = p.pageY;
      }
      return out;
    }
    case 6: return Float64Array.of(e.isTrusted ? 1 : 0);
    default: return none();
  }
}
