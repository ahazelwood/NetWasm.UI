// What the browser forgets about an element taken out of the document, for NetWasm.UI's kept pages and tabs, the
// "nwui.keep" module: scroll positions, focus, and which dialogs and popovers were in the top layer.
//
// Only kept pages and content reach it (Route.KeepAlive and Html.KeepAlive, through BrowserDomHost's IKeepHost), so the
// build bundles it into apps that keep some, and no other app carries it.

const kept = new WeakMap();
const boxes = new WeakSet(); // elements that have scrolled, so only those are read when a page goes

// The last position of the page that was on screen. A navigation scrolls to the top before .NET swaps the page, and the
// event for that comes later, so this still holds the old page's position then.
let top = 0, left = 0;
const doc = globalThis.document;
const read = () => { top = globalThis.scrollY; left = globalThis.scrollX; };
doc?.addEventListener?.("scroll", e => {
  if (e.target === doc) read();
  else boxes.add(e.target);
}, { capture: true, passive: true });

// A browser without the selector (popovers are newer than dialogs) has none.
const all = (page, selector) => { try { return [...page.querySelectorAll(selector)]; } catch { return []; } };
const position = e => [e, e.scrollTop, e.scrollLeft];
const restore = ([e, y, x]) => e.scrollTo({ top: y, left: x, behavior: "instant" });

// step 0: the page is about to leave the document; 1: it's back; 2: the scroll position around it comes back too.
export function keep(page, step) {
  if (step) return show(page, step > 1);
  // Left again in the update that was bringing it back (a redirect): it hasn't been in the document since, so what was
  // noted when it left the first time still holds. There is nothing to read now.
  if (!page.isConnected) return;
  const around = [];
  for (let e = page.parentElement; e; e = e.parentElement) if (boxes.has(e)) around.push(position(e));
  const focus = doc.activeElement;
  // This runs before the update's changes reach the page, so one of these can be closed in the same update, or by an
  // effect that waited until the page is back. A dialog then loses its open attribute. A popover keeps no mark once it
  // is out of the document, so hidePopover() takes it off the list.
  const popovers = new Set(all(page, ":popover-open"));
  for (const p of popovers) p.hidePopover = () => {
    popovers.delete(p);
    delete p.hidePopover;
    p.hidePopover();
  };
  // An effect can also open a dialog again that was open as the page left. The browser refuses that for one that is
  // marked open but no longer modal.
  const dialogs = all(page, "dialog:modal");
  for (const d of dialogs) d.showModal = () => {
    if (!d.isConnected) d.open = true; // shown when the page is back
    else {
      delete d.showModal;
      d.open = false;
      d.showModal();
    }
  };
  kept.set(page, {
    top, left, around,
    inside: [page, ...page.querySelectorAll("*")].filter(e => boxes.has(e)).map(position),
    focus: page.contains(focus) ? focus : null,
    dialogs, popovers,
  });
  read(); // the next page starts from where the page is now
}

function show(page, whole) {
  const s = kept.get(page);
  if (!s || !page.isConnected) return;
  kept.delete(page);
  // Not one the app has closed since, or taken out of the page.
  for (const d of s.dialogs) {
    delete d.showModal;
    if (d.open && d.isConnected && !d.matches(":modal")) {
      // Still marked open, but no longer modal once it has left the document.
      d.open = false;
      d.showModal();
    }
  }
  for (const p of s.popovers) {
    delete p.hidePopover;
    if (p.isConnected) p.showPopover();
  }
  s.inside.forEach(restore);
  if (whole) {
    s.around.forEach(restore);
    globalThis.scrollTo({ top: s.top, left: s.left, behavior: "instant" });
    read();
  }
  // Only when nothing has it: not away from the link that was clicked, nor from where RouterOptions.Focus put it.
  if (!doc.activeElement || doc.activeElement === doc.body) s.focus?.focus({ preventScroll: true });
}
