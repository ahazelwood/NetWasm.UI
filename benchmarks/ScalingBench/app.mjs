import { open } from "/browser/ScalingBench.mjs";

const app = await open();
const $ = selector => document.querySelector(selector);
const check = (ok, what) => { if (!ok) throw new Error(what); };

// The time app.start() takes: on a page rendered on the server, that is the hydration. Checked by the first row being
// the server's node still, and by its button working.
const rendered = $("#rows")?.firstElementChild;
const starting = performance.now();
app.start();
const started = performance.now() - starting;

const settle = () => new Promise(resolve => setTimeout(resolve, 20));

// Microseconds of act(), which the app handles before it returns: script alone, then with style and layout.
const time = async (runs, prepare, act, done) => {
  const script = [], total = [];
  for (let i = 0; i < runs; i++) {
    prepare(i);
    document.body.offsetHeight;
    await settle();
    const t0 = performance.now();
    act(i);
    const t1 = performance.now();
    document.body.offsetHeight;
    const t2 = performance.now();
    done(i);
    script.push((t1 - t0) * 1000);
    total.push((t2 - t0) * 1000);
  }
  return { script, total };
};

window.bench = {
  cases: (filter, runs) => app.cases(filter, runs),

  // On /text: a character typed into a text area that already holds `size`.
  typing: (runs, size) => {
    const area = $("textarea");
    const text = "lorem ipsum ".repeat(size / 12 + 1).slice(0, size);
    return time(runs, i => { area.value = text + "x".repeat(i + 1); },
      () => area.dispatchEvent(new InputEvent("input", { bubbles: true })),
      i => check($("#length").textContent === String(size + i + 1), "the typed text isn't in the signal"));
  },

  // On /: the arrow key in an open command menu.
  arrow: async (runs, size) => {
    app.showMenu(size);
    const input = $("input[role=combobox]");
    const active = () => input.getAttribute("aria-activedescendant");
    let before;
    const times = await time(runs, () => { before = active(); },
      () => input.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true, cancelable: true })),
      () => check(active() && active() !== before, "the arrow key didn't move"));
    app.showMenu(0);
    return times;
  },

  // From the start page to a page of rows, by its link, and back.
  navigate: (runs, size) => time(runs, () => $("#to-start").click(), () => $("#to-" + size).click(),
    () => check($("#rows")?.childElementCount === size, "the page doesn't show its rows")),
  leave: (runs, size) => time(runs, () => $("#to-" + size).click(), () => $("#to-start").click(),
    () => check(!$("#rows"), "the page still shows its rows")),

  hydration: () => {
    check(rendered?.isConnected && $("#rows").firstElementChild === rendered, "the server's rows were replaced");
    rendered.querySelector("button").click();
    check($("#picked").textContent === "0", "the hydrated row doesn't work");
    return started * 1000;
  },
};
window.__ready = true;
