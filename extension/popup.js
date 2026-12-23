"use strict";

const MAX_MINUTES = 12 * 60;
let state;
let confirming = false;

function chosenMinutes() {
  return Math.floor(Number($("hours").value) || 0) * 60 + Math.floor(Number($("minutes").value) || 0);
}

function describe(minutes) {
  const hours = Math.floor(minutes / 60);
  return [hours && `${hours}h`, minutes % 60 && `${minutes % 60}m`].filter(Boolean).join(" ");
}

function resetConfirm() {
  confirming = false;
  $("start").textContent = "Lock in";
}

function showError(text) {
  $("error").textContent = text || "";
  $("error").hidden = !text;
}

function render(next) {
  state = next;
  $("setup").hidden = state.locked;
  $("locked").hidden = !state.locked;
  $("remaining").textContent = formatTime(state.remaining);
  showError(state.error);

  for (const input of $("categories").querySelectorAll("input")) {
    input.checked = !state.config.off.includes(input.value);
    input.disabled = state.locked && input.checked;
  }
  $("custom").replaceChildren(
    ...state.config.custom.map((site) => {
      const item = document.createElement("li");
      item.append(site);
      if (!state.locked) {
        const remove = document.createElement("button");
        remove.textContent = "Remove";
        remove.setAttribute("aria-label", `Remove ${site}`);
        remove.onclick = async () => render(await send("removeSite", { site }));
        item.append(remove);
      }
      return item;
    })
  );
}

for (const [key, { label, hint }] of Object.entries(CATEGORIES)) {
  const row = document.createElement("label");
  row.className = "toggle";
  const input = document.createElement("input");
  input.type = "checkbox";
  input.value = key;
  input.onchange = async () => render(await send("setCategory", { key, on: input.checked }));
  const note = document.createElement("span");
  note.className = "muted";
  note.textContent = hint;
  row.append(input, label, note);
  $("categories").append(row);
}

for (const button of document.querySelectorAll("[data-minutes]")) {
  button.onclick = () => {
    $("hours").value = Math.floor(button.dataset.minutes / 60);
    $("minutes").value = button.dataset.minutes % 60;
    resetConfirm();
  };
}
for (const button of document.querySelectorAll("[data-extend]")) {
  button.onclick = async () => {
    const before = state.remaining;
    const next = await send("extend", { minutes: button.dataset.extend });
    if (next.remaining <= before) next.error = "Sessions can't be longer than 12 hours.";
    render(next);
  };
}
$("hours").oninput = $("minutes").oninput = resetConfirm;

$("start").onclick = async () => {
  const minutes = chosenMinutes();
  if (minutes < 1 || minutes > MAX_MINUTES) return showError("Pick between 1 minute and 12 hours.");
  showError();
  if (!confirming) {
    confirming = true;
    $("start").textContent = `Lock for ${describe(minutes)}? No undo. Click to confirm`;
    return;
  }
  resetConfirm();
  render(await send("start", { minutes }));
};

$("addForm").onsubmit = async (event) => {
  event.preventDefault();
  const next = await send("addSite", { site: $("site").value });
  if (!next.error) $("site").value = "";
  render(next);
};

async function checkProtection() {
  const [self, inPrivate] = await Promise.all([
    browser.management.getSelf(),
    browser.extension.isAllowedIncognitoAccess(),
  ]);
  const gaps = [];
  if (self.installType !== "admin") gaps.push("Lock In can still be removed from Firefox. Run enforce/install.ps1 to prevent that.");
  if (!inPrivate) gaps.push("Private windows aren't blocked.");
  if (!state.appConnected) gaps.push("The Discord app isn't blocked. Open LockIn.exe to set that up.");
  $("warning").textContent = gaps.join(" ");
  $("warning").hidden = !gaps.length;
}

(async () => {
  render(await send("status"));
  checkProtection();
  setInterval(async () => {
    const next = await send("status");
    if (next.locked !== state.locked) return render(next);
    state.remaining = next.remaining;
    $("remaining").textContent = formatTime(next.remaining);
  }, 1000);
})();
