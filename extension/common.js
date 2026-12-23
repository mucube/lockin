"use strict";

const $ = (id) => document.getElementById(id);
const send = (command, data) => browser.runtime.sendMessage({ command, ...data });

function formatTime(ms) {
  const total = Math.ceil(ms / 1000);
  const pad = (n) => String(n).padStart(2, "0");
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor(total / 60) % 60;
  return `${hours ? `${hours}:${pad(minutes)}` : minutes}:${pad(total % 60)}`;
}
