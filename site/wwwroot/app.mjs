// Loads the client (browser/Site.mjs) and hydrates the islands the site generator rendered into this page: every
// element with data-island. site.js imports this module too, to mount search on demand.
import { open } from "/browser/Site.mjs";

const app = await open();

export function start(island, selector) {
  app.start(island, selector);
}

export function openSearch() {
  app.openSearch();
}

for (const el of document.querySelectorAll("[data-island]")) {
  start(el.dataset.island, "#" + el.id);
}
document.documentElement.dataset.ready = "true";
