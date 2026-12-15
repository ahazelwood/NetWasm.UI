import { open } from "/browser/AppBuilder.mjs";

const app = await open();
app.start();
// For the browser tests: stop the app and start a new one in the same Wasm instance.
globalThis.nwuiApp = app;
