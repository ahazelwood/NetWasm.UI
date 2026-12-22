// NetWasm.UI realtime ("nwui.realtime"): the app's one EventSource, and the POST of a client publish. The browser
// reconnects a dropped stream itself; when it gives up (an error status, a failed request), the stream is reopened
// after 1 s, 2 s, 4 s … up to 30 s. Every (re)connect starts with an "nwui-hello" event that carries the connection ID.
let source = null;
let url = null;
let dispatch = null;
let timer = 0;
let delay = 1000;
let connection = "";

function open() {
  if (url === null || typeof EventSource === "undefined") return;
  const s = new EventSource(url);
  source = s;
  s.addEventListener("nwui-hello", e => {
    delay = 1000;
    connection = e.data;
    dispatch?.("@" + e.data);
  });
  s.onmessage = e => dispatch?.(e.data);
  s.onerror = () => {
    if (s.readyState !== 2 || source !== s) return;
    source = null;
    timer = setTimeout(() => { timer = 0; open(); }, delay);
    delay = Math.min(delay * 2, 30000);
  };
}

function close() {
  clearTimeout(timer);
  timer = 0;
  source?.close();
  source = null;
  connection = "";
}

export function subscribe(fn) {
  dispatch = fn;
  return { dispose() { if (dispatch === fn) dispatch = null; } };
}

export function connect(u) {
  close();
  url = u;
  delay = 1000;
  open();
}

export function disconnect() {
  close();
  url = null;
}

export async function publish(u, type, event, to, body) {
  const headers = { "Content-Type": type, "NwUi-Realtime": event, "NwUi-Realtime-To": to };
  if (connection) headers["NwUi-Realtime-Connection"] = connection;
  const r = await fetch(u, { method: "POST", headers, body, credentials: "same-origin" });
  return r.status;
}
