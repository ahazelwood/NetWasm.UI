// New versions of the app for NetWasm.UI: the "nwui.version" module (NetWasm.UI.Dom.IVersionHost), behind AppVersion.
//
// Only that class reaches this module's import, so the build bundles it into apps that use it, and no other app carries it.

// The build puts this module in v/<version>/browser/ of an app with versioned files (build/versions.mjs), so its own URL says
// which version runs. Empty in an app without them, on the dev server, and while a page is prerendered.
const own = globalThis.nwuiPrerender ? "" : /\/v\/([0-9a-f]{16})\/browser\/[^/]*$/.exec(import.meta.url)?.[1] ?? "";
let online = "";

// Between the watches' checks, whichever asked last. A little under the shortest interval, whose timer may fire early.
const PAUSE_MS = 55_000;
let asked = -Infinity;

// The check that is waiting for an answer.
let asking;

export function currentVersion() {
  return own;
}

// Its name for people: the app's own, which publishing put in the page, or else the version itself.
export function versionName() {
  return own && (document.querySelector('meta[name="nwui-version"]')?.content || own);
}

// Which version the server has: 0 the running one, 1 another one while the running one stays online, 2 another one and the
// running one has ended. -1 when it can't be told: offline, an error, or an answer that isn't a list of versions. The answer
// is only compared, never made into a URL or shown.
async function askServer() {
  if (!own) return -1;
  try {
    const response = await fetch(new URL("../../../nwui.version.txt", import.meta.url),
      { cache: "no-store", signal: AbortSignal.timeout(30_000) });
    if (!response.ok) return -1;
    const lines = (await response.text()).split(/\r?\n/);
    // "<version> <name>", and below it "<version> <the day it ends> <name>".
    const current = /^([0-9a-f]{16})(?: |$)/.exec(lines[0]);
    if (!current) return -1;
    online = current[1];
    if (online === own) return 0;
    // Publishing takes a version off the list when it removes its files. Its last day may be over before that, and this
    // computer's clock may be wrong, so the day doesn't count here.
    return lines.some(l => l.startsWith(own + " ")) ? 1 : 2;
  } catch {
    return -1;
  }
}

// What the watches do with an answer.
const reports = new Set();

// The same check for a caller that watches with an interval under 0.
export function askVersion() {
  checkVersion();
}

// Whether another version is online. Every watch gets the answer first.
export function checkVersion() {
  // One request at a time: an older answer that comes last would hide the newer one.
  return asking ??= check();
}

async function check() {
  asked = performance.now();
  const state = await askServer();
  // Before the reports: a caller in one of them needs an answer of its own, as this one may have passed it already.
  asking = undefined;
  for (const report of reports) {
    try {
      report(state);
    } catch (error) {
      // An error in one part of the app must not keep the answer from the others, or from a reload that waits for it.
      reportError(error);
    }
  }
  return state > 0;
}

// Checks now, each time the page becomes visible again, and every `interval` ms if that isn't 0; a hidden page never asks.
// With an interval under 0 it only gets the answers to other checks, also -1, and also in an app without versions, where
// something may wait for one.
export function watchVersion(interval, onAnswer) {
  if (!own && interval >= 0) return { dispose() {} };
  const report = state => { if (state >= 0 || interval < 0) onAnswer(state); };
  reports.add(report);
  if (interval < 0) return { dispose() { reports.delete(report); } };
  const look = () => {
    if (document.visibilityState === "visible" && performance.now() - asked >= PAUSE_MS) checkVersion();
  };
  document.addEventListener("visibilitychange", look);
  const timer = interval > 0 ? setInterval(look, interval) : 0;
  look();
  return {
    dispose() {
      reports.delete(report);
      document.removeEventListener("visibilitychange", look);
      clearInterval(timer);
    },
  };
}

export function reloadPage() {
  location.reload();
}

// Reloads unless this tab already did for this change of version: a server that keeps sending the old page must not make it
// reload for ever. The tab's storage remembers it, shared with build/recover.js; without storage nothing reloads.
export function reloadPageOnce() {
  if (!online || online === own) return false;
  const step = own + ">" + online;
  try {
    const steps = sessionStorage.getItem("nwui.reloads") ?? "";
    if (steps.includes(step)) return false;
    sessionStorage.setItem("nwui.reloads", steps + step + " ");
  } catch {
    return false;
  }
  location.reload();
  return true;
}
