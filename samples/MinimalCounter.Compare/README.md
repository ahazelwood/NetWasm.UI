# The same counter in each framework

One button that reads `Count is 0` and adds one on each click: the counter of Vite's official starter templates, without
their logos, headings and CSS. Every version has the same markup, `<button type="button" class="counter">`, mounted in
`#app`. The package versions are those of Vite's templates on 2026-12-29.

What makes the comparison fair:

- Production builds with each framework's own defaults. React has no StrictMode, which only does work in development.
- Counted: every script, Wasm and data file the browser fetches to show the button and answer a click, raw and Brotli 11.
  Read from the network log of a real page load, not from the publish folder, so unused files don't count.
- Not counted: `index.html`, and no version has CSS, images or fonts.
- Checked in a browser: the button's HTML is the same in all of them before and after a click.
- NetWasm.UI and Blazor bring a .NET runtime and class library. That is part of what the page needs, so it counts.
  NetWasm.UI's `Empty` step shows how much of it is there before any UI.
