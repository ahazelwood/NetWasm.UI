// Relative to this file, so the app also works under a base path (<base href> in index.html).
import { open } from "./browser/NwUiApp.Client.mjs";

const app = await open();
app.start();
document.documentElement.dataset.ready = "true";
