// File support for NetWasm.UI, the "nwui.files" module: which files an event brings, the table of files .NET names by
// id (NetWasm.UI.BrowserFile), and the walk of dropped folders. dom.mjs uses it when it is loaded.
//
// The build bundles a module only into apps whose code can reach one of its imports. This one's imports are keepFile
// and releaseFile, which .NET calls when it reads a file from an event (DomEvent.Files, which every file binder reads),
// so an app that never reads files doesn't carry this module and its events report no files. A page that loads it gets
// it plugged into dom.mjs at once (see the end of this file), before any event.

// The input flags of an event payload (see NetWasm.UI.DomEvent): the event has files; a dropped folder had more files
// than were read.
const IN_FILES = 4, IN_FILES_CUT = 8;

// The files an event brings: those of a file input (input, change), dropped ones (drop) or pasted ones (paste); null
// for an event that brings none. An empty list is still a list: a file input whose selection was cleared, or a drag
// of files that can't be read before the drop (dragenter, dragover, dragleave), so .NET knows files are coming.
const NO_FILES = [];
function eventFiles(e) {
  const t = e.target;
  switch (e.type) {
    case "input": case "change": return t?.type === "file" && t.files ? t.files : null;
    case "drop": return e.dataTransfer?.files?.length ? e.dataTransfer.files : null;
    case "paste": return e.clipboardData?.files?.length ? e.clipboardData.files : null;
    case "dragenter": case "dragover": case "dragleave": return carriesFiles(e) ? NO_FILES : null;
    default: return null;
  }
}

// Dropped folders are expanded into the files they hold. Their entries can only be taken while the drop event runs;
// reading them is asynchronous, so a drop that holds a folder is delivered to .NET once the walk is done (see
// dom.mjs' sendEvent). MAX_DROPPED_FILES stops a dropped home folder from freezing the tab: the walk stops there,
// unless the drop zone's element sets its own limit in its nwuiMaxFiles property (FileEvents.OnDropFiles' maxFiles).
const MAX_DROPPED_FILES = 10000;
// The path of a dropped file inside what was dropped ("photos/2026/a.jpg"), set by the walk.
const DROP_PATH = Symbol("nwuiDropPath");

// The entries of a drop when it holds a folder, else null (a drop of files is read at once, from dataTransfer.files).
function folderEntries(dt) {
  const entries = [];
  for (const item of dt?.items ?? []) {
    const entry = item.kind === "file" && item.webkitGetAsEntry?.();
    if (entry) entries.push(entry);
  }
  return entries.some(entry => entry.isDirectory) ? entries : null;
}

// Every file under the entries, depth first, in the order the browser lists them, each with its DROP_PATH. A file or
// folder that can't be read is skipped. Empty folders give nothing. The list's `cut` is true when the walk stopped at
// `max` with more files left.
async function walkEntries(entries, max) {
  const files = [];
  files.cut = false;
  const visit = async (entry, prefix) => {
    if (files.length >= max) { files.cut = true; return; }
    if (entry.isFile) {
      const file = await new Promise(resolve => entry.file(resolve, () => resolve(null)));
      if (file) {
        file[DROP_PATH] = prefix + file.name;
        files.push(file);
      }
    } else if (entry.isDirectory) {
      // readEntries hands back a folder's entries in batches; an empty batch means the folder is done.
      const reader = entry.createReader();
      for (;;) {
        const batch = await new Promise(resolve => reader.readEntries(resolve, () => resolve([])));
        if (batch.length === 0) break;
        for (const child of batch) {
          await visit(child, prefix + entry.name + "/");
          if (files.cut) return;
        }
      }
    }
  };
  for (const entry of entries) await visit(entry, "");
  return files;
}

// A file's path inside what was picked or dropped: the walk's path, a folder picker's webkitRelativePath, else its name.
function relativePath(f) {
  return f[DROP_PATH] || f.webkitRelativePath || f.name || "";
}

// True while files are dragged (dragenter, dragover, drop: the files themselves can't be read before the drop) or
// pasted.
function carriesFiles(e) {
  if (e.type === "paste") return (e.clipboardData?.files?.length ?? 0) > 0;
  const types = e.dataTransfer?.types;
  return !!types && Array.prototype.includes.call(types, "Files");
}

// The files .NET names by id. An event holds its files while .NET handles it, which dom.mjs does in the task the event
// runs in (or that a dropped folder's walk ends in); .NET keeps the ones it reads (keepFile, one reference per
// BrowserFile) and releases each later (releaseFile, when the scope that read it is disposed). A file no handler read
// is dropped once that task is over. The same File keeps its id while it is held, however many events report it
// (input then change).
/** @type {Map<number, { file: File, refs: number }>} */
const files = new Map();
/** @type {WeakMap<File, number>} */
const fileIds = new WeakMap();
let nextFileId = 1;

function fileId(file) {
  let id = fileIds.get(file);
  if (id === undefined) {
    id = nextFileId++;
    fileIds.set(file, id);
    files.set(id, { file, refs: 0 });
  }
  return id;
}

// Adds `by` (1 or -1) to the references of each file; a file with none left is forgotten.
function hold(ids, by) {
  for (const id of ids) {
    const entry = files.get(id);
    if (entry && (entry.refs += by) <= 0) {
      files.delete(id);
      fileIds.delete(entry.file);
    }
  }
}

// The walk of each drop that holds a folder, shared by every listener the drop reaches (null: no folder), and the
// files it found once it is done.
const walks = new WeakMap();
const walked = new WeakMap();

globalThis[Symbol.for("nwui.files")] = {
  // For dom.mjs' FLAG_PREVENT_DEFAULT_FILES.
  carries: carriesFiles,

  // The files part of an event's payload, or null when the event brings none: the input flags to add and the fields
  // to append (in dom.mjs' encodeRecord form: u32 count, then per file i32 id, f64 size, f64 lastModified, str name,
  // str type, str relativePath). A drop that held a folder reports the files its walk found; none at all reports no
  // files.
  report(e) {
    const found = walked.get(e);
    const list = found ? (found.length ? found : null) : eventFiles(e);
    if (!list) return null;
    const fields = [list.length], ids = [];
    for (const f of list) {
      const id = fileId(f);
      ids.push(id);
      // A file without a date reports NaN, which .NET reads as "no date".
      fields.push(id, { f64: f.size ?? 0 }, { f64: typeof f.lastModified === "number" ? f.lastModified : NaN },
        f.name ?? "", f.type ?? "", relativePath(f));
    }
    // The event holds its files until the task it is handled in is over.
    hold(ids, 1);
    setTimeout(() => hold(ids, -1));
    return { flags: found?.cut ? IN_FILES | IN_FILES_CUT : IN_FILES, fields };
  },

  // The walk of a drop's folders (a promise of their files), or null for a drop without folders. Entries can only be
  // taken while the drop event runs, so the first listener the drop reaches starts it, and that listener's element
  // sets the limit.
  walk(e, scope) {
    let walk = walks.get(e);
    if (walk === undefined) {
      const entries = folderEntries(e.dataTransfer);
      const max = +scope?.nwuiMaxFiles || MAX_DROPPED_FILES;
      walk = entries ? walkEntries(entries, max).then(files => { walked.set(e, files); }) : null;
      walks.set(e, walk);
    }
    return walk;
  },
};

/** .NET read the file from an event, which holds its files only while it is handled: keep it (one reference). */
export function keepFile(id) { hold([id], 1); }

/** .NET let the file go (BrowserFile.Release, or the scope that read it was disposed): drop one reference. */
export function releaseFile(id) { hold([id], -1); }

/** The File behind a NetWasm.UI.BrowserFile id, while .NET holds it; null once released. For an app's own JSImports. */
export function fileById(id) { return files.get(id)?.file ?? null; }
