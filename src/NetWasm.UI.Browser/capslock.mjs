// Whether Caps Lock is on, for NetWasm.UI: the "nwui.capslock" module (NetWasm.UI.Dom.ICapsLockHost), behind
// DomEvent.CapsLock.
//
// Only that member reaches this module's import, so the build bundles it into apps that read it only, and a hint at a
// password field doesn't carry the wheel and touch reads of eventdata.mjs. Like events.mjs, it reads
// globalThis.__nwuiEvent, which dom.mjs sets while the synchronous call into .NET runs.

export function eventCapsLock() {
  // Autofill dispatches keydown events that are plain events, without the method.
  return !!globalThis.__nwuiEvent?.getModifierState?.("CapsLock");
}
