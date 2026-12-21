// The element's rect with resize observations for NetWasm.UI, the "nwui.resize" module: Html.OnResize handlers get the
// new rect with each observation instead of reading it back from .NET.
//
// Only Html.OnResize reaches this module's import (through BrowserDomHost's IResizeHost), so the build bundles it into
// apps that observe sizes, and no other app carries it. Without it, an observation carries no rect and the handler
// reads one (Element.GetRect). A page that loads it gets it plugged into dom.mjs at once, before any observation.

// The payload of an observation: x, y, width and height as little-endian doubles (NetWasm.UI.Dom.GlobalListener).
// Layout is already up to date inside a ResizeObserver callback, so reading the rect there is cheap.
globalThis[Symbol.for("nwui.resize")] = target => {
  const r = target.getBoundingClientRect();
  const payload = new Uint8Array(32);
  const view = new DataView(payload.buffer);
  view.setFloat64(0, r.x, true);
  view.setFloat64(8, r.y, true);
  view.setFloat64(16, r.width, true);
  view.setFloat64(24, r.height, true);
  return payload;
};

// What .NET imports, so the build bundles this module; the module does its work by being loaded.
export function useResizeRects() {}
