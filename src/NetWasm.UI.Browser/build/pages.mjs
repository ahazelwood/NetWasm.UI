// What prerender.mjs and versions.mjs share about published pages.
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

// With --hydrate, the hydration script the page gets with its content (see hydrate.js), between these markers. It is
// written next to the page as a file, not inline, so a strict Content Security Policy ('self') allows it. Without it,
// the app replaces the prerendered content, and the page loads nothing more.
export const HYDRATE_FILE = "nwui.hydrate.js";

// Removes a previous prerender, so publishing twice gives the same page and --shell gets the bare page.
export function strip(html) {
  return html
    .replace(/<title>[\s\S]*?<\/title><meta name="nwui-title" content="([^"]*)">/i, (_, own) => `<title>${own}</title>`)
    .replace(/<!--nwui:prerender-->[\s\S]*?<!--\/nwui:prerender-->/g, "")
    .replace(/<!--nwui:hydrate-->[\s\S]*?<!--\/nwui:hydrate-->/g, "")
    .replace(/\sdata-nwui-prerender(="[^"]*")?/g, "");
}

export function documentBase(html) {
  const m = /<base\s[^>]*href=["']?([^"'\s>]*)/i.exec(html);
  if (!m) return "";
  try { return new URL(m[1], "http://x/").pathname; } catch { return ""; }
}

export function normalizeBase(b) {
  const t = String(b ?? "").replace(/^\/+|\/+$/g, "");
  return t === "" ? "" : "/" + t;
}

// A script next to this file without its comment lines and indentation, as NwUi.Server inlines hydrate.js.
export function compactScript(name) {
  return readFileSync(join(dirname(fileURLToPath(import.meta.url)), name), "utf8")
    .split("\n").map(l => l.trim()).filter(l => l !== "" && !l.startsWith("//")).join("\n");
}
