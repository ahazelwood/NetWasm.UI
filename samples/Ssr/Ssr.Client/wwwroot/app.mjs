import { open } from "/browser/Ssr.Client.mjs";

const app = await open();
app.start();
document.documentElement.dataset.ready = "true";
