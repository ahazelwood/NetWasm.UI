import { open } from "/browser/Realtime.Client.mjs";

const app = await open();
app.start();
document.documentElement.dataset.ready = "true";