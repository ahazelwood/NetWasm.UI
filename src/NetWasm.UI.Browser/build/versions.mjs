// NetWasm.UI versioned files (NetWasmUIVersionedFiles; see NetWasm.UI.Versions.targets and docs/deployment.md).
//
// Moves browser/ and copies the other files the pages load into v/<version>/, a folder named by their contents, and points
// the published pages at it. A host can then let browsers keep that folder forever: a new version has new URLs.
//
//   node versions.mjs --dir <publish dir> [--html index.html] [--base /app/] [--include <file or folder>]... [--hydrate]
//                     [--no-recover] [--name 1.4.*]
//                     [--previous <folder of the last publish> [--keep-days 14] [--keep-max 10]]
//   node versions.mjs --dir <new folder> --previous <folder of the last publish> --files <list> [the options above]
//   node versions.mjs --dir <published folder> --rollback <version or its name>
//   node versions.mjs --dir <publish dir> --off      versioned files were on for the last publish there, and are off now
//   node versions.mjs --dir <publish dir> --clean [--keep-prerendered]
//                     the same for prerendering and the preload links, or with --keep-prerendered for the links only
//
// The first line of nwui.version.txt is the current version, which the targets read.

import { createHash } from "node:crypto";
import { copyFileSync, cpSync, existsSync, mkdirSync, readFileSync, readdirSync, realpathSync, renameSync, rmSync, statSync, writeFileSync } from "node:fs";
import { basename, dirname, join, posix, relative, resolve, sep } from "node:path";
import { brotliDecompressSync, gunzipSync } from "node:zlib";
import { HYDRATE_FILE, compactScript, documentBase, normalizeBase, strip } from "./pages.mjs";

const VERSION = /^[0-9a-f]{16}$/;
const LIST_FILE = "nwui.version.txt";
const RECOVER_FILE = "nwui.recover.js";
// In a kept version's folder: the pages of that version, for a rollback. They have an extension of their own, a type that
// MapNetWasmUI doesn't know and so never sends: a page the server protects by its path must not get a second address.
const PAGES = "nwui.pages";
const PAGE_EXTENSION = ".nwuipage";
// The one file of the app's own that v/ may have: some hosts send index.html for a missing file, unless its folder has this.
const NOT_FOUND = "404.html";
const RECOVER_BLOCK = /<!--nwui:recover-->[\s\S]*?<!--\/nwui:recover-->/g;
const NAME_META = /<meta name="nwui-version" content="[^"]*">/g;
const FILES_META = /<meta name="nwui-files" content="[^"]*">/g;
const PRELOAD_BLOCK = /[ \t]*<!-- nwui:preload -->[\s\S]*?<!-- \/nwui:preload -->\r?\n?/;
// The version folder in a URL this script wrote before: after a quote or a slash.
const VERSIONED_URL = /(["'/])v\/[0-9a-f]{16}\//g;
const PRERENDERED = /<!--nwui:prerender-->[\s\S]*?<!--\/nwui:prerender-->/g;
const MARKED = "v/nwui.current/";
const MARKED_URL = /v\/nwui\.current\/((?:(?!v\/nwui\.current\/)[^"\s?#<>])*)/g;
const DAY = 24 * 60 * 60 * 1000;

class PublishError extends Error {}

function parseArgs(argv) {
  const out = { include: [] };
  for (let i = 0; i < argv.length; i++) {
    const name = argv[i].slice(2);
    if (!argv[i].startsWith("--")) continue;
    const next = argv[i + 1];
    const value = next === undefined || next.startsWith("--") ? true : (i++, next);
    if (name === "include") { if (value !== true) out.include.push(value); }
    else out[name] = value;
  }
  return out;
}

const text = v => (v === undefined || v === true ? "" : String(v));

function warn(message) {
  console.log(`NetWasm.UI versions warning: ${message}`);
}

// ---- files ----

// Every file below `dir` as a path with slashes, without the folders `skip` names (paths from `dir`).
function filesIn(dir, skip = () => false, from = "") {
  const found = [];
  for (const e of readdirSync(join(dir, from), { withFileTypes: true })) {
    const path = from + e.name;
    if (e.isDirectory()) { if (!skip(path)) found.push(...filesIn(dir, skip, path + "/")); }
    else if (e.isFile()) found.push(path);
  }
  return found;
}

const generated = path => path === "browser" || path === "v";
const isScript = path => /\.m?js$/i.test(path);
const isPage = path => /\.html?$/i.test(path);
const removeFolder = dir => rmSync(dir, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });

function write(file, content) {
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file, content);
  // Compressed copies of what the file was before.
  for (const extension of [".br", ".gz"]) rmSync(file + extension, { force: true });
}

// Copies what a link names and not the link: hosts often point "current" at the last release, and a copied link would have the
// new version written into that release.
function copyFolder(from, to, skip = () => false) {
  mkdirSync(to, { recursive: true });
  for (const name of readdirSync(from)) {
    const source = join(from, name);
    if (skip(source)) continue;
    if (statSync(source).isDirectory()) copyFolder(source, join(to, name));
    else copyFileSync(source, join(to, name));
  }
}

// The path without links, also of a folder that isn't there yet.
function realPath(path) {
  try { return realpathSync.native(path); } catch { /* not there */ }
  const parent = dirname(path);
  return parent === path ? path : join(realPath(parent), basename(path));
}

// A step after publishing may have compressed the files of an earlier publish in this folder. A host would send such a copy
// in place of the file, and browsers keep it as long as the file.
function dropStaleCopies(dir, paths) {
  for (const path of paths) {
    for (const [extension, unpack] of [[".br", brotliDecompressSync], [".gz", gunzipSync]]) {
      const copy = join(dir, path + extension);
      if (!existsSync(copy)) continue;
      let same = false;
      try { same = unpack(readFileSync(copy)).equals(readFileSync(join(dir, path))); } catch { /* not compressed at all */ }
      if (!same) rmSync(copy, { force: true });
    }
  }
}

function moveFolder(from, to) {
  try {
    renameSync(from, to);
  } catch {
    // Windows refuses while a scanner has a file open: copy instead.
    cpSync(from, to, { recursive: true });
    removeFolder(from);
  }
}

// ---- URLs ----

// Resolves the URLs of a page or file to the published files they name. `root` is the path the site is served under.
function resolver(dir, root) {
  const origin = "http://nwui.invalid";
  return {
    root,
    urlOf: path => origin + root + path.split("/").map(encodeURIComponent).join("/"),
    // { path, suffix } of an existing file of the site; null for anything else.
    resolve(ref, from) {
      if (/^\s*([a-z][a-z0-9+.-]*:|\/\/|#|\?|$)/i.test(ref)) return null;
      let url, path;
      try {
        url = new URL(ref, from);
        path = decodeURIComponent(url.pathname);
      } catch { return null; }
      if (url.origin !== origin || !path.startsWith(root)) return null;
      path = path.slice(root.length);
      // An encoded slash or backslash can hide a "..", which would leave the site's folder.
      if (path.includes("\\") || path.split("/").some(s => s === "" || s === "." || s === "..")) return null;
      const file = join(dir, path);
      if (!existsSync(file) || !statSync(file).isFile()) return null;
      return { path, suffix: url.search + url.hash };
    },
  };
}

const encodePath = path => path.split("/").map(s => encodeURIComponent(s).replace(/%40/g, "@")).join("/");

// The URL of `path` in the style of the one it replaces: absolute, or relative to the folder `from`.
function sameStyle(ref, root, from, target) {
  if (ref.trimStart().startsWith("/")) return root + encodePath(target.path) + target.suffix;
  const to = posix.relative(from, target.path);
  return (ref.startsWith("./") && !to.startsWith("../") ? "./" : "") + encodePath(to) + target.suffix;
}

// ---- references: each function calls map(url) for the URLs it knows, and puts what it returns in their place ----

function mapScript(source, map) {
  return source
    .replace(/(\b(?:from|import)\s*|\bimport\s*\(\s*)(["'])((?:\.{0,2}\/)[^"'\n]*)\2/g, (_, before, q, ref) => before + q + map(ref) + q)
    .replace(/(\bnew\s+URL\s*\(\s*)(["'])([^"'\n]+)\2(\s*,\s*import\.meta\.url)/g, (_, before, q, ref, after) => before + q + map(ref) + q + after);
}

function mapStyles(source, map) {
  return source
    .replace(/(\burl\(\s*)(["']?)([^"')\s]+)\2(\s*\))/gi, (_, before, q, ref, after) => before + q + map(ref) + q + after)
    .replace(/(@import\s+)(["'])([^"'\n]+)\2/gi, (_, before, q, ref) => before + q + map(ref) + q);
}

const ATTRIBUTES = `(?:"[^"]*"|'[^']*'|[^'">])*`;
// A prerendered part counts as one comment: its content is the app's, whose addresses a normal publish doesn't change either.
const TAGS = new RegExp(`<!--nwui:prerender-->[\\s\\S]*?<!--/nwui:prerender-->|<!--[\\s\\S]*?-->|(<script\\b${ATTRIBUTES}>)([\\s\\S]*?)(</script\\s*>)|<link\\b${ATTRIBUTES}>`, "gi");
const LINKED = /^(stylesheet|modulepreload|preload|prefetch|icon|mask-icon|apple-touch-icon)$/i;

function attribute(tag, name) {
  const m = new RegExp(`\\s${name}\\s*=\\s*(?:"([^"]*)"|'([^']*)'|([^\\s"'>]+))`, "i").exec(tag);
  return m ? m[1] ?? m[2] ?? m[3] : null;
}

function mapAttribute(tag, name, map) {
  return tag.replace(new RegExp(`(\\s${name}\\s*=\\s*)(?:"([^"]*)"|'([^']*)'|([^\\s"'>]+))`, "i"), (all, before, a, b, c) => {
    const ref = a ?? b ?? c;
    const mapped = map(ref, tag);
    return mapped === ref ? all : `${before}"${mapped}"`;
  });
}

function mapPage(html, map) {
  return html.replace(TAGS, (all, open, body, close) => {
    if (open !== undefined) {
      if (attribute(open, "src") !== null) return mapAttribute(open, "src", map) + body + close;
      return /^module$/i.test(attribute(open, "type") ?? "") ? open + mapScript(body, ref => map(ref, open)) + close : all;
    }
    if (all.startsWith("<!--")) return all;
    return (attribute(all, "rel") ?? "").split(/\s+/).some(r => LINKED.test(r)) ? mapAttribute(all, "href", map) : all;
  });
}

// The version's name, for people to read; the folder stays named by the contents, so a name used twice can't
// make a browser keep old files. "1.4.*" and "1.4.0.*" are filled in as for .NET assemblies: the days since 2000 and half the
// seconds since midnight. In UTC, so that the numbers don't go back between machines or when the clocks change.
function versionName(name, now) {
  if (name === "") return "";
  const whole = /^(\d{1,5}\.\d{1,5}(?:\.\d{1,5})?)\.\*$/.exec(name);
  if (whole) {
    const days = Math.floor((now - Date.UTC(2000, 0, 1)) / 86_400_000);
    const revision = Math.floor((now % 86_400_000) / 2000);
    return whole[1] + (whole[1].split(".").length === 2 ? `.${days}.${revision}` : `.${revision}`);
  }
  if (!/^[0-9A-Za-z._+-]{1,64}$/.test(name)) {
    throw new PublishError(`NetWasmUIVersionName is '${name}'. Use up to 64 letters, digits and . _ + -, or a number ending in .* such as 1.4.* or 1.4.0.*`);
  }
  return name;
}

function decode(path) {
  try { return decodeURIComponent(path); } catch { return path; }
}

// Whether `text` is one of the files, maybe with what follows an address in a style or a srcset: its characters can also be
// in a file's name.
function startsWithFile(text, files) {
  for (let end = text.length; end > 0; end--) {
    if ((end === text.length || /['(),&]/.test(text[end])) && files.has(decode(text.slice(0, end)))) return true;
  }
  return false;
}

// ---- the list of versions: the current one, then each kept one with the date it ends, each with its name if it has one ----

function readList(dir) {
  let lines;
  try { lines = readFileSync(join(dir, LIST_FILE), "utf8").split(/\r?\n/); } catch { return null; }
  const current = /^([0-9a-f]{16})(?: ([0-9A-Za-z._+-]+))?$/.exec(lines[0]);
  if (!current) return null;
  const kept = [];
  for (const line of lines.slice(1)) {
    const m = /^([0-9a-f]{16}) (\d{4}-\d{2}-\d{2})(?: ([0-9A-Za-z._+-]+))?$/.exec(line);
    if (m && !kept.some(k => k.version === m[1])) kept.push({ version: m[1], ends: m[2], name: m[3] ?? "" });
  }
  return { current: current[1], name: current[2] ?? "", kept };
}

function writeList(dir, current, name, kept) {
  const lines = [`${current} ${name}`, ...kept.map(k => `${k.version} ${k.ends} ${k.name}`)];
  write(join(dir, LIST_FILE), lines.map(l => l.trimEnd()).join("\n") + "\n");
}

function versionFolders(dir) {
  const v = join(dir, "v");
  if (!existsSync(v)) return [];
  const names = readdirSync(v, { withFileTypes: true }).filter(e => e.name !== NOT_FOUND || !e.isFile()).map(e => e.name);
  const other = names.find(n => !VERSION.test(n));
  if (other) {
    throw new PublishError(`the app has a folder 'v' of its own (v/${other}). Versioned files use that folder: rename yours.`);
  }
  return names;
}

const label = v => (v.name === "" ? v.version : `${v.version} (${v.name})`);
const date = ms => new Date(ms).toISOString().slice(0, 10);

function wholeNumber(value, name, fallback) {
  if (text(value) === "") return fallback;
  if (!/^\d{1,5}$/.test(text(value))) throw new PublishError(`${name} is '${text(value)}', which is not a whole number of 0 or more.`);
  return Number(value);
}

function checkSeparate(dir, previous) {
  const inside = (x, y) => { const r = relative(realPath(x), realPath(y)); return r === "" || !(r === ".." || r.startsWith(".." + sep) || resolve(r) === r); };
  if (inside(dir, previous) || inside(previous, dir)) {
    throw new PublishError(`the previous publish '${previous}' and the publish folder '${dir}' must be two separate folders.`);
  }
}

// The versions of the previous publish that stay online, each with the folder it is in, newest first.
function keptVersions(a, dir, current, now) {
  if (text(a.previous) === "") return { kept: [], previous: null };
  const previous = resolve(text(a.previous));
  checkSeparate(dir, previous);
  const days = wholeNumber(a["keep-days"], "NetWasmUIKeepVersionsDays", 14);
  const max = wholeNumber(a["keep-max"], "NetWasmUIKeepVersionsMax", 10);
  const list = readList(previous);
  if (list === null) {
    // A wrong path would else go unnoticed until an open page needs a file of its version.
    if (existsSync(previous)) console.log(`NetWasm.UI versions: no earlier version in ${previous}.`);
    else warn(`the folder of the last publish, '${previous}', doesn't exist, so no older version stays online. For a first deployment that is fine. NetWasmUIPreviousPublish is relative to the project's folder.`);
    return { kept: [], previous };
  }

  const today = date(now);
  const latest = date(now + days * DAY);
  const kept = [];
  if (days > 0) {
    // The time counts from when a version was replaced, which is now for the one the last publish made current.
    for (const k of [{ version: list.current, ends: latest, name: list.name }, ...list.kept]) {
      const ends = k.ends < latest ? k.ends : latest;
      if (k.version === current || ends <= today || kept.length >= max || kept.some(o => o.version === k.version)) continue;
      if (existsSync(join(previous, "v", k.version))) kept.push({ ...k, ends });
    }
  }
  return { kept, previous, replaced: list.current };
}

// What a page or script was before this script changed it.
const unversioned = s => s.replace(RECOVER_BLOCK, "").replace(NAME_META, "").replace(FILES_META, "").replace(VERSIONED_URL, "$1");

// ---- publish ----

// After a rollback the pages are those of the earlier version, and newer than their sources: publishing would leave them there,
// and nothing would say so. Only a rollback leaves the current version's folder with pages.
function checkNotRolledBack(dir) {
  const list = readList(dir);
  if (list !== null && existsSync(join(dir, "v", list.current, PAGES))) {
    throw new PublishError(`'${dir}' was rolled back, so its pages are those of the earlier version. Publish to a new or empty folder.`);
  }
}

function publish(a, dir) {
  if (!existsSync(join(dir, "browser", "deployment.json"))) {
    throw new PublishError(`no app in '${join(dir, "browser")}'.`);
  }
  checkNotRolledBack(dir);
  const old = versionFolders(dir);
  const now = a.today ? Date.parse(a.today) : Date.now();
  const name = versionName(text(a.name), now);
  const all = filesIn(dir, generated);
  const pages = new Map(all.filter(isPage).map(p => {
    const html = readFileSync(join(dir, p), "utf8");
    // Prerendered content has addresses of listed files (Html.Asset), which no tag here tells apart: marked, and given the new
    // version at the end.
    return [p, unversioned(a.from ? html.replace(PRERENDERED, m => m.replaceAll(`v/${a.from}/`, MARKED)) : html)];
  }));
  const mainPage = text(a.html) === "" ? "index.html" : relative(dir, resolve(dir, a.html)).split(sep).join("/");
  const main = pages.get(mainPage);
  const root = normalizeBase(main === undefined ? "" : documentBase(main) || text(a.base)) + "/";
  const site = resolver(dir, root);

  // What the pages load, and what those files load. The rest of the site keeps its URLs, and only its URLs: a file the host
  // protects by its path must not get a second one.
  const versioned = new Map();   // path -> its content in the version's folder, null for the file as it is
  const queue = [];
  const add = path => {
    if (versioned.has(path) || path.startsWith("browser/") || isPage(path)) return;
    versioned.set(path, null);
    queue.push(path);
  };
  const isVersioned = path => path.startsWith("browser/") || versioned.has(path);
  const pageUrl = path => new URL(documentBase(pages.get(path)) || site.urlOf(path), site.urlOf("")).href;

  for (const [path, html] of pages) {
    mapPage(html, ref => {
      const target = site.resolve(ref, pageUrl(path));
      if (target) add(target.path);
      return ref;
    });
  }
  const listed = [];
  const names = new Set(all);
  for (const item of a.include) {
    const path = item.replace(/\\/g, "/").replace(/^\/+|\/+$/g, "");
    const files = names.has(path) ? [path] : all.filter(f => f.startsWith(path + "/"));
    if (files.length === 0) throw new PublishError(`NetWasmUIVersionedFile '${item}' names no file or folder of the published site.`);
    listed.push(encodePath(path));
    files.forEach(add);
  }

  for (let i = 0; i < queue.length; i++) {
    const path = queue[i];
    const script = isScript(path);
    if (!script && !/\.css$/i.test(path)) continue;
    const before = readFileSync(join(dir, path), "utf8");
    // The folder has the site's layout, so a relative URL stays right; an absolute one becomes relative.
    const map = ref => {
      const target = site.resolve(ref, site.urlOf(path));
      if (!target || isPage(target.path)) return ref;
      add(target.path);
      if (!ref.startsWith("/")) return ref;
      const to = posix.relative(posix.dirname(path), target.path);
      return (to.startsWith("../") ? "" : "./") + encodePath(to) + target.suffix;
    };
    const source = unversioned(before);
    const after = script ? mapScript(source, map) : mapStyles(source, map);
    if (after !== before) versioned.set(path, after);
    if (script) checkScript(path, after);
  }
  if (a.hydrateScript) versioned.set(HYDRATE_FILE, a.hydrateScript);
  else if (a.hydrate) versioned.set(HYDRATE_FILE, compactScript("hydrate.js"));

  for (const [path, html] of pages) {
    mapPage(html, (ref, tag) => {
      const target = attribute(tag, "integrity") === null ? null : site.resolve(ref, pageUrl(path));
      if (target && typeof versioned.get(target.path) === "string") {
        throw new PublishError(`${path}: '${ref}' has an integrity attribute, but its URLs change with the version. Remove the attribute.`);
      }
      return ref;
    });
  }

  // The scripts that keep their URLs too, for pages that aren't in the publish folder (a server's own): they load the app
  // from the version's folder.
  const rootScripts = new Map();
  for (const path of all.filter(isScript)) {
    const before = readFileSync(join(dir, path), "utf8");
    rootScripts.set(path, { before, source: unversioned(before) });
  }

  const version = hash(dir, versioned, main === undefined ? "" : strip(main).replace(PRELOAD_BLOCK, "").trimEnd());
  const { kept, previous, replaced } = keptVersions(a, dir, version, now);

  // Everything is read and checked: from here on, the folder changes.
  const target = join(dir, "v", version);
  for (const name of old) removeFolder(join(dir, "v", name));
  for (const [path, content] of versioned) {
    if (content !== null) { write(join(target, path), content); continue; }
    mkdirSync(dirname(join(target, path)), { recursive: true });
    for (const extension of ["", ".br", ".gz"]) {
      if (existsSync(join(dir, path + extension))) cpSync(join(dir, path + extension), join(target, path + extension));
    }
  }
  mkdirSync(target, { recursive: true });
  moveFolder(join(dir, "browser"), join(target, "browser"));
  dropStaleCopies(target, filesIn(target));

  // The files moved, so what a URL names is decided by the list of paths and not by looking for the file.
  const moved = resolver(target, root);
  const inFolder = (ref, from, folder, only) => {
    const t = moved.resolve(ref, from);
    return t && isVersioned(t.path) && only(t.path) ? sameStyle(ref, root, folder, { path: `v/${version}/${t.path}`, suffix: t.suffix }) : ref;
  };
  for (const [path, { before, source }] of rootScripts) {
    const after = mapScript(source, ref => {
      const to = inFolder(ref, site.urlOf(path), posix.dirname(path), p => p.startsWith("browser/"));
      return to.startsWith("v/") ? "./" + to : to;
    });
    // Also when it is the same as after the last publish: a compressed copy the app has of its own is back, and is of the source.
    if (after !== before || after !== source) write(join(dir, path), after);
  }
  for (const [path, html] of pages) {
    const url = pageUrl(path);
    const folder = posix.dirname(decodeURIComponent(new URL(".", url).pathname).slice(root.length) + "x");
    let first = null;
    let after = mapPage(html, (ref, tag) => {
      const to = inFolder(ref, url, folder, () => true);
      if (to !== ref && /^<script/i.test(tag)) first ??= { tag, to, ref };
      const bare = /^<script/i.test(tag) && attribute(tag, "src") === null;
      return bare && to !== ref && to.startsWith("v/") ? "./" + to : to;
    });
    if (a.from) after = after.replace(MARKED_URL, (_, to) => (startsWithFile(to, versioned) ? `v/${version}/${to}` : to));
    if (listed.length > 0) after = addMeta(after, "nwui-files", `v/${version}/ ${listed.join(" ")}`, "where its files are (~/ and Html.Asset)");
    if (name !== "") after = addMeta(after, "nwui-version", name, "the version's name (AppVersion.Name)");
    if (first && !a["no-recover"]) after = addRecovery(after, first, root, folder, version);
    write(join(dir, path), after);
  }
  if (a["no-recover"]) rmSync(join(dir, RECOVER_FILE), { force: true });
  else write(join(dir, RECOVER_FILE), compactScript("recover.js"));

  for (const k of kept) {
    const folder = join(dir, "v", k.version);
    copyFolder(join(previous, "v", k.version), folder);
    if (k.version !== replaced) continue;
    // The pages the last publish made: they are that version's.
    for (const path of filesIn(previous, generated).filter(isPage)) {
      const to = join(folder, PAGES, path + PAGE_EXTENSION);
      mkdirSync(dirname(to), { recursive: true });
      cpSync(join(previous, path), to);
    }
  }
  writeList(dir, version, name, kept);
  if (kept.length > 0) console.log(`NetWasm.UI versions: kept ${kept.map(k => `${label(k)} until ${k.ends}`).join(", ")}.`);
  console.log(`NetWasm.UI versions: ${label({ version, name })}`);
}

// What can't be followed: a URL that is only known when the script runs.
function checkScript(path, source) {
  const rest = source.replace(/\bnew\s+URL\s*\(\s*(["'])[^"'\n]+\1\s*,\s*import\.meta\.url/g, "");
  if (/(["'`])(?:(?!\1)[^\n])*\bbrowser\//.test(mapScript(rest, () => ""))) {
    warn(`${path} has a URL below browser/ that isn't in an import. That folder moves to the version's folder: import it, or resolve it with new URL("./browser/…", import.meta.url).`);
  }
  if (/\bimport\s*\(\s*[^"'\s]/.test(rest) || /\bimport\.meta\.url\b/.test(rest)) {
    warn(`${path} loads a file whose name is only known when it runs. If the file is the app's own, add it: <NetWasmUIVersionedFile Include="its folder" />.`);
  }
}

// What the last publish put in a page. A page without the marker is the app's own, and may have the attribute in its text.
const withoutPrerendered = html => (html.search(PRERENDERED) < 0 ? html : strip(html));

// Publishing copies a file only if it is newer than the one in the folder, and a page that got its prerendered content or
// preload links there is newer than its source. Left as it is, it would keep showing the old content, or ask for files that
// are gone. The page of another route stays, without them: nothing tells whether the app has a page of its own there.
function cleanPages(a, dir) {
  checkNotRolledBack(dir);
  const prerendered = a["keep-prerendered"];
  for (const path of filesIn(dir, generated).filter(isPage)) {
    const before = readFileSync(join(dir, path), "utf8");
    const after = (prerendered ? before : withoutPrerendered(before)).replace(PRELOAD_BLOCK, "");
    if (after === before) continue;
    writeFileSync(join(dir, path), after);
    dropStaleCopies(dir, [path]);
  }
  if (!prerendered) for (const extension of ["", ".br", ".gz"]) rmSync(join(dir, HYDRATE_FILE + extension), { force: true });
}

// Publishing copies a file only if it is newer than the one in the folder, and the scripts and pages this script wrote are
// newer than their sources. Left as they are, they would keep starting the app of the last version.
function turnOff(dir) {
  if (!existsSync(join(dir, "browser", "deployment.json"))) {
    throw new PublishError(`no app in '${join(dir, "browser")}'.`);
  }
  checkNotRolledBack(dir);
  const versions = readFileSync(join(dir, LIST_FILE), "utf8").split(/\r?\n/).map(l => l.split(" ")[0]).filter(v => VERSION.test(v));
  for (const path of filesIn(dir, generated)) {
    if (!isScript(path) && !isPage(path)) continue;
    const before = readFileSync(join(dir, path), "utf8");
    // The targets that run next add the preload links and prerendered content for the new app, if they are on.
    const after = isPage(path) ? withoutPrerendered(unversioned(before)).replace(PRELOAD_BLOCK, "") : unversioned(before);
    if (after === before) continue;
    // Not write(): a compressed copy of the source, which the app has of its own, is right again.
    writeFileSync(join(dir, path), after);
    dropStaleCopies(dir, [path]);
  }

  // Only the folders the list names: the app may have a folder v of its own now.
  const v = join(dir, "v");
  for (const version of versions) removeFolder(join(v, version));
  if (existsSync(v) && readdirSync(v).length === 0) removeFolder(v);
  rmSync(join(dir, RECOVER_FILE), { force: true });
  // Last: if something fails, the next publish does all of this again.
  rmSync(join(dir, LIST_FILE), { force: true });
  console.log("NetWasm.UI versions: versioned files are off now, so the ones of the last publish are removed.");
}

// The version: a hash of the paths and contents of the versioned files and of the page, so any change makes a new one, and
// the same input the same one.
function hash(dir, versioned, page) {
  const entries = [...versioned].map(([path, content]) => [path, content ?? readFileSync(join(dir, path))]);
  for (const path of filesIn(join(dir, "browser"))) {
    // A server's publish adds compressed copies afterwards: they are the same files.
    if (!/\.(br|gz)$/.test(path)) entries.push([`browser/${path}`, readFileSync(join(dir, "browser", path))]);
  }
  entries.push(["", page]);
  entries.sort((x, y) => (x[0] < y[0] ? -1 : x[0] > y[0] ? 1 : 0));
  const total = createHash("sha256");
  for (const [path, content] of entries) total.update(`${createHash("sha256").update(content).digest("hex")} ${path}\n`);
  return total.digest("hex").slice(0, 16);
}

// In the page and not in the version's folder: publishing the same files with another name must not change that folder.
function addMeta(html, name, content, what) {
  const meta = `<meta name="${name}" content="${content}">`;
  const at = html.search(/<\/head\s*>/i);
  if (at < 0) warn("a page has no </head>, so it can't carry " + what + ".");
  return at < 0 ? html : html.slice(0, at) + meta + html.slice(at);
}

// The script that reloads an outdated page (recover.js), before the page's first script from the version's folder: it must
// listen before that one can fail.
function addRecovery(html, first, root, folder, version) {
  const src = sameStyle(first.ref, root, folder, { path: RECOVER_FILE, suffix: "" });
  const block = `<!--nwui:recover--><script src="${src}" data-version="${version}"></script><!--/nwui:recover-->`;
  let at = -1;
  for (const m of html.matchAll(TAGS)) {
    if (m[1] !== undefined && (m[1] + m[2]).includes(`v/${version}/`)) { at = m.index; break; }
  }
  return at < 0 ? html : html.slice(0, at) + block + html.slice(at);
}

// ---- publish only the project's files ----

// Puts the last publish together again in a new folder as it was before its files got a version, with the project's files
// as they are now, and publishes that. So the versions, the kept ones and a rollback work as for any other publish. The
// pages stay as they were: publishing changed them (preloads, prerendering), and their content belongs to the app.
function publishFiles(a, dir) {
  const previous = resolve(text(a.previous) || ".");
  checkSeparate(dir, previous);
  const list = readList(previous);
  if (list === null) throw new PublishError(`'${previous}' has no ${LIST_FILE}, so it isn't an app published with versioned files.`);
  if (existsSync(dir) && readdirSync(dir).length > 0) throw new PublishError(`the publish folder '${dir}' is not empty. Use a new one.`);
  // By place, so a file listed twice is put there once. One without a place is part of the app's JavaScript.
  const files = new Map();
  const published = statSync(join(previous, LIST_FILE)).mtimeMs;
  const modules = [];
  for (const line of readFileSync(a.files, "utf8").replace(/^\uFEFF/, "").split(/\r?\n/)) {
    const at = line.indexOf("|");
    if (at < 0) continue;
    if (at === line.length - 1) {
      const module = line.slice(0, at);
      if (existsSync(module) && statSync(module).mtimeMs > published) modules.push(basename(module));
      continue;
    }
    const to = posix.normalize(line.slice(at + 1).replace(/\\/g, "/"));
    if (to.startsWith("../") || resolve(dir, to) === resolve(to)) throw new PublishError(`'${to}' is outside the publish folder.`);
    if (to.startsWith("v/") && to !== "v/" + NOT_FOUND) throw new PublishError(`the app has a folder 'v' of its own (${to}). Versioned files use that folder: rename yours.`);
    if (!to.startsWith("browser/") && (!isPage(to) || to === "v/" + NOT_FOUND)) files.set(to, line.slice(0, at));
  }

  const current = join(previous, "v", list.current);
  try {
    const versions = join(previous, "v");
    copyFolder(previous, dir, from => from === versions);
    if (existsSync(join(versions, NOT_FOUND))) copyFolder(versions, join(dir, "v"), from => basename(from) !== NOT_FOUND);
    copyFolder(join(current, "browser"), join(dir, "browser"));
    const changed = [];
    for (const [to, from] of files) {
      const file = join(dir, to);
      const now = readFileSync(from);
      if (existsSync(file)) {
        const before = readFileSync(file);
        if (before.equals(now) || (isScript(to) && unversioned(before.toString("utf8")) === now.toString("utf8"))) continue;
      }
      write(file, now);
      changed.push(to);
    }

    // From the last publish too: it belongs to the app that is there.
    const hydrate = join(current, HYDRATE_FILE);
    publish({ ...a, from: list.current, hydrate: false, hydrateScript: existsSync(hydrate) ? readFileSync(hydrate, "utf8") : "" }, dir);
    console.log(changed.length === 0 ? "NetWasm.UI versions: no file changed." : `NetWasm.UI versions: changed ${changed.join(", ")}.`);
    if (modules.length > 0) warn(`${modules.join(", ")} changed after the last publish. The app's JavaScript modules are part of the app, so that needs a normal publish.`);
  } catch (e) {
    // It was empty or not there, so all of it is from this run.
    removeFolder(dir);
    throw e;
  }
}

// ---- rollback ----

function rollback(a, dir) {
  const wanted = text(a.rollback);
  const list = readList(dir);
  if (list === null) throw new PublishError(`'${dir}' has no ${LIST_FILE}, so it isn't an app published with versioned files.`);
  if (wanted === list.current) throw new PublishError(`${wanted} is the current version already.`);
  const found = VERSION.test(wanted) ? list.kept.filter(k => k.version === wanted) : list.kept.filter(k => k.name !== "" && k.name === wanted);
  if (found.length > 1) throw new PublishError(`'${wanted}' is the name of ${found.map(k => k.version).join(" and ")}. Use one of those.`);
  const to = found[0]?.version;
  const pages = to && join(dir, "v", to, PAGES);
  if (!to || !existsSync(pages)) {
    throw new PublishError(`'${dir}' has no version '${wanted}' to go back to. It has: ${list.kept.map(label).join(", ") || "none"}.`);
  }

  const bad = `v/${list.current}/`;
  for (const path of filesIn(dir, generated)) {
    if (isPage(path)) { rmSync(join(dir, path)); continue; }
    if (!isScript(path)) continue;
    const source = readFileSync(join(dir, path), "utf8");
    if (source.includes(bad)) write(join(dir, path), source.replaceAll(bad, `v/${to}/`));
  }
  for (const path of filesIn(pages)) write(join(dir, path.slice(0, -PAGE_EXTENSION.length)), readFileSync(join(pages, path)));
  writeList(dir, to, found[0].name, list.kept.filter(k => k.version !== to));
  // Last: until here, a failure leaves a site that still works.
  removeFolder(join(dir, "v", list.current));
  console.log(`NetWasm.UI versions: ${label(found[0])} is the current version again, and ${label({ version: list.current, name: list.name })} is withdrawn. Deploy '${dir}' to put it online.`);
}

const args = parseArgs(process.argv.slice(2));
try {
  const dir = resolve(text(args.dir) || ".");
  if (args.rollback !== undefined) rollback(args, dir);
  else if (args.files !== undefined) publishFiles(args, dir);
  else if (args.off) turnOff(dir);
  else if (args.clean) cleanPages(args, dir);
  else publish(args, dir);
} catch (e) {
  if (!(e instanceof PublishError)) throw e;
  console.log(`NetWasm.UI versions error: ${e.message}`);
  process.exitCode = 1;
}
