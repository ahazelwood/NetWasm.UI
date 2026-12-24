// The selection of a text field for NetWasm.UI: the "nwui.selection" module (NetWasm.UI.Dom.ISelectionHost), behind
// Element.GetSelectionRange.
//
// Only that method reaches this module's import, so the build bundles it into apps that read a selection, and no other
// app carries it. It gets the element itself rather than its id: ids belong to one host, and a page's hosts share this
// module.

// Where the selection starts or ends; -1 for an element that has none: both are undefined on other elements, and null on
// an input whose type has none (number, email, date, checkbox…).
export function selectionEdge(element, end) {
  return (end ? element.selectionEnd : element.selectionStart) ?? -1;
}
