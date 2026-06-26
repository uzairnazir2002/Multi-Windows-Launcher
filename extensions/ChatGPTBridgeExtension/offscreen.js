// offscreen.js
//
// Holds the WebSocket connection (MV3 SW may suspend, offscreen won't like the SW).
// For every WS request, we forward to background.js via chrome.runtime.sendMessage,
// then send the reply back over WS.

const WS_URL = "ws://127.0.0.1:9001/ws/";

let ws = null;
let reconnectTimer = null;
let reconnectDelayMs = 500;
let pingTimer = null;

function log(...args) {
  console.log("[Offscreen]", ...args);
}

function clearReconnect() {
  if (reconnectTimer) {
    clearTimeout(reconnectTimer);
    reconnectTimer = null;
  }
}

function clearPing() {
  if (pingTimer) {
    clearInterval(pingTimer);
    pingTimer = null;
  }
}

function scheduleReconnect() {
  clearReconnect();
  clearPing();

  reconnectTimer = setTimeout(() => {
    reconnectTimer = null;
    ensureWs();
  }, reconnectDelayMs);

  reconnectDelayMs = Math.min(8000, Math.floor(reconnectDelayMs * 1.6));
}

function safeSend(obj) {
  try {
    if (ws && ws.readyState === WebSocket.OPEN) {
      ws.send(JSON.stringify(obj));
    }
  } catch {
    // ignore
  }
}

async function forwardToServiceWorker(msg) {
  // SW does the privileged chrome.* work, then returns a reply we send back over WS.
  try {
    const res = await chrome.runtime.sendMessage({ type: "UA_WS_REQUEST", msg });
    if (!res || !res.ok || !res.reply) return null;
    return res.reply;
  } catch (e) {
    log("forwardToServiceWorker error:", e);
    return null;
  }
}

async function handleIncomingWsMessage(raw) {
  let msg = null;
  try {
    msg = JSON.parse(raw);
  } catch {
    return;
  }

  // Only handle UserAgent requests which should include requestId
  if (!msg || msg.from !== "useragent" || !msg.requestId || !msg.cmd) return;

  const reply = await forwardToServiceWorker(msg);
  if (!reply) return;

  safeSend({
    from: "chrome-extension",
    cmd: reply.cmdResult,
    requestId: reply.requestId,
    data: reply.data
  });
}

function ensureWs() {
  try {
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) return;

    log("Connecting WS...", WS_URL);
    ws = new WebSocket(WS_URL);

    ws.onopen = () => {
      reconnectDelayMs = 500;
      log("WS connected:", WS_URL);
      safeSend({ from: "chrome-extension", cmd: "hello" });

      // Ping keeps the TCP connection active
      clearPing();
      pingTimer = setInterval(() => {
        safeSend({ from: "chrome-extension", cmd: "ping" });
      }, 25000);
    };

    ws.onmessage = async (ev) => {
      await handleIncomingWsMessage(ev.data);
    };

    ws.onerror = (e) => {
      log("WS error:", e);
    };

    ws.onclose = () => {
      log("WS closed");
      ws = null;
      scheduleReconnect();
    };
  } catch (e) {
    log("ensureWs exception:", e);
    scheduleReconnect();
  }
}

ensureWs();
