// Position, wheel, touch and key data of the event whose handler is running, for NetWasm.UI: the "nwui.eventdata"
// module (NetWasm.UI.Dom.IEventDataHost), behind DomEvent.TargetScroll, Offset, Page, WheelDelta, Touches,
// ChangedTouches, Code, IsTrusted and CapsLock.
//
// Apart from events.mjs because the build bundles a module whole: an app that only calls DomEvent.PreventDefault() or
// reads a paste carries none of this. Like events.mjs, it reads globalThis.__nwuiEvent, which dom.mjs sets while the
// synchronous call into .NET runs, so an event that was queued, or whose handler returned, gives nothing.

export function eventCode() {
  // .NET takes only a string. Autofill dispatches keydown events without a code, and a custom event may have a
  // `code` of its own that isn't one.
  const code = globalThis.__nwuiEvent?.code;
  return typeof code === "string" ? code : "";
}

// Not a plain array: .NET takes a double[] result as a Float64Array only.
const numbers = (...n) => Float64Array.from(n);

// kind: NetWasm.UI.Dom.EventNumbers.
export function eventNumbers(kind) {
  const e = globalThis.__nwuiEvent;
  if (e) {
    if (kind === 0) {
      // A page scroll targets the document, and a window listener's own events the window: the page's numbers are
      // on the scrolling element (as in scroll.mjs).
      const s = e.target?.nodeType === 1 ? e.target : document.scrollingElement ?? document.documentElement;
      return numbers(s.scrollLeft, s.scrollTop, s.scrollWidth, s.scrollHeight, s.clientWidth, s.clientHeight);
    }
    if (kind === 1 && "offsetX" in e) return numbers(e.offsetX, e.offsetY);
    if (kind === 2 && "pageX" in e) return numbers(e.pageX, e.pageY);
    if (kind === 3 && "deltaX" in e) return numbers(e.deltaX, e.deltaY, e.deltaMode);
    if (kind === 4 || kind === 5) {
      const list = (kind === 4 ? e.touches : e.changedTouches) ?? [];
      return numbers(...Array.from(list).flatMap(t => [t.identifier, t.clientX, t.clientY, t.pageX, t.pageY]));
    }
    if (kind === 6) return numbers(e.isTrusted ? 1 : 0);
    // Autofill dispatches keydown events that are plain events, without the method.
    if (kind === 7) return numbers(e.getModifierState?.("CapsLock") ? 1 : 0);
  }
  return numbers();
}
