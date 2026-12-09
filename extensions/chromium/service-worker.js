const HOST_URL = "ws://127.0.0.1:17162/media";
const POLL_INTERVAL_MS = 1500;
const MAX_MEDIA_TABS = 100;

let socket = null;
let clientId = null;
let setupToken = "";
let cachedTabs = [];
let pollTimer = null;
let reconnectTimer = null;
let pollRunning = false;

async function loadSettings() {
  const settings = await chrome.storage.local.get(["clientId", "token"]);
  clientId = settings.clientId || crypto.randomUUID();
  setupToken = settings.token || "";
  if (!settings.clientId) await chrome.storage.local.set({ clientId });
}

async function connectHost() {
  if (!clientId) await loadSettings();
  if (!setupToken) return;
  if (socket && (socket.readyState === WebSocket.OPEN || socket.readyState === WebSocket.CONNECTING)) return;

  try {
    const connection = new WebSocket(HOST_URL);
    socket = connection;
    connection.addEventListener("open", () => {
      if (socket !== connection) return;
      connection.send(JSON.stringify({ type: "hello", clientId, token: setupToken }));
      void publishState();
    });
    connection.addEventListener("message", event => {
      if (socket !== connection) return;
      void handleHostMessage(event.data);
    });
    connection.addEventListener("close", () => {
      if (socket === connection) socket = null;
      scheduleReconnect();
    });
    connection.addEventListener("error", () => connection.close());
    if (!pollTimer) pollTimer = setInterval(() => void publishState(), POLL_INTERVAL_MS);
  } catch {
    scheduleReconnect();
  }
}

function scheduleReconnect() {
  if (reconnectTimer) return;
  reconnectTimer = setTimeout(() => {
    reconnectTimer = null;
    void connectHost();
  }, 2000);
}

async function publishState() {
  if (pollRunning) return;
  pollRunning = true;
  try {
    const tabs = await chrome.tabs.query({});
    const mediaTabs = tabs.filter(tab => tab.id != null && /^https?:/i.test(tab.url || "")).slice(0, MAX_MEDIA_TABS);
    const states = await Promise.all(mediaTabs.map(async tab => {
      try {
        const result = await chrome.scripting.executeScript({
          target: { tabId: tab.id },
          world: "MAIN",
          func: readPageMedia
        });
        const state = result?.[0]?.result;
        return state && state.hasMedia ? { tabId: tab.id, ...state } : null;
      } catch {
        return null;
      }
    }));
    cachedTabs = states.filter(Boolean);

    if (socket?.readyState === WebSocket.OPEN) {
      socket.send(JSON.stringify({ type: "state", clientId, tabs: cachedTabs }));
    }
  } catch {
    // Tabs can close or navigate during injection. The next poll will refresh the snapshot.
  } finally {
    pollRunning = false;
  }
}

function readPageMedia() {
  const elements = Array.from(document.querySelectorAll("audio, video"));
  const usable = elements.filter(media => Number.isFinite(media.duration) || media.readyState > 0);
  const current = usable.find(media => !media.paused && !media.ended) || usable[0] || null;
  const metadata = navigator.mediaSession?.metadata;
  const title = metadata?.title || current?.getAttribute("title") || document.title || "";
  const hasMedia = Boolean(current || metadata?.title);

  return {
    host: location.hostname || "Browser",
    title: String(title).slice(0, 256),
    artist: String(metadata?.artist || "").slice(0, 160),
    album: String(metadata?.album || "").slice(0, 160),
    positionMs: current && Number.isFinite(current.currentTime) ? Math.max(0, Math.floor(current.currentTime * 1000)) : 0,
    durationMs: current && Number.isFinite(current.duration) ? Math.max(0, Math.floor(current.duration * 1000)) : 0,
    playing: Boolean(current && !current.paused && !current.ended),
    hasMedia
  };
}

async function handleHostMessage(raw) {
  let message;
  try { message = JSON.parse(raw); } catch { return; }
  if (message.type !== "command" || !Number.isInteger(message.tabId) || typeof message.action !== "string") return;
  try {
    await chrome.scripting.executeScript({
      target: { tabId: message.tabId },
      world: "MAIN",
      func: runPageMediaCommand,
      args: [message.action, message.value]
    });
    await publishState();
  } catch {
    // The browser may have closed the target tab; the next state snapshot removes it.
  }
}

function runPageMediaCommand(action, value) {
  const media = Array.from(document.querySelectorAll("audio, video"));
  const current = media.find(item => !item.paused && !item.ended) || media.find(item => item.readyState > 0) || media[0];
  const seekTo = milliseconds => {
    if (!current || !Number.isFinite(current.duration)) return false;
    current.currentTime = Math.max(0, Math.min(current.duration, milliseconds / 1000));
    return true;
  };

  if (action === "play") { if (current) void current.play(); return; }
  if (action === "pause") { if (current) current.pause(); return; }
  if (action === "toggle") { if (current) current.paused ? void current.play() : current.pause(); return; }
  if (action === "stop") { if (current) { current.pause(); seekTo(0); } return; }
  if (action === "seek") { seekTo(Number(value)); return; }
  if (action === "seekby") { if (current) seekTo((current.currentTime * 1000) + Number(value)); return; }

  if (action === "next" || action === "previous") {
    const selectors = action === "next"
      ? [".ytp-next-button", "[data-testid='control-button-skip-forward']", ".skipControl__next", "button[aria-label*='Next']"]
      : [".ytp-prev-button", "[data-testid='control-button-skip-back']", ".skipControl__previous", "button[aria-label*='Previous']"];
    for (const selector of selectors) {
      const button = document.querySelector(selector);
      if (button && !button.disabled) { button.click(); return; }
    }
  }
}

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (message?.type === "getState") {
    sendResponse({ tabs: cachedTabs, connected: socket?.readyState === WebSocket.OPEN, configured: Boolean(setupToken) });
    return false;
  }
  if (message?.type === "setToken") {
    void chrome.storage.local.set({ token: message.token || "" }).then(async () => {
      setupToken = message.token || "";
      if (socket) socket.close();
      if (reconnectTimer) { clearTimeout(reconnectTimer); reconnectTimer = null; }
      if (setupToken) await connectHost();
      sendResponse({ ok: true });
    });
    return true;
  }
  if (message?.type === "refresh") {
    void publishState().then(() => sendResponse({ tabs: cachedTabs, connected: socket?.readyState === WebSocket.OPEN }));
    return true;
  }
});

chrome.tabs.onActivated.addListener(() => void publishState());
chrome.tabs.onUpdated.addListener((_tabId, change) => { if (change.status === "complete") void publishState(); });
chrome.tabs.onRemoved.addListener(() => void publishState());
chrome.runtime.onInstalled.addListener(() => { void loadSettings().then(connectHost); });
chrome.runtime.onStartup.addListener(() => { void loadSettings().then(connectHost); });

void loadSettings().then(connectHost);
