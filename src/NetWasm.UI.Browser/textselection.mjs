// The page's text selection for NetWasm.UI: the "nwui.textselection" module (NetWasm.UI.Dom.ITextSelectionHost), behind
// Element.GetTextSelection and SetTextSelection, and Html.SelectedText. Text fields keep a selection of their own
// (selection.mjs).
//
// Only those members reach this module's imports, so the build bundles it into apps that use one of them, and no other
// app carries it. It gets the element itself rather than its id: ids belong to one host, and a page's hosts share this
// module.

// The part of the page's selection inside the element, as offsets into its textContent, in selection.mjs's format; -1
// when none of it is inside. Cut to the element, as a triple click on a paragraph ends at the start of the next one.
export function readTextSelection(element) {
  const s = getSelection();
  if (!s?.rangeCount || !s.getRangeAt(0).intersectsNode(element)) return -1n;
  const length = element.textContent.length;
  const range = document.createRange();
  // A Range's text is what lies between its ends. One whose end comes before its start becomes empty, so a point before
  // the element gives 0.
  const offset = (node, at) => {
    range.setStart(element, 0);
    range.setEnd(node, at);
    return Math.min(range.toString().length, length);
  };
  const anchor = offset(s.anchorNode, s.anchorOffset), focus = offset(s.focusNode, s.focusOffset);
  return BigInt(Math.min(anchor, focus)) << 32n | BigInt(Math.max(anchor, focus)) << 1n | BigInt(focus < anchor);
}

// Selects by the same offsets. As in a text field, offsets past the end mean the end, and an end before the start is a
// caret at the end.
export function selectText(element, start, end, backward) {
  start = Math.min(start, end);
  const texts = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
  let from, to, last = [element, 0], at = 0;
  for (let n; !to && (n = texts.nextNode()); at += n.length) {
    if (!from && start <= at + n.length) from = [n, start - at];
    if (end <= at + n.length) to = [n, end - at];
    last = [n, n.length];
  }
  from ??= last;
  to ??= last;
  getSelection()?.setBaseAndExtent(...(backward ? to : from), ...(backward ? from : to));
}

export function selectedText() {
  return getSelection()?.toString() ?? "";
}
