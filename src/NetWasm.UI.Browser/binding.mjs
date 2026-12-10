// Model binding support for NetWasm.UI, the "nwui.binding" module: an event's input data (IME composition, the
// selection of a <select multiple>, a contenteditable element's text) and the value or selection of a bound <select>,
// applied again when its options arrive.
//
// dom.mjs uses it when it is loaded. The build bundles it only into apps whose code can reach the model binders
// (BrowserDomHost's IBindingHost, through the import below), so an app that doesn't bind carries none of it, and its
// events and selects behave as they did before model binding.

const IN_COMPOSING = 1, IN_VALUES = 2;
const encoder = new TextEncoder();

// The value last set on a <select>, and the set of values selected in a <select multiple>. Set before the options
// exist, the browser drops them, so they are applied again at the end of a batch that adds or changes an option; a
// choice the user makes replaces them.
const SELECT_VALUE = Symbol("nwuiSelectValue");
const SELECTED = Symbol("nwuiSelected");

// Bound selects whose options changed in this batch. No node is looked at until a <select> has been given a value or
// a selection, so a page without one pays nothing per op.
const touched = new Set();
let selects = false;

// The bound <select> a node is in or is (an option, an optgroup, or an option's text), or null.
function boundSelect(n) {
  for (let i = 0; n && i < 4; i++, n = n.parentNode) {
    if (n.nodeName === "SELECT") return SELECT_VALUE in n || SELECTED in n ? n : null;
  }
  return null;
}

function reapply(select) {
  if (SELECTED in select) {
    const set = select[SELECTED];
    for (const o of select.options) o.selected = set.has(o.value);
  } else if (select.value !== select[SELECT_VALUE]) select.value = select[SELECT_VALUE];
}

// u8 flags, u32 count, then each value as u32 length + UTF-8 bytes, little endian (DomEvent.Decode reads it).
function encodeTail(flags, values) {
  let length = 5;
  if (values) for (const v of values) length += 4 + v.length;
  const out = new Uint8Array(length);
  const view = new DataView(out.buffer);
  out[0] = flags;
  view.setUint32(1, values ? values.length : 0, true);
  let p = 5;
  if (values) for (const v of values) { view.setUint32(p, v.length, true); p += 4; out.set(v, p); p += v.length; }
  return out;
}

function touch(n) {
  const select = selects && boundSelect(n);
  if (select) touched.add(select);
}

globalThis[Symbol.for("nwui.binding")] = {
  // The binding part of an event's payload, or null when there is none: `value`, the value to send in place of the one
  // dom.mjs read (undefined to keep it), and `tail`, the input data dom.mjs appends after the extended fields (u8
  // inputFlags, u32 count, str values[count]: the selection of a <select multiple>), or null. `reads` is whether
  // dom.mjs read the target's value for this event type.
  input(e, t, reads) {
    let flags = e.isComposing === true ? IN_COMPOSING : 0, values = null, value;
    if (t && (reads || e.type === "compositionend")) {
      // An editable element's value is its text. li, data, button and others have a value property of their own
      // (a list item's is its number), so isContentEditable is checked first for anything but a form field.
      // innerText, not textContent: a line the user adds is a <div> or <br> in most browsers, which textContent
      // drops ("one" + Enter + "two" reads "onetwo"); innerText reads "one\ntwo" in every browser.
      if (t.isContentEditable && !/^(INPUT|TEXTAREA|SELECT)$/.test(t.nodeName)) value = t.innerText ?? "";
      else if (!reads && "value" in t) value = String(t.value ?? "");
      if (t.nodeName === "SELECT" && (e.type === "input" || e.type === "change")) {
        if (SELECT_VALUE in t) t[SELECT_VALUE] = t.value;
        if (t.multiple) {
          const picked = Array.from(t.selectedOptions, o => o.value);
          if (SELECTED in t) t[SELECTED] = new Set(picked);
          values = picked.map(v => encoder.encode(v));
          flags |= IN_VALUES;
        }
      }
    }
    return flags !== 0 || value !== undefined ? { value, tail: flags !== 0 ? encodeTail(flags, values) : null } : null;
  },

  // A batch set a node's "value" property: a <select> keeps it to apply again; anything else may be an option.
  value(n, v) {
    if (n.nodeName === "SELECT") { n[SELECT_VALUE] = v; selects = true; } else touch(n);
  },

  // A batch added or changed a node that may be (in) a bound select's option.
  touch,

  // Op SetSelectedValues: id read by dom.mjs, then count, value…
  select(n, r) {
    const set = new Set();
    for (let count = r.i32(); count > 0; count--) set.add(r.str());
    n[SELECTED] = set;
    selects = true;
    touched.add(n);
  },

  // Hydration (hydrate.js) adopted the server-rendered select `a` in place of the client's `x`: `a` keeps x's value or
  // selection and shows it, or when the user changed `a` before the app started (`user`), keeps the user's choice.
  adopt(x, a, user) {
    if (SELECTED in x) a[SELECTED] = user ? new Set(Array.from(a.selectedOptions, o => o.value)) : x[SELECTED];
    else if (SELECT_VALUE in x) a[SELECT_VALUE] = user ? a.value : x[SELECT_VALUE];
    else return;
    selects = true;
    if (!user) reapply(a);
  },

  // The end of a batch: bound selects whose options changed show their value or selection again.
  flush() {
    if (touched.size) { for (const select of touched) reapply(select); touched.clear(); }
  },
};

/** Called by .NET when it binds; does nothing. It is the import that makes the build bundle this module. */
export function useBinding() {}
