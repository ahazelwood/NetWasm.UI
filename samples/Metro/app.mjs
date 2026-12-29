import { open } from "./browser/Metro.mjs";

const app = await open();
app.start();
document.body.dataset.ready = "true";
