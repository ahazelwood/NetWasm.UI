// The selection of a text field for NetWasm.UI: the "nwui.selection" module (NetWasm.UI.Dom.ISelectionHost), behind
// Element.GetSelectionRange.
//
// Only that method reaches this module's import, so the build bundles it into apps that read a selection, and no other
// app carries it. It gets the element itself rather than its id: ids belong to one host, and a page's hosts share this
// module.

// Start, end and direction in one number, as each call from .NET costs code there: the start from bit 32, the end from
// bit 1, and bit 0 set when the selection was made backward. -1 for an element that has none: selectionStart is
// undefined on other elements, and null on an input whose type has none (number, email, date, checkbox…).
export function readSelection(element) {
  const start = element.selectionStart;
  return start == null ? -1n
    : BigInt(start) << 32n | BigInt(element.selectionEnd) << 1n | BigInt(element.selectionDirection === "backward");
}
