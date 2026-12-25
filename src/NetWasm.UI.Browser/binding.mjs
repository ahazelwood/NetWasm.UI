// Model binding support for NetWasm.UI, the "nwui.binding" module: an event's input data (IME composition, the
// selection of a <select multiple>, a contenteditable element's text) and the value or selection of a bound <select>,
// applied again when its options arrive. A bound <select> whose value is empty and that has no empty option is offered
// its first enabled option, which a browser shows by default.
//
// dom.mjs uses it when it is loaded. The build bundles it only into apps whose code can reach the model binders
// (BrowserDomHost's IBindingHost, through the import below), so an app that doesn't bind carries none of it, and its
// events and selects behave as they did before model binding.

// Input flags this module sets; files.mjs sets 4 and 8.
const IN_COMPOSING = 1, IN_VALUES = 2;

// The value last set on a <select>, and the set of values selected in a <select multiple>. Set before the options
// exist, the browser drops them, so they are applied again at the end of a batch that adds or changes an option; a
// choice the user makes replaces them.
const SELECT_VALUE = Symbol("nwuiSelectValue");
const SELECTED = Symbol("nwuiSelected");

// The event that offers a bound <select> its first enabled option, whose value it carries as `detail`. Only the select
// binders listen for it (NetWasm.UI.Binding.DefaultOption), and the value they write comes back in a batch. It isn't an
// input or change event because the user chose nothing: the app's own handlers don't run, and no field is touched.
const DEFAULT_OPTION = "nwui-default-option";

// The <select> being offered an option, if any. It gets no other offer until the app has handled this one, so an app
// that always sets the value back to empty leaves the select blank instead of being asked forever.
let offered = null;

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
  } else {
    if (select.value !== select[SELECT_VALUE]) select.value = select[SELECT_VALUE];
    // Not now: .NET can't run during a batch, and hydration moves the listeners to the adopted select after this.
    if (lacksOption(select) && select !== offered) queueMicrotask(() => offer(select));
  }
}

// Whether the value is empty and no option has it, in a <select> that shows one option at a time. A list box or a
// <select multiple> may have nothing selected, as in HTML.
function lacksOption(select) {
  return select[SELECT_VALUE] === "" && select.selectedIndex < 0 && !select.multiple && select.size <= 1;
}

function offer(select) {
  if (!lacksOption(select)) return;
  for (const o of select.options) {
    if (o.disabled || o.parentNode.disabled) continue;
    offered = select;
    try {
      select.dispatchEvent(new CustomEvent(DEFAULT_OPTION, { detail: o.value }));
    } finally {
      offered = null;
    }
    return;
  }
}

function touch(n) {
  const select = selects && boundSelect(n);
  if (select) touched.add(select);
}

globalThis[Symbol.for("nwui.binding")] = {
  // The binding part of an event's payload, or null when there is none: `value`, the value to send in place of the one
  // dom.mjs read (undefined to keep it), `flags`, the input flags (composing, hasValues), and `values`, the selection of
  // a <select multiple>, or null. dom.mjs writes them after the extended fields, with the files. `reads`
  // is whether dom.mjs read the target's value for this event type.
  input(e, t, reads) {
    if (e.type === DEFAULT_OPTION) return { value: e.detail, flags: 0, values: null };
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
          values = picked;
          flags |= IN_VALUES;
        }
      }
    }
    return flags !== 0 || value !== undefined ? { value, flags, values } : null;
  },

  // A batch set a node's "value" property: a <select> keeps it to apply again, and is looked at when it is now empty;
  // anything else may be an option.
  value(n, v) {
    if (n.nodeName === "SELECT") { n[SELECT_VALUE] = v; selects = true; if (v === "") touched.add(n); } else touch(n);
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
