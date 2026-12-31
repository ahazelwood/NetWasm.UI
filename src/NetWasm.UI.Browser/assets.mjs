// Where the app's files are, for NetWasm.UI: the "nwui.assets" module (NetWasm.UI.Dom.IAssetHost), behind Html.Asset and ~/ in
// templates.
//
// Only those reach this module's imports, so the build bundles it into apps that use one, and no other app carries it.
// AssetUrls.cs has the same rules for a server render; AssetUrlTests runs the same cases on both.

let site;

// The path the app is served under, and in an app with versioned files what publishing wrote in the page (build/versions.mjs):
// the version's folder and the files the app listed. The page's <base> says the path, or else this module's own URL.
function findSite() {
  // prerender.mjs knows them: there this module's URL is a file's.
  if (globalThis.nwuiPrerender) return globalThis.nwuiPrerender.assets ?? "/";
  const path = document.querySelector("base[href]") ? new URL(".", document.baseURI).pathname
    : /^(.*?\/)(?:v\/[0-9a-f]{16}\/)?browser\/[^/]*$/.exec(new URL(import.meta.url).pathname)?.[1] ?? "/";
  // Two slashes at the start would name another host.
  return path.replace(/^\/+/, "/") + " " + (document.querySelector('meta[name="nwui-files"]')?.content ?? "");
}

export function asset(path) {
  site ??= findSite().split(" ");
  const [root, folder, ...listed] = site;
  // After the root's slash, a browser takes another slash, also one behind spaces, for the start of a host's name.
  path = path.replace(/^(?:~\/)?[/\\\0-\x20]*/, "");
  // Publishing leaves a page at its own address, which people keep.
  const versioned = listed.some(f => f && path.startsWith(f) && /^([/?#]|$)/.test(path.slice(f.length)))
    && !/^[^?#]*\.html?([?#]|$)/i.test(path);
  return root + (versioned ? folder : "") + path;
}

// The addresses in a srcset that start with ~/. As a browser reads it: an address ends at a space, without the commas at its
// end. If it has none there, a description follows, up to the next comma. One pass, and not one pattern for all of it, which
// takes the square of the time for many commas.
export function assetSet(set) {
  const address = /([\0-\x20,]*)([^\0-\x20]*)/y, description = /[^,]*/y;
  let result = "";
  for (let at = 0; at < set.length;) {
    address.lastIndex = at;
    const [all, before, word] = address.exec(set);
    at += all.length;
    let end = word.length;
    while (end > 0 && word[end - 1] === ",") end--;
    const url = word.slice(0, end);
    result += before + (url.startsWith("~/") ? asset(url) : url) + word.slice(end);
    if (end === word.length) {
      description.lastIndex = at;
      const [rest] = description.exec(set);
      result += rest;
      at += rest.length;
    }
  }
  return result;
}
