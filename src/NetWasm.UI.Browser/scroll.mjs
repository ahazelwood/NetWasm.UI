// The scroll position with events for NetWasm.UI, the "nwui.scroll" module: a listener added with
// ListenerFlags.ScrollPosition gets scrollTop, scrollLeft, scrollHeight, scrollWidth, clientHeight and clientWidth with
// each event (DomEvent.Scroll), instead of reading them back from .NET.
//
// Only DomEvent.Scroll reaches this module's import (through BrowserDomHost's IScrollHost), so the build bundles it into
// apps that read the scroll position, and no other app carries it. A page that loads it gets it plugged into dom.mjs at
// once, before any event.

// The six doubles that close the payload, in DomEvent's order: of the element the listener is on (`scope`), or of the
// page for a document or window listener.
globalThis[Symbol.for("nwui.scroll")] = scope => {
  const s = scope ?? document.scrollingElement ?? document.documentElement;
  return [{ f64: s.scrollTop }, { f64: s.scrollLeft }, { f64: s.scrollHeight },
    { f64: s.scrollWidth }, { f64: s.clientHeight }, { f64: s.clientWidth }];
};

// What .NET imports, so the build bundles this module; the module does its work by being loaded.
export function useScrollPosition() {}
