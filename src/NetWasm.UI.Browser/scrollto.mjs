// Scrolling to a position given in numbers for NetWasm.UI, the "nwui.scrollto" module: Element.ScrollTo and ScrollBy,
// Html.ScrollWindowTo and ScrollWindowBy, applied in order with the other DOM updates of a batch.
//
// Only those four reach this module's import (through BrowserDomHost's IScrollToHost), and .NET sends their op only
// after that, so the build bundles it into apps that scroll in code, and no other app carries it. A page that loads it
// gets it plugged into dom.mjs at once, before any batch.

// Applies one op to `n` (an element, or the window): its relative flag and two doubles are read from the batch reader
// `r`, which this leaves after them. "instant": a CSS scroll-behavior: smooth would animate a correction that must
// land in this frame.
globalThis[Symbol.for("nwui.scrollto")] = (n, r) => {
  const relative = r.view.getUint8(r.pos) === 1;
  const options = { left: r.view.getFloat64(r.pos + 1, true), top: r.view.getFloat64(r.pos + 9, true), behavior: "instant" };
  r.pos += 17;
  if (relative) n?.scrollBy?.(options);
  else n?.scrollTo?.(options);
};

// What .NET imports, so the build bundles this module; the module does its work by being loaded.
export function useScrollTo() {}
