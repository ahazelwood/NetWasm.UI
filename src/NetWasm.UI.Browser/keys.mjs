// Whether an input method composes text while a key's handler runs, for NetWasm.UI: the "nwui.keys" module
// (NetWasm.UI.Dom.IKeyHost), behind @onkeydown:keys.
//
// Only a template's :keys list reaches this module's import, so the build bundles it into apps that have one, and no
// other app carries it. Like events.mjs, it reads globalThis.__nwuiEvent, which dom.mjs sets while the synchronous call
// into .NET runs.

export function eventComposes() {
  // 229: the keydown that starts a composition, and in Safari the Enter that ends it, have no isComposing.
  const e = globalThis.__nwuiEvent;
  return !!e && (e.isComposing === true || e.keyCode === 229);
}
