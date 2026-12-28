// Tells a control that its form was reset, for NetWasm.UI: the "nwui.formreset" module (NetWasm.UI.Dom.IFormResetHost),
// behind Html.OnFormReset.
//
// Only that method reaches this module's import, so the build bundles it into apps that call it, and no other app
// carries it.

export function onFormReset(element, handlerId, dispatch) {
  // A reset event stays inside its shadow root. Capture: a listener on the form can't stop it from getting here.
  const root = element.getRootNode();
  const target = root.host ? root : element.ownerDocument;
  let active = true;
  const onReset = e => {
    // Asked at every reset, as the control or its form attribute may have moved. `form` knows that attribute; an element
    // that isn't a form control has none.
    if (e.target !== (element.form ?? element.closest("form"))) return;
    // The event comes before the browser resets its own controls, and a later listener may still prevent it. A task
    // later also works for a reset made while .NET's updates are applied (Element.Call("reset")).
    setTimeout(() => {
      if (active && !e.defaultPrevented) dispatch(handlerId);
    });
  };
  target.addEventListener("reset", onReset, true);
  return {
    dispose() {
      active = false;
      target.removeEventListener("reset", onReset, true);
    },
  };
}
