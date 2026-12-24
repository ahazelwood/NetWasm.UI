// Every page loads this small module. It copies code blocks and opens search: Ctrl+K, Cmd+K, "/" or the search
// button loads the client (app.mjs, the site generator puts its hashed name here) and mounts the search island once.
// Without JavaScript the search button is a link to a web search of the site.

let search;

function openSearch() {
  search ??= import("/assets/app.mjs").then((app) => {
    app.start("search", "#search-root");
    return app;
  });
  search.then((app) => {
    app.openSearch();
    requestAnimationFrame(() => document.getElementById("search-input")?.focus());
  });
}

function typing(target) {
  return target instanceof HTMLElement &&
    (target.isContentEditable || target.closest("input, textarea, select") !== null);
}

document.addEventListener("keydown", (e) => {
  if ((e.key === "k" || e.key === "K") && (e.ctrlKey || e.metaKey) && !e.altKey) {
    e.preventDefault();
    openSearch();
  } else if (e.key === "/" && !e.ctrlKey && !e.metaKey && !e.altKey && !typing(e.target)) {
    e.preventDefault();
    openSearch();
  }
});

document.addEventListener("click", (e) => {
  if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || !(e.target instanceof Element)) return;
  if (e.target.closest("[data-search]") !== null) {
    e.preventDefault();
    openSearch();
    return;
  }

  // Copy buttons in the docs (an island's code blocks copy through the client).
  const button = e.target.closest("button.copy");
  if (button === null || button.closest("[data-island]") !== null) return;
  const code = button.closest(".code")?.querySelector("pre code");
  if (code == null) return;
  navigator.clipboard.writeText(code.textContent).then(() => {
    button.textContent = "Copied";
    button.classList.add("copied");
    setTimeout(() => {
      button.textContent = "Copy";
      button.classList.remove("copied");
    }, 1500);
  });
});

// Warm the client when the pointer heads for search, so it opens without waiting.
document.addEventListener("pointerover", (e) => {
  if (e.target instanceof Element && e.target.closest("[data-search]") !== null) {
    import("/assets/app.mjs").catch(() => {});
  }
}, { passive: true });
