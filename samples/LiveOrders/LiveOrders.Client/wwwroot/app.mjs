import { open } from "/browser/LiveOrders.Client.mjs";

const app = await open();
app.start();
document.documentElement.dataset.ready = "true";
