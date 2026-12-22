// Focus and announcements after a navigation for NetWasm.UI, the "nwui.announce" module: after a client-side
// navigation, moves focus to the new page and reads its title through a live region, as a full page load would.
//
// Only the router's RouterOptions.Focus and Announce reach it (through BrowserDomHost's IAnnouncerHost), so the build
// bundles it into apps that turn them on, and no other app carries it.

// The region and the pending work of the last navigation, kept on the document so instances sharing a page share one
// region, and a navigation replaces what the one before it left pending.
const STATE = Symbol.for("nwui.announce");

// How long to wait for a target a lazy or loading page adds after the navigation, and the pause between clearing the
// region and writing the title, so a screen reader reads the same title twice in a row as a new message.
const WAIT_MS = 3000;
const CLEAR_MS = 100;

const HEADINGS = "h1, h2, h3, h4, h5, h6";

// Kept off-screen but readable: display:none or visibility:hidden would hide the region from screen readers too.
const HIDDEN =
  "position:absolute;width:1px;height:1px;margin:-1px;padding:0;border:0;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap";

function state(doc) {
  let s = doc[STATE];
  if (!s) s = doc[STATE] = { region: null, timer: 0, giveUp: 0, observer: null };
  return s;
}

function cancel(s) {
  clearTimeout(s.timer);
  clearTimeout(s.giveUp);
  s.observer?.disconnect();
  s.observer = null;
}

// The app's selector, then main, then the first heading in document order (querySelector's order), or null.
// `selector` is "" for none, or one already found invalid.
function find(doc, selector) {
  return (selector && doc.querySelector(selector)) || doc.querySelector("main") || doc.querySelector(HEADINGS);
}

function focus(el) {
  // An element that isn't focusable by itself (main, a heading) needs a tabindex; one the app set is kept.
  if (!el.hasAttribute("tabindex")) el.setAttribute("tabindex", "-1");
  // The router has scrolled already (to the top, or kept the position for a #fragment and for back and forward).
  el.focus({ preventScroll: true });
}

function moveFocus(doc, s, selector) {
  if (selector) {
    try {
      doc.querySelector(selector);
    } catch (e) {
      // An invalid selector is the app's mistake: say so, and go on with main and the headings rather than break the
      // navigation.
      console.error(`Router: FocusTarget "${selector}" is not a valid selector.`, e);
      selector = "";
    }
  }

  const el = find(doc, selector);
  if (el) {
    if (el !== doc.activeElement) focus(el);
    // The app's own target may come a moment after main (a lazy page, or one still loading its data): wait for it.
    if (!selector || doc.querySelector(selector)) return;
  }

  // A lazy page, or one still loading its data, adds its target later: focus it once it appears, unless focus has
  // moved since. Bounded by WAIT_MS and by the next navigation, which cancels it. Without the app's selector there is
  // nothing better than what was found to wait for.
  if (typeof MutationObserver !== "function" || (el && !selector)) return;
  const from = doc.activeElement;
  s.observer = new MutationObserver(() => {
    const found = selector ? doc.querySelector(selector) : find(doc, "");
    if (!found) return;
    s.observer.disconnect();
    s.observer = null;
    if (doc.activeElement === from) focus(found);
  });
  s.observer.observe(doc.body ?? doc.documentElement, { childList: true, subtree: true });
  s.giveUp = setTimeout(() => s.observer?.disconnect(), WAIT_MS);
}

function region(doc, s) {
  if (!s.region?.isConnected) {
    const r = doc.createElement("div");
    r.setAttribute("aria-live", "polite");
    r.setAttribute("aria-atomic", "true");
    r.setAttribute("data-nwui-announcer", "");
    r.setAttribute("style", HIDDEN);
    // Outside the app's root, so rendering and hydration never meet it.
    (doc.body ?? doc.documentElement).append(r);
    s.region = r;
  }
  return s.region;
}

export function announcePage(doFocus, selector, doAnnounce) {
  const doc = document;
  const s = state(doc);
  cancel(s);
  if (doFocus) moveFocus(doc, s, selector);
  if (!doAnnounce) return;

  // Cleared now and written after a pause: the same text written twice is not a change a screen reader reads.
  const r = region(doc, s);
  r.textContent = "";
  s.timer = setTimeout(() => {
    r.textContent = doc.title.trim() || doc.querySelector(HEADINGS)?.textContent.trim() || "";
  }, CLEAR_MS);
}
