import { open } from "./browser/Darkroom.mjs";

const app = await open();
app.start();
document.body.dataset.ready = "true";
