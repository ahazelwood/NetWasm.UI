// The pointer of the event whose handler is running, for NetWasm.UI: the "nwui.pointer" module
// (NetWasm.UI.Dom.IPointerHost), behind DomEvent.PointerId.
//
// Only that member reaches this module's import, so the build bundles it into apps that read a pointer id, and no other
// app carries it. Like events.mjs, it reads globalThis.__nwuiEvent, which dom.mjs sets while the synchronous call into
// .NET runs, so an event that was queued, or whose handler returned, has no pointer.

export function eventPointerId() {
  // Not `?? 0`: 0 is a real pointer (Firefox's mouse), and -1 is what the specification reserves for "no pointer". A
  // custom event may have a `pointerId` of its own that isn't a number, which .NET wouldn't take.
  const id = globalThis.__nwuiEvent?.pointerId;
  return typeof id === "number" ? id | 0 : -1;
}
