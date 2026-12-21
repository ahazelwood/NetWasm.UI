// Live event support for NetWasm.UI, the "nwui.events" module: DomEvent's members that read or cancel the event whose
// handler is running (NetWasm.UI.Dom.IEventHost).
//
// Only BrowserDomHost's IEventHost calls import from it, and only an app whose code calls one of those DomEvent
// members reaches them, so the build bundles this module into such apps only: an app that never calls them carries
// none of it. dom.mjs's only part is globalThis.__nwuiEvent, the event `send` is dispatching while the synchronous
// call into .NET runs. It is unset for an event queued while a batch was applied and after the handler returned, so
// those get nothing.

export function eventPreventDefault() {
  const e = globalThis.__nwuiEvent;
  if (!e?.cancelable) return false;
  // Never while an input method composes text (229: the keydown that starts it, in browsers without isComposing on
  // it), as for #189's key lists: cancelling Enter or Space there would stop the IME from committing.
  if (e.isComposing || e.keyCode === 229) return false;
  e.preventDefault();
  return e.defaultPrevented; // stays false on a passive listener
}

// kind: 0 dataTransfer, 1 clipboardData (NetWasm.UI.Dom.EventStrings).
const data = kind => (kind === 0 ? globalThis.__nwuiEvent?.dataTransfer : globalThis.__nwuiEvent?.clipboardData) ?? null;

export function eventStrings(kind) {
  return Array.from(data(kind)?.types ?? []);
}

// maxLength >= 0 cuts the text here, so only that much crosses into .NET (a huge paste read for its start).
export function eventText(kind, maxLength) {
  const text = data(kind)?.getData("text/plain") ?? "";
  return maxLength >= 0 && text.length > maxLength ? text.slice(0, maxLength) : text;
}
