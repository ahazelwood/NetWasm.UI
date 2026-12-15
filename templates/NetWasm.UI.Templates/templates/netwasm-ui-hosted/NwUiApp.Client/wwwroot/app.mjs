import { open } from "/browser/NwUiApp.Client.mjs";

const app = await open();
app.start(location.origin);
document.documentElement.dataset.ready = "true";
