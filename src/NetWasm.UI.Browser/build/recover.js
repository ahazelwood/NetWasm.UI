// NetWasm.UI: starts an outdated page again. A browser may show a page from its cache whose version is no longer online, so
// the app's files are gone and the app, which would notice a new version, never starts. This script has no version of its
// own, so an old copy of it works too. When one of the version's files fails to load, or the app's start fails, it asks the
// server which version is online, and if that is another one reloads the page, once per change of version in a tab.
// Browsers keep it for a day, so an old copy must work in the pages of later versions: it reads only its data-version and the
// first line of nwui.version.txt.
// Publishing drops the comment lines, so keep every comment on lines of its own.
(function () {
  const script = document.currentScript;
  const own = script.dataset.version;
  let done = false;
  let typed = false;

  async function check() {
    if (done) return;
    done = true;
    try {
      const response = await fetch(new URL("nwui.version.txt", script.src), { cache: "no-store" });
      const online = response.ok && /^[0-9a-f]{16}(?=\s|$)/.exec(await response.text())?.[0];
      if (typed || !online || online === own) return;
      const step = own + ">" + online;
      const steps = sessionStorage.getItem("nwui.reloads") ?? "";
      if (steps.includes(step)) return;
      sessionStorage.setItem("nwui.reloads", steps + step + " ");
      location.reload();
    } catch {
      // Offline, or no storage to remember the reload in: the page stays as it is.
    }
  }

  addEventListener("error", e => {
    // window: an uncaught error, which a failing await at the top of a module is too.
    // An SVG image's href is an object, with the address in baseVal.
    const url = e.target.src || e.target.href;
    if (e.target === window || String(url?.baseVal ?? url).includes("/v/" + own + "/")) check();
  }, true);
  addEventListener("unhandledrejection", check);
  // Only for the start: what fails later is the app's to handle, and typed text must not be lost.
  const stop = () => { done = true; };
  addEventListener("input", () => { done = typed = true; }, true);
  addEventListener("load", () => setTimeout(stop, 10000));
})();
