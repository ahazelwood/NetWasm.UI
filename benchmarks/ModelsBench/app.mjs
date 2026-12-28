import { open } from "./browser/ModelsBench.mjs";

const app = await open();
app.start();
window.bench = {
  prepare: (name, n) => app.prepare(name, n),
  run: (name, n) => app.run(name, n),
  expected: name => app.expected(name),
  container: name => app.container(name),
};
window.__ready = performance.now();
