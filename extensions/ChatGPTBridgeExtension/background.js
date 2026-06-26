// -- background.js --

const WS_URL = "ws://127.0.0.1:9001/ws/";
let ws = null;

// tabId → { emailId, openChatIds }
const pendingSearchByTabId = new Map();

// Track tabs that have already been processed (prevent re-search)
const completedSearchTabs = new Set();

// Track tab URLs for cleanup on close (tabId → { emailId, chatId })
const tabUrlInfo = new Map();

function log(...args) { console.log("[ExtBG]", ...args); }

function isChatUrl(url) {
  if (!url) return false;
  try {
    const u = new URL(url);
    const h = u.hostname.toLowerCase();
    return (
      h === "chatgpt.com" ||
      h.endsWith(".chatgpt.com") ||
      h === "chat.openai.com"
    );
  } catch {
    return false;
  }
}

function extractChatId(url) {
  try {
    const u = new URL(url);
    const parts = u.pathname.split("/");
    return parts[1] === "c" ? parts[2] : null;
  } catch {
    return null;
  }
}

// Extract emailId from URL parameter
function extractEmailId(url) {
  try {
    const u = new URL(url);
    return u.searchParams.get("oa_emailId") || null;
  } catch {
    return null;
  }
}

function withEmailParam(baseUrl, emailId) {
  try {
    const u = new URL(baseUrl || "https://chatgpt.com/");
    if (!isChatUrl(u.href)) return u.href;
    if (emailId) u.searchParams.set("oa_emailId", emailId);
    return u.toString();
  } catch {
    return emailId
      ? `https://chatgpt.com/?oa_emailId=${encodeURIComponent(emailId)}`
      : "https://chatgpt.com/";
  }
}

async function listWindows() {
  const wins = await chrome.windows.getAll({ populate: true });
  return wins.map((w) => ({
    windowId: w.id,
    hasChatGptTab: (w.tabs || []).some((t) => isChatUrl(t.url)),
    rect: {
      left: w.left ?? 0,
      top: w.top ?? 0,
      width: w.width ?? 0,
      height: w.height ?? 0,
    },
    state: w.state || "normal",
    focused: !!w.focused,
  }));
}

async function collectAllOpenChatIds() {
  const tabs = await chrome.tabs.query({});
  const ids = [];
  for (const t of tabs) {
    if (!isChatUrl(t.url)) continue;
    const id = extractChatId(t.url);
    if (id) ids.push(id);
  }
  return ids;
}

// Send message to C# User Agent via WebSocket
function sendToUserAgent(cmd, data) {
  if (!ws || ws.readyState !== WebSocket.OPEN) {
    log(`[sendToUserAgent] WebSocket not open, cannot send ${cmd}`);
    return false;
  }
  
  const message = JSON.stringify({
    from: "chrome-extension",
    cmd: cmd,
    data: data
  });
  
  log(`[sendToUserAgent] Sending: ${cmd}`, data);
  ws.send(message);
  return true;
}

function sendReply(cmd, requestId, data) {
  if (!ws || ws.readyState !== WebSocket.OPEN) return;
  ws.send(JSON.stringify({ from: "chrome-extension", cmd, requestId, data }));
}

async function handleUserAgent(msg) {
  const { cmd, requestId, data } = msg;
  if (!cmd || !requestId) return;

  if (cmd === "listChatGptWindows") {
    const list = await listWindows();
    sendReply("listChatGptWindows:result", requestId, list);
    return;
  }
  
  // List all open ChatGPT tabs with their chatIds AND emailIds
  if (cmd === "listOpenChatTabs") {
    const tabs = await chrome.tabs.query({});
    const chatTabs = [];
    
    for (const tab of tabs) {
      if (!isChatUrl(tab.url)) continue;
      
      const chatId = extractChatId(tab.url);
      const emailId = extractEmailId(tab.url);
      
      chatTabs.push({
        tabId: tab.id,
        windowId: tab.windowId,
        chatId: chatId,
        emailId: emailId,
        url: tab.url,
        title: tab.title
      });
      
      // Update our tracking map
      if (chatId || emailId) {
        tabUrlInfo.set(tab.id, { emailId, chatId });
      }
    }
    
    log(`[listOpenChatTabs] Found ${chatTabs.length} ChatGPT tabs`);
    sendReply("listOpenChatTabs:result", requestId, chatTabs);
    return;
  }

  if (cmd === "createChatGptWindow") {
    const emailId = data?.emailId || "";
    
    log(`[createWindow] Request for emailId: ${emailId}`);
    
    const url = withEmailParam("https://chatgpt.com/", emailId);

    const w = await chrome.windows.create({
      url,
      focused: false,
      state: "minimized",
    });

    const tabs = await chrome.tabs.query({ windowId: w.id });
    const chatTab = tabs.find((t) => isChatUrl(t.url)) || tabs[0];

    if (chatTab?.id && emailId) {
      const openChatIds = await collectAllOpenChatIds();
      pendingSearchByTabId.set(chatTab.id, { emailId, openChatIds });
      // Track this tab's emailId
      tabUrlInfo.set(chatTab.id, { emailId, chatId: null });
      log(`[createWindow] Pending search registered for tab ${chatTab.id}`);
    }

    sendReply("createChatGptWindow:result", requestId, {
      ok: true,
      windowId: w.id,
      tabId: chatTab?.id,
      rect: {
        left: w.left ?? 0,
        top: w.top ?? 0,
        width: w.width ?? 0,
        height: w.height ?? 0,
      },
      state: w.state,
    });
    return;
  }

  if (cmd === "openChatGptTabInWindow") {
    const windowId = data?.windowId;
    const emailId = data?.emailId || "";
    
    log(`[openTab] Request for emailId: ${emailId} in window: ${windowId}`);
    
    if (!windowId) {
      sendReply("openChatGptTabInWindow:result", requestId, {
        ok: false,
        error: "missing-windowId",
      });
      return;
    }
    
    const url = withEmailParam("https://chatgpt.com/", emailId);
    
    // active: false to prevent window focus
    const tab = await chrome.tabs.create({ windowId, url, active: false });

    if (tab?.id && emailId) {
      const openChatIds = await collectAllOpenChatIds();
      pendingSearchByTabId.set(tab.id, { emailId, openChatIds });
      // Track this tab's emailId
      tabUrlInfo.set(tab.id, { emailId, chatId: null });
      log(`[openTab] Pending search registered for tab ${tab.id}`);
    }

    sendReply("openChatGptTabInWindow:result", requestId, {
      ok: true,
      windowId,
      tabId: tab?.id,
    });
    return;
  }
}

// Track URL changes to keep tabUrlInfo updated
chrome.tabs.onUpdated.addListener(async (tabId, info, tab) => {
  // Update URL tracking when URL changes
  if (info.url && isChatUrl(info.url)) {
    const chatId = extractChatId(info.url);
    const emailId = extractEmailId(info.url);
    
    const existing = tabUrlInfo.get(tabId) || {};
    tabUrlInfo.set(tabId, { 
      emailId: emailId || existing.emailId,  // Keep original emailId if URL no longer has it
      chatId: chatId || existing.chatId 
    });
    
    log(`[onUpdated] Tab ${tabId} URL info updated:`, tabUrlInfo.get(tabId));
  }
  
  // Handle page load complete - send search command to content script
  if (info.status !== "complete") return;
  if (!isChatUrl(tab?.url)) return;

  // Check if this tab was already processed - prevent re-search
  if (completedSearchTabs.has(tabId)) {
    log(`[onUpdated] Tab ${tabId} already processed, skipping`);
    return;
  }

  const pending = pendingSearchByTabId.get(tabId);
  if (!pending) return;

  // Delete pending FIRST to prevent race conditions
  pendingSearchByTabId.delete(tabId);
  
  // Mark as completed to prevent re-triggering
  completedSearchTabs.add(tabId);

  log(`[onUpdated] Tab ${tabId} loaded, sending emailSearch for: ${pending.emailId}`);

  try {
    // Wait for content script to be ready
    await new Promise(r => setTimeout(r, 1000));
    
    await chrome.tabs.sendMessage(tabId, {
      cmd: "emailSearch",
      emailId: pending.emailId,
      openChatIds: pending.openChatIds,
    });
    
    log(`[onUpdated] emailSearch message sent to tab ${tabId}`);
    
  } catch (e) {
    log(`[onUpdated] Error sending message to tab ${tabId}: ${e.message}`);
    // Remove from completed so it can be retried if needed
    completedSearchTabs.delete(tabId);
  }
});

// Listen for messages from content script
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  log(`[onMessage] Received: ${msg?.cmd} from tab ${sender?.tab?.id}`);
  
  // Content script confirms it found a chat - forward to C# User Agent
  if (msg?.cmd === "confirmChatFound") {
    const { emailId, chatId } = msg;
    if (emailId && chatId) {
      log(`[onMessage] Forwarding chat mapping to C#: ${emailId} → ${chatId}`);
      
      // Update our tracking
      const tabId = sender?.tab?.id;
      if (tabId) {
        tabUrlInfo.set(tabId, { emailId, chatId });
      }
      
      // Forward to C# User Agent via WebSocket
      sendToUserAgent("registerEmailChatMapping", {
        emailId: emailId,
        chatId: chatId
      });
    }
    sendResponse({ ok: true });
    return true;
  }
  
  // Content script signals search is complete
  if (msg?.cmd === "searchComplete") {
    const tabId = sender?.tab?.id;
    if (tabId) {
      log(`[onMessage] Search complete for tab ${tabId}`);
    }
    sendResponse({ ok: true });
    return true;
  }
  
  return false;
});

// Clean up when tabs are closed - REMOVE MAPPING
chrome.tabs.onRemoved.addListener((tabId, removeInfo) => {
  log(`[onRemoved] Tab ${tabId} closed`);
  
  // Get the tracked info for this tab
  const info = tabUrlInfo.get(tabId);
  
  if (info && info.emailId) {
    log(`[onRemoved] Removing mapping for emailId: ${info.emailId}`);
    
    // Send remove mapping command to C#
    sendToUserAgent("removeEmailChatMapping", {
      emailId: info.emailId,
      chatId: info.chatId
    });
  }
  
  // Clean up all tracking for this tab
  tabUrlInfo.delete(tabId);
  pendingSearchByTabId.delete(tabId);
  completedSearchTabs.delete(tabId);
});

function ensureWs() {
  if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING))
    return;

  ws = new WebSocket(WS_URL);

  ws.onopen = () => {
    log("[WS] Connected to user agent");
    ws.send(JSON.stringify({ from: "chrome-extension", cmd: "hello" }));
  };

  ws.onmessage = (ev) => {
    let msg;
    try {
      msg = JSON.parse(ev.data);
    } catch {
      return;
    }
    if (msg?.from === "useragent") handleUserAgent(msg);
  };

  ws.onclose = () => {
    log("[WS] Disconnected, reconnecting...");
    setTimeout(ensureWs, 500);
  };
  
  ws.onerror = (err) => {
    log("[WS] Error:", err);
  };
}

ensureWs();

log("[ExtBG] Background script loaded - mapping stored in C# User Agent");