"use strict";

let target = null;
try {
  target = new URL(new URLSearchParams(location.search).get("u"));
} catch {
  // Opened without an address. The countdown still works.
}
const isWeb = target && /^https?:$/.test(target.protocol);
const name = isWeb ? target.hostname.replace(/^www\./, "") : target?.href;
if (name) $("heading").textContent = `${name} is blocked`;

async function refresh() {
  const { locked, remaining } = await send("status");
  $("remaining").textContent = formatTime(remaining);
  if (locked) return;
  clearInterval(timer);
  $("heading").textContent = "Session complete";
  $("remaining").hidden = true;
  $("note").textContent = "Your sites are unblocked.";
  $("continue").hidden = !isWeb;
}

$("continue").onclick = () => location.replace(target.href);
const timer = setInterval(refresh, 1000);
refresh();
