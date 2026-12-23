"use strict";

const MINUTE = 60_000;
const MAX_SESSION = 12 * 60 * MINUTE;
const TICK = 15_000;
const BLOCKED_PAGE = browser.runtime.getURL("blocked.html");
// Firefox pages that can switch the extension off.
const ESCAPE_PAGE = /^about:(addons|config|debugging|devtools-toolbox|profiles|support)\b/;

let config = { off: [], custom: [] };
// { endsAt, lastSeen, verified }. Times are on the trusted clock below, not the
// system clock, so changing the Windows time doesn't end a session.
let lock = null;

// ---------- trusted clock ----------
// Runs on performance.now(), which the user can't set, and is corrected from the
// internet. After a restart it resumes from lastSeen, so until the real time is
// confirmed the session can only run long, never short.
let anchor = { time: Date.now(), perf: performance.now() };
let lastSync = -Infinity;
let wallOffset = 0;
// False after a restart or a clock jump, until the real time has been checked.
let confirmed = true;

const now = () => anchor.time + (performance.now() - anchor.perf);

function setClock(time) {
  anchor = { time, perf: performance.now() };
  wallOffset = Date.now() - time;
}

// The computer slept, or someone changed the clock.
const clockJumped = () => Math.abs(Date.now() - now() - wallOffset) > 30_000;

async function fetchTime() {
  const options = { cache: "no-store", credentials: "omit" };
  const sources = [
    async () => {
      const response = await fetch("https://www.cloudflare.com/cdn-cgi/trace", {
        ...options,
        signal: AbortSignal.timeout(4000),
      });
      return Number((await response.text()).match(/^ts=([\d.]+)/m)?.[1]) * 1000;
    },
    async () => {
      const response = await fetch("https://www.google.com/generate_204", {
        ...options,
        signal: AbortSignal.timeout(4000),
      });
      return Date.parse(response.headers.get("date"));
    },
  ];
  for (const source of sources) {
    try {
      const time = await source();
      if (time > 0) return time;
    } catch {
      // Offline, or this source is down. Try the next one.
    }
  }
  return null;
}

async function syncClock() {
  const time = await fetchTime();
  if (time === null) return false;
  if (lock && !lock.verified) {
    // Started offline: keep the time remaining, move it onto real time.
    lock.endsAt += time - now();
    lock.verified = true;
  }
  setClock(time);
  confirmed = true;
  lastSync = performance.now();
  return true;
}

// ---------- state ----------
async function save() {
  if (lock) lock.lastSeen = now();
  await browser.storage.local.set({ config, lock });
}

const ready = (async () => {
  const stored = await browser.storage.local.get(["config", "lock"]);
  if (stored.config) config = stored.config;
  if (stored.lock) {
    lock = stored.lock;
    setClock(lock.lastSeen);
    confirmed = false;
  }
})();

browser.storage.onChanged.addListener((changes) => {
  if (lock && changes.lock && changes.lock.newValue?.endsAt !== lock.endsAt) save();
});

function status() {
  return {
    remaining: lock ? Math.max(0, lock.endsAt - now()) : 0,
    locked: Boolean(lock),
    config,
    appConnected,
  };
}

function updateBadge() {
  const minutes = lock ? Math.ceil((lock.endsAt - now()) / MINUTE) : 0;
  const text = !lock ? "" : minutes < 100 ? `${minutes}m` : `${Math.ceil(minutes / 60)}h`;
  browser.browserAction.setBadgeText({ text });
  browser.browserAction.setBadgeBackgroundColor({ color: "#1f6f5c" });
}

let endTimer;
function scheduleEnd() {
  clearTimeout(endTimer);
  if (lock) endTimer = setTimeout(tick, Math.max(0, Math.min(lock.endsAt - now(), TICK)) + 50);
}

async function tick() {
  if (!lock) return;
  if (clockJumped()) confirmed = false;
  if (!confirmed || performance.now() - lastSync > 5 * MINUTE) await syncClock();
  if (!lock) return;
  if (now() >= lock.endsAt) {
    lock = null;
    browser.notifications.create({
      type: "basic",
      iconUrl: "icon.svg",
      title: "Session complete",
      message: "Nice work. Your sites are unblocked.",
    });
  }
  await save();
  updateBadge();
  await sweepTabs();
  scheduleEnd();
}

// ---------- blocking ----------
function redirectTab(tabId, url) {
  const target = `${BLOCKED_PAGE}?u=${encodeURIComponent(url)}`;
  return browser.tabs.update(tabId, { url: target, loadReplace: true }).catch(() => {});
}

function checkTab(tabId, url) {
  if (!lock || !url) return;
  if (ESCAPE_PAGE.test(url) || isDistracting(url, config)) return redirectTab(tabId, url);
}

async function sweepTabs() {
  if (!lock) return;
  const tabs = await browser.tabs.query({});
  await Promise.all(tabs.map((tab) => checkTab(tab.id, tab.url)));
}

browser.webRequest.onBeforeRequest.addListener(
  async (details) => {
    await ready;
    if (!lock || !isDistracting(details.url, config)) return {};
    if (details.type === "main_frame" && details.tabId >= 0) redirectTab(details.tabId, details.url);
    return { cancel: true };
  },
  { urls: ["<all_urls>"], types: ["main_frame", "sub_frame", "object"] },
  ["blocking"]
);

// Backstops for navigation that makes no new request: cached pages, the back
// button, in-page navigation and about: pages.
const onNavigate = async ({ tabId, frameId, url }) => {
  await ready;
  if (frameId === 0) checkTab(tabId, url);
};
browser.webNavigation.onCommitted.addListener(onNavigate);
browser.webNavigation.onHistoryStateUpdated.addListener(onNavigate);
browser.tabs.onUpdated.addListener(
  async (tabId, change) => {
    await ready;
    checkTab(tabId, change.url);
  },
  { properties: ["url"] }
);

// ---------- Lock In for Windows (optional, closes the Discord app) ----------
// Both sides report their remaining time, and each takes on the longer session.
const APP_SLACK = 5000; // ignore small differences between the two timers
let port = null;
let appConnected = false;
let retryAt = 0;

function syncApp() {
  if (!port) {
    if (performance.now() < retryAt) return;
    retryAt = performance.now() + MINUTE;
    port = browser.runtime.connectNative("lockin_guard");
    port.onMessage.addListener(onAppReport);
    port.onDisconnect.addListener(() => {
      port = null;
      appConnected = false;
    });
  }
  port.postMessage({
    remaining: lock ? Math.max(0, Math.round(lock.endsAt - now())) : 0,
    confirmed: confirmed && !(lock && clockJumped()),
  });
}

async function onAppReport(report) {
  appConnected = report.running;
  const remaining = lock ? lock.endsAt - now() : 0;
  if (!report.confirmed || report.remaining <= remaining + APP_SLACK || report.remaining > MAX_SESSION) return;
  lock = { endsAt: now() + report.remaining, lastSeen: now(), verified: false };
  confirmed = true;
  lastSync = -Infinity; // check the real time on the next tick
  await save();
  await tick();
}

// ---------- commands from the popup ----------
// While locked, every command can only make the session stricter.
const commands = {
  status,

  async start({ minutes }) {
    const duration = Math.round(Number(minutes) * MINUTE);
    if (lock || !(duration >= MINUTE && duration <= MAX_SESSION)) return status();
    const verified = await syncClock();
    if (lock) return status();
    if (!verified) setClock(Date.now());
    confirmed = true;
    lock = { endsAt: now() + duration, lastSeen: now(), verified };
    await save();
    updateBadge();
    scheduleEnd();
    syncApp();
    await sweepTabs();
    return status();
  },

  async extend({ minutes }) {
    const extra = Math.round(Number(minutes) * MINUTE);
    if (lock && extra > 0 && lock.endsAt + extra - now() <= MAX_SESSION) {
      lock.endsAt += extra;
      await save();
      updateBadge();
      scheduleEnd();
      syncApp();
    }
    return status();
  },

  async setCategory({ key, on }) {
    if (!Object.hasOwn(CATEGORIES, key) || (lock && !on)) return status();
    config.off = config.off.filter((other) => other !== key);
    if (!on) config.off.push(key);
    await save();
    await sweepTabs();
    return status();
  },

  async addSite({ site }) {
    const domain = normalizeSite(site);
    if (!domain) return { ...status(), error: "Enter a site like example.com" };
    if (!config.custom.includes(domain)) config.custom.push(domain);
    await save();
    await sweepTabs();
    return status();
  },

  async removeSite({ site }) {
    if (lock) return status();
    config.custom = config.custom.filter((domain) => domain !== site);
    await save();
    return status();
  },
};

browser.runtime.onMessage.addListener(async (message) => {
  await ready;
  if (Object.hasOwn(commands, message?.command)) return commands[message.command](message);
});

ready.then(async () => {
  syncApp();
  setInterval(syncApp, 5000);
  if (!lock) return;
  updateBadge();
  await sweepTabs();
  await tick();
});
