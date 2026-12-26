// Which element holds a pointer, for NetWasm.UI: the "nwui.capture" module (NetWasm.UI.Dom.IPointerCaptureHost), behind
// Element.HasPointerCapture.
//
// Only that method reaches this module's import, so the build bundles it into apps that ask, and no other app carries it.
// It gets the element itself rather than its id: ids belong to one host, and a page's hosts share this module.

export function hasPointerCapture(element, pointerId) {
  return element.hasPointerCapture(pointerId);
}
