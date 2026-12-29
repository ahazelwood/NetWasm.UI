// The browser's side of the darkroom: opening, showing and saving photos. The editing is C#.

// The most pixels a photo is opened with. More would use hundreds of megabytes, and phones close the page.
const MAX_PIXELS = 12_000_000;

// The open photo at three sizes: 0 as opened, for saving; 1 for the screen; 2 for the looks.
const LONGEST = [Infinity, 1800, 240];
let sizes = [];
// Photos can finish loading in another order than they were asked for: the one asked for last wins.
let asked = 0;
let shown = 0;

function scaled(source, width, height) {
  const canvas = new OffscreenCanvas(Math.max(1, Math.round(width)), Math.max(1, Math.round(height)));
  const context = canvas.getContext("2d", { willReadFrequently: true });
  // A see-through photo would show the page behind it and be saved as black.
  context.fillStyle = "#fff";
  context.fillRect(0, 0, canvas.width, canvas.height);
  context.imageSmoothingQuality = "high";
  context.drawImage(source, 0, 0, canvas.width, canvas.height);
  return canvas;
}

async function load(blob, mine) {
  const image = await createImageBitmap(blob);
  try {
    if (mine < shown) return false;
    shown = mine;
    const fit = Math.min(1, Math.sqrt(MAX_PIXELS / (image.width * image.height)));
    const full = scaled(image, image.width * fit, image.height * fit);
    sizes = LONGEST.map((longest, i) => {
      const part = Math.min(1, longest / Math.max(full.width, full.height));
      return i === 0 ? full : scaled(full, full.width * part, full.height * part);
    });
    return true;
  } finally {
    image.close();
  }
}

/** Opens a photo from the site. False when the user has opened another one meanwhile. */
export async function openUrl(url) {
  const mine = ++asked;
  const response = await fetch(new URL(url, document.baseURI));
  if (!response.ok) throw new Error("The photo could not be loaded: " + response.status);
  return load(await response.blob(), mine);
}

const picker = Object.assign(document.createElement("input"), { type: "file", accept: "image/*" });
export function pick() { picker.value = ""; picker.click(); }

/** Opens photos that are picked, dropped or pasted, then calls `done` with the file's name, or "" if it is no photo. */
export function onPhoto(done) {
  const take = async file => {
    if (!file) return;
    let name = "";
    try {
      if (!await load(file, ++asked)) return;
      name = file.name || "photo";
    } catch { /* not an image the browser can read: done("") tells the user */ }
    done(name);
  };
  const stop = new AbortController();
  const on = (target, type, handler) => target.addEventListener(type, handler, { signal: stop.signal });
  on(picker, "change", () => take(picker.files[0]));
  // Without this the browser leaves the page to show the dropped file.
  on(document, "dragover", e => { if (e.dataTransfer.types.includes("Files")) e.preventDefault(); });
  on(document, "drop", e => { if (e.dataTransfer.files.length) { e.preventDefault(); take(e.dataTransfer.files[0]); } });
  on(document, "paste", e => take(e.clipboardData?.files[0]));
  return { dispose() { stop.abort(); } };
}

export const width = size => sizes[size]?.width ?? 0;
export const height = size => sizes[size]?.height ?? 0;

/** The pixels of some rows of the photo, four bytes each. */
export function pixels(size, row, rows) {
  const canvas = sizes[size];
  const data = canvas.getContext("2d", { willReadFrequently: true }).getImageData(0, row, canvas.width, rows).data;
  return new Uint8Array(data.buffer);
}

/** Draws edited rows on the page's canvas `id`, which becomes as large as the photo at that size. */
export function draw(id, size, row, bytes) {
  const canvas = document.getElementById(id);
  if (!canvas) return;
  put(fitted(canvas, size), row, bytes);
}

/** Draws the photo without edits. */
export function drawOriginal(id, size) {
  const canvas = document.getElementById(id);
  if (canvas) fitted(canvas, size).getContext("2d").drawImage(sizes[size], 0, 0);
}

function fitted(canvas, size) {
  // Setting a size clears the canvas, also when it is the same one.
  if (canvas.width !== width(size) || canvas.height !== height(size)) {
    canvas.width = width(size);
    canvas.height = height(size);
  }
  return canvas;
}

function put(canvas, row, bytes) {
  // A copy: the bytes may be a view of the module's memory, which can move.
  canvas.getContext("2d").putImageData(new ImageData(new Uint8ClampedArray(bytes), canvas.width), 0, row);
}

let result;
export function beginSave() { result = new OffscreenCanvas(width(0), height(0)); }
export function addToSave(row, bytes) { if (result) put(result, row, bytes); }
export function cancelSave() { result = undefined; }

export async function endSave(name) {
  const blob = await result.convertToBlob({ type: "image/jpeg", quality: 0.92 });
  result = undefined;
  const link = Object.assign(document.createElement("a"), { href: URL.createObjectURL(blob), download: name });
  link.click();
  // The browser reads the link after this function returns.
  setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
}
