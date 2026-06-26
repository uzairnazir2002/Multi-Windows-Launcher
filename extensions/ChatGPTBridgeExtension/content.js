/* content.js — Final Stable Version (Preserves oa_emailId for Tampermonkey) */

let searchInProgress = false;
let searchCompleted = false;

function sleep(ms) {
  return new Promise(r => setTimeout(r, ms));
}

function norm(s) {
  return String(s || "").trim().toLowerCase();
}

function confirmChatFound(emailId, chatId) {
  if (!emailId || !chatId) return;

  chrome.runtime.sendMessage({
    cmd: "confirmChatFound",
    emailId,
    chatId
  });
}

function notifySearchComplete() {
  chrome.runtime.sendMessage({ cmd: "searchComplete" });
}

/* ============================================
   Open Search Dialog (Ctrl+K / Cmd+K)
============================================ */

async function openSearchDialog() {
  const maxAttempts = 6;

  for (let i = 0; i < maxAttempts; i++) {

    const dialogInput = document.querySelector('[role="dialog"] input');
    if (dialogInput) return dialogInput;

    const isMac = navigator.platform.toUpperCase().includes("MAC");

    document.dispatchEvent(new KeyboardEvent("keydown", {
      key: "k",
      code: "KeyK",
      ctrlKey: !isMac,
      metaKey: isMac,
      bubbles: true
    }));

    await sleep(1000);
  }

  return null;
}

/* ============================================
   Search Inside Dialog Only
============================================ */

async function searchByUI(emailId) {

  const emailLower = norm(emailId);

  const searchInput = await openSearchDialog();
  if (!searchInput) return null;

  searchInput.focus();
  searchInput.value = "";
  await sleep(100);

  searchInput.value = emailId;
  searchInput.dispatchEvent(new Event("input", { bubbles: true }));

  const maxWait = 15000;
  const start = Date.now();

  while (Date.now() - start < maxWait) {

    const dialog = document.querySelector('[role="dialog"]');
    if (!dialog) {
      await sleep(300);
      continue;
    }

    const anchors = Array.from(dialog.querySelectorAll('a[href*="/c/"]'));

    for (const anchor of anchors) {

      const titleText = norm(anchor.innerText);
      if (!titleText) continue;

      if (titleText === emailLower || titleText.includes(emailLower)) {

        const match = anchor.href.match(/\/c\/([a-f0-9-]+)/i);
        if (!match) continue;

        const chatId = match[1];

        console.log("[Content] Found correct chatId:", chatId);

        // Confirm BEFORE navigation
        confirmChatFound(emailId, chatId);
        await sleep(120);

        // 🔥 IMPORTANT: Preserve oa_emailId for Tampermonkey
        window.location.href =
          `/c/${chatId}?oa_emailId=${encodeURIComponent(emailId)}`;

        return { clicked: true, chatId };
      }
    }

    await sleep(400);
  }

  return null;
}

/* ============================================
   Wait For Page Ready
============================================ */

async function waitForPageReady(maxWaitMs = 20000) {

  const start = Date.now();

  while (Date.now() - start < maxWaitMs) {

    if (
      document.querySelector("nav") ||
      document.querySelector("textarea") ||
      document.querySelector('[class*="sidebar"]')
    ) {
      return true;
    }

    await sleep(500);
  }

  return false;
}

/* ============================================
   Main Search Flow
============================================ */

async function searchAndOpenChat(emailId, openChatIds) {

  if (searchInProgress || searchCompleted || !emailId) {
    return { ok: false };
  }

  searchInProgress = true;

  try {

    await waitForPageReady();
    await sleep(1500);

    const result = await searchByUI(emailId);

    searchCompleted = true;
    notifySearchComplete();

    if (result?.clicked) {
      return { ok: true, clicked: true, chatId: result.chatId };
    }

    return { ok: true, clicked: false };

  } finally {
    searchInProgress = false;
  }
}

/* ============================================
   Message Listener
============================================ */

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {

  if (msg?.cmd !== "emailSearch") return;

  (async () => {
    try {
      const res = await searchAndOpenChat(
        msg.emailId || "",
        msg.openChatIds || []
      );
      sendResponse(res);
    } catch (e) {
      searchInProgress = false;
      sendResponse({ ok: false, error: e.message });
    }
  })();

  return true;
});

console.log("[Content] Final working search script loaded");