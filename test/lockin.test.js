// Run with: node --test test/lockin.test.js
const { test } = require("node:test");
const assert = require("node:assert");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const read = (file) => fs.readFileSync(path.join(__dirname, "../extension", file), "utf8");
const START = 1_800_000_000_000;
const MIN = 60_000;

// Runs the background script in a fake browser. `world` survives a "restart";
// real = true time, wall = what the Windows clock says, perf = monotonic clock.
function boot(world) {
  const bootReal = world.real;
  let onMessage;
  const app = { sent: [], report: null };
  const event = { addListener() {} };
  class FakeDate extends Date {
    static now() { return world.wall; }
  }
  const context = vm.createContext({
    URL, AbortSignal, console,
    Date: FakeDate,
    performance: { now: () => world.real - bootReal },
    setTimeout: () => 0,
    clearTimeout() {},
    setInterval() {},
    fetch: async () => {
      if (!world.online) throw new Error("offline");
      return { text: async () => `ts=${world.real / 1000}\n`, headers: new Map() };
    },
    browser: {
      runtime: { getURL: (p) => `moz-extension://x/${p}`, onMessage: { addListener: (f) => (onMessage = f) },
        connectNative: () => ({
          postMessage: (m) => app.sent.push(m),
          onMessage: { addListener: (f) => (app.report = f) },
          onDisconnect: event,
        }) },
      storage: {
        local: {
          get: async () => structuredClone(world.stored),
          set: async (v) => { world.stored = JSON.parse(JSON.stringify(v)); },
        },
        onChanged: event,
      },
      browserAction: { setBadgeText() {}, setBadgeBackgroundColor() {} },
      notifications: { create() {} },
      tabs: { query: async () => [], update: async () => {}, onUpdated: event },
      webRequest: { onBeforeRequest: event },
      webNavigation: { onCommitted: event, onHistoryStateUpdated: event },
    },
  });
  vm.runInContext(read("sites.js") + read("background.js").replace('"use strict";', ""), context);
  return {
    send: (command, data) => onMessage({ command, ...data }),
    app,
    tick: () => vm.runInContext("tick()", context),
    blocked: (url, config = { off: [], custom: [] }) => {
      context.args = [url, config];
      return vm.runInContext("isDistracting(...args)", context);
    },
    settle: () => new Promise((resolve) => setTimeout(resolve, 20)),
  };
}
const newWorld = () => ({ real: START, wall: START, online: true, stored: {} });
const pass = (world, ms) => { world.real += ms; world.wall += ms; };

test("blocks listed sites, subdomains and wrappers", () => {
  const app = boot(newWorld());
  for (const url of [
    "https://www.reddit.com/r/all", "https://old.reddit.com", "https://reddit.com./", "http://REDDIT.com:80/",
    "https://discord.com/app", "https://x.com/home", "https://www.instagram.com/", "https://store.steampowered.com",
    "https://some-unblocked-stuff.io", "https://www.coolmathgames.com/", "https://m.youtube.com/watch?v=1",
    "https://www-reddit-com.translate.goog/r/all?_x_tr_sl=en", "https://translate.google.com/translate?u=https://reddit.com",
    "https://web.archive.org/web/2024/https://www.reddit.com/", "about:reader?url=https%3A%2F%2Fwww.reddit.com%2F",
    "view-source:https://reddit.com/",
  ]) assert.equal(app.blocked(url), true, url);
});

test("leaves other sites alone", () => {
  const app = boot(newWorld());
  for (const url of [
    "https://notreddit.com", "https://www.google.com/search?q=https://reddit.com", "https://en.wikipedia.org/wiki/Reddit",
    "https://netflix.com.example.org", "https://linux.com", "https://web.archive.org/web/2024/https://example.org/",
    "https://mail.google.com", "about:blank", "https://docs.python.org",
  ]) assert.equal(app.blocked(url), false, url);
  assert.equal(app.blocked("https://youtube.com", { off: ["youtube"], custom: [] }), false);
  assert.equal(app.blocked("https://a.foo.org", { off: [], custom: ["foo.org"] }), true);
});

test("ends on time", async () => {
  const world = newWorld();
  const app = boot(world);
  await app.send("start", { minutes: 30 });
  pass(world, 29 * MIN);
  await app.tick();
  assert.equal((await app.send("status")).locked, true);
  pass(world, MIN);
  await app.tick();
  assert.equal((await app.send("status")).locked, false);
});

test("a session can't be weakened, shortened or restarted", async () => {
  const world = newWorld();
  const app = boot(world);
  await app.send("addSite", { site: "https://www.foo.org/page" });
  await app.send("start", { minutes: 30 });
  await app.send("start", { minutes: 1 });
  await app.send("extend", { minutes: -20 });
  await app.send("extend", { minutes: 100000 });
  await app.send("setCategory", { key: "social", on: false });
  await app.send("removeSite", { site: "foo.org" });
  const state = await app.send("status");
  assert.equal(state.remaining, 30 * MIN);
  assert.deepEqual([...state.config.off], []);
  assert.deepEqual([...state.config.custom], ["foo.org"]);
  assert.equal((await app.send("extend", { minutes: 15 })).remaining, 45 * MIN);
});

test("rejects bad durations", async () => {
  const app = boot(newWorld());
  for (const minutes of [0, -5, NaN, 721, "x"]) {
    assert.equal((await app.send("start", { minutes })).locked, false);
  }
});

for (const online of [true, false]) {
  test(`changing the Windows clock doesn't end a session (${online ? "online" : "offline"})`, async () => {
    const world = newWorld();
    let app = boot(world);
    await app.send("start", { minutes: 60 });
    world.online = online;
    world.wall += 24 * 60 * MIN;
    await app.tick();
    assert.equal((await app.send("status")).remaining, 60 * MIN);
    app = boot(world); // and again across a restart
    await app.settle();
    assert.equal((await app.send("status")).remaining, 60 * MIN);
  });
}

test("time spent with Firefox closed counts once online", async () => {
  const world = newWorld();
  await boot(world).send("start", { minutes: 60 });
  pass(world, 40 * MIN);
  world.online = false;
  const app = boot(world);
  await app.settle();
  assert.equal((await app.send("status")).remaining, 60 * MIN);
  world.online = true;
  pass(world, 6 * MIN);
  await app.tick();
  assert.equal((await app.send("status")).remaining, 14 * MIN);
});

test("a wrong clock while starting offline doesn't change the length", async () => {
  for (const error of [-600 * MIN, 600 * MIN]) {
    const world = { ...newWorld(), online: false };
    world.wall += error;
    const app = boot(world);
    await app.send("start", { minutes: 60 });
    pass(world, 10 * MIN);
    world.online = true;
    await app.tick();
    assert.equal((await app.send("status")).remaining, 50 * MIN);
  }
});

test("tells the Windows app about sessions", async () => {
  const { send, app } = boot(newWorld());
  await send("start", { minutes: 30 });
  assert.deepEqual({ ...app.sent.at(-1) }, { remaining: 30 * MIN, confirmed: true });
  await send("extend", { minutes: 15 });
  assert.equal(app.sent.at(-1).remaining, 45 * MIN);
});

test("takes on longer sessions from the Windows app, never shorter ones", async () => {
  const world = newWorld();
  const { send, app, settle } = boot(world);
  await settle();
  const report = (minutes, confirmed = true) => app.report({ running: true, remaining: minutes * MIN, confirmed });
  await report(20, false);
  await report(9999);
  assert.equal((await send("status")).locked, false);
  await report(20);
  assert.equal((await send("status")).remaining, 20 * MIN);
  await report(0);
  await report(5);
  assert.equal((await send("status")).remaining, 20 * MIN);
  await report(30);
  assert.equal((await send("status")).remaining, 30 * MIN);
});

test("doesn't pass on an unchecked time after a restart", async () => {
  const world = newWorld();
  await boot(world).send("start", { minutes: 60 });
  world.online = false;
  pass(world, 40 * MIN);
  const { app, settle } = boot(world);
  await settle();
  assert.equal(app.sent[0].confirmed, false);
});
