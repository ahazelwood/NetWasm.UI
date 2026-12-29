// What the event whose handler is running hit, for NetWasm.UI: the "nwui.target" module (NetWasm.UI.Dom.ITargetHost),
// behind DomEvent.TargetMatches and TargetAttribute.
//
// Only those members reach this module's imports, so the build bundles it into apps that ask only. Like events.mjs, it
// reads globalThis.__nwuiEvent, which dom.mjs sets while the synchronous call into .NET runs, so an event that was
// queued, or whose handler returned, has no target.

// The target's element: a text node (selectstart has one) stands for its parent, and the document and window have none.
const element = () => {
  const target = globalThis.__nwuiEvent?.target;
  return target?.closest ? target : target?.parentElement;
};

export function targetMatches(selector) {
  return !!element()?.closest(selector);
}

export function targetMatchesWithin(selector, within) {
  // The closest match is enough: when it isn't inside `within`, no match further out is.
  const match = element()?.closest(selector);
  return !!match && match !== within && within.contains(match);
}

export function targetAttribute(name, selector) {
  const from = selector === null ? element() : element()?.closest(selector);
  return from?.getAttribute(name) ?? null;
}
