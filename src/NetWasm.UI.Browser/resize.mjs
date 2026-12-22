// The element's rect with resize observations for NetWasm.UI, the "nwui.resize" module: Html.OnResize handlers get the
// new rect with each observation instead of reading it back from .NET.
//
// Only Html.OnResize reaches this module's import (through BrowserDomHost's IResizeHost), so the build bundles it into
// apps that observe sizes, and no other app carries it. Without it, an observation carries no rect and the handler
// reads one (Element.GetRect). A page that loads it gets it plugged into dom.mjs at once, before any observation.

// The payload of an observation: an event record (NetWasm.UI.DomEvent) with nothing but the six doubles a scroll
// position closes it with, so .NET dispatches it as any event. They hold the rect in the fields that mean the same:
// top, left, no scroll size, client height and width. Layout is already up to date inside a ResizeObserver callback, so
// reading the rect there is cheap.
globalThis[Symbol.for("nwui.resize")] = target => {
  const r = target.getBoundingClientRect();
  const payload = new Uint8Array(90);
  const view = new DataView(payload.buffer);
  payload[37] = 16; // inputFlags: a scroll position follows
  view.setFloat64(42, r.y, true);
  view.setFloat64(50, r.x, true);
  view.setFloat64(74, r.height, true);
  view.setFloat64(82, r.width, true);
  return payload;
};

// What .NET imports, so the build bundles this module; the module does its work by being loaded.
export function useResizeRects() {}
