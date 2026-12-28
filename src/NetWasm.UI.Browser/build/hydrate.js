// NetWasm.UI hydration. A server render (NwUi.Server) or a publish-time prerender (NetWasmUIPrerender) puts the app's
// HTML in the mount target, marks it (data-nwui-hydrate, data-nwui-prerender) and puts this script in the page, so
// apps without server-rendered pages do not ship it. The client builds its tree as usual (detached), and its Mount
// calls __nwuiHydrate, which adopts the server's nodes in its place instead of inserting it: the page keeps its DOM
// (no flash, scroll position, focus and what the user typed so far are kept), and the renderer's ids, listeners and
// observers move to the adopted nodes. Where the two trees differ (data that changed since the render, markup the
// HTML parser restructures) the client's node replaces the server's, and a warning tells how many nodes did not
// match. The server writes <!--nw--> before a text node that HTML would merge with the one before it, or lose because
// it is empty.
// Keep every statement on lines of its own and comments on whole lines: NwUi.Server drops those lines when it inlines
// the script.
(function () {
  function sameKind(x, y) {
    if (x.nodeType !== y.nodeType) return false;
    if (x.nodeType === 1) return x.localName === y.localName && x.namespaceURI === y.namespaceURI;
    return x.nodeType === 3 || x.nodeType === 8;
  }

  // Whether the user changed the value of a text field, slider or the like. defaultValue is only the value attribute:
  // an untouched slider without one has the value "50", a color "#000000", and an invalid number "". So when the two
  // differ, the value is compared with that of a copy that was reset. A checkbox or radio has no value to edit.
  function valueEdited(y) {
    if (!("defaultValue" in y) || y.value === y.defaultValue || y.type === "checkbox" || y.type === "radio") return false;
    const copy = y.cloneNode(true);
    const form = document.createElement("form");
    form.appendChild(copy);
    form.reset();
    return y.value !== copy.value;
  }

  function adoptNode(x, y, s) {
    s.map.set(x, y);
    if (x.nodeType !== 1) {
      if (y.data !== x.data) y.data = x.data;
      return;
    }
    // What the user typed or toggled before the app started wins over the rendered value. Read it before the
    // attributes change: they reset defaultValue and defaultChecked.
    if (valueEdited(y)) s.typed.add(y);
    if ("defaultChecked" in y && y.checked !== y.defaultChecked) s.toggled.add(y);
    if (y.localName === "select" && y.options) {
      const picked = [];
      let changed = false;
      const options = Array.from(y.options);
      // With no option marked selected, the browser shows the first enabled one of a drop-down: not the user's choice.
      const marked = y.multiple || y.size > 1 || options.some(o => o.defaultSelected);
      const first = marked ? null : options.find(o => !o.disabled && !o.parentNode.disabled);
      for (const o of options) {
        if (o.selected !== (o.defaultSelected || o === first)) changed = true;
        if (o.selected) picked.push(o);
      }
      if (changed) {
        s.typed.add(y);
        s.selects.set(y, picked);
      }
    }
    const ya = y.attributes;
    for (let i = ya.length - 1; i >= 0; i--) {
      const name = ya[i].name;
      if (!x.hasAttribute(name)) y.removeAttribute(name);
    }
    const xa = x.attributes;
    for (let i = 0; i < xa.length; i++) {
      const a = xa[i];
      if (y.getAttribute(a.name) !== a.value) y.setAttribute(a.name, a.value);
    }
    adoptChildren(x, y, s);
  }

  function adoptChildren(x, y, s) {
    // x's children move into y when they do not match, so walk a copy.
    const xs = Array.from(x.childNodes);
    let yc = y.firstChild;
    for (let i = 0; i < xs.length; i++) {
      const xc = xs[i];
      if (xc.nodeType === 3 && yc && yc.nodeType === 8 && yc.data === "nw") {
        const marker = yc;
        yc = yc.nextSibling;
        marker.remove();
        if (!yc || yc.nodeType !== 3) {
          // An empty text node: HTML has no way to write one.
          y.insertBefore(xc, yc);
          continue;
        }
      }
      if (!yc) {
        y.appendChild(xc);
        s.mismatches++;
        continue;
      }
      const next = yc.nextSibling;
      if (sameKind(xc, yc)) adoptNode(xc, yc, s);
      else {
        y.replaceChild(xc, yc);
        s.mismatches++;
      }
      yc = next;
    }
    while (yc) {
      const next = yc.nextSibling;
      yc.remove();
      s.mismatches++;
      yc = next;
    }
  }

  // Mounts `n` into the server-rendered `target`: adopts the target's content and returns the node that is mounted.
  // `h` is the DOM host's state (dom.mjs, OP.Mount).
  function hydrate(n, target, h) {
    target.removeAttribute("data-nwui-hydrate");
    target.removeAttribute("data-nwui-prerender");
    let y = target.firstChild;
    // Skips blank text and the <!--nwui:prerender--> that opens a prerendered page's content.
    while (y && ((y.nodeType === 3 && y.data.trim() === "") || (y.nodeType === 8 && y.data === "nwui:prerender"))) {
      y = y.nextSibling;
    }
    if (!y || !sameKind(n, y) || n.nodeType !== 1) {
      target.replaceChildren(n);
      return n;
    }
    for (let c = target.firstChild; c;) {
      const next = c.nextSibling;
      if (c !== y) c.remove();
      c = next;
    }

    const s = { map: new Map(), typed: new Set(), toggled: new Set(), selects: new Map(), mismatches: 0 };
    const map = s.map;
    adoptNode(n, y, s);

    const nodes = h.nodes;
    for (let i = 0; i < nodes.length; i++) {
      const v = nodes[i];
      if (v && typeof v === "object") {
        const a = map.get(v);
        if (a) nodes[i] = a;
      }
    }
    for (const [x, a] of map) {
      if (x[h.idKey] !== undefined) a[h.idKey] = x[h.idKey];
      if (x[h.key]) a[h.key] = x[h.key];
      if (x[h.rowKey]) a[h.rowKey] = x[h.rowKey];
      const props = x[h.propKey];
      if (props) {
        for (const name in props) {
          if (name === "value" && s.typed.has(a)) continue;
          if (name === "checked" && s.toggled.has(a)) continue;
          a[name] = props[name];
        }
      }
    }
    // A select the user changed keeps the user's options, whatever the client set on them.
    for (const [select, picked] of s.selects) {
      for (const o of select.options) o.selected = picked.includes(o);
    }
    // A bound select (model binding, binding.mjs) keeps its value or selection on the adopted node: the bound one, or
    // the user's when the user changed it.
    const binding = globalThis[Symbol.for("nwui.binding")];
    if (binding) {
      for (const [x, a] of map) {
        if (x.localName === "select") binding.adopt(x, a, s.typed.has(a));
      }
    }
    for (const l of h.listeners.values()) {
      const a = map.get(l.node);
      if (!a) continue;
      l.node.removeEventListener(l.event, l.fn, l.capture);
      a.addEventListener(l.event, l.fn, l.options);
      const ids = h.nodeListeners.get(l.node);
      if (ids) {
        h.nodeListeners.delete(l.node);
        h.nodeListeners.set(a, ids);
      }
      l.node = a;
    }
    for (const g of h.globals.values()) {
      if (g.within) g.within = map.get(g.within) ?? g.within;
    }
    for (const [handlerId, r] of h.resized) {
      const a = map.get(r);
      if (!a) continue;
      h.resized.set(handlerId, a);
      // The first handler moves the node's whole set, which its observations are sent to.
      const ids = h.resizedByNode.get(r);
      if (!ids) continue;
      h.resizedByNode.delete(r);
      h.resizedByNode.set(a, ids);
      h.resizeObserver.unobserve(r);
      h.resizeObserver.observe(a);
    }
    // The controls the user changed before the app listened get the events the browser sent then, so bindings and
    // handlers see the edits. They go out once this mount has returned, as the listeners call into .NET. A focused
    // text field gets its change event when it loses focus, as it would have.
    const edited = new Set([...s.typed, ...s.toggled]);
    if (edited.size > 0) {
      queueMicrotask(function () {
        for (const a of edited) {
          if (!a.isConnected) continue;
          a.dispatchEvent(new Event("input", { bubbles: true, composed: true }));
          if (a !== document.activeElement || s.toggled.has(a) || a.localName === "select") a.dispatchEvent(new Event("change", { bubbles: true }));
        }
      });
    }
    if (s.mismatches > 0) {
      console.warn(`NetWasm.UI: ${s.mismatches} prerendered or server-rendered node(s) did not match the client render and were replaced`);
    }
    return y;
  }

  // The transfer state a server render wrote into the page (TransferState), or "" when there is none.
  hydrate.state = function () {
    return document.getElementById("nwui-state")?.textContent ?? "";
  };
  globalThis.__nwuiHydrate = hydrate;
})();
