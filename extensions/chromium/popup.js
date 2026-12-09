const list = document.getElementById("tabs");
const status = document.getElementById("status");

async function refresh() {
  const state = await chrome.runtime.sendMessage({ type: "refresh" });
  status.textContent = state?.connected ? "Connected" : (state?.configured ? "Waiting for LinkDeck" : "Setup needed");
  list.replaceChildren();
  for (const tab of (state?.tabs || [])) {
    const card = document.createElement("article");
    const title = document.createElement("strong");
    title.textContent = tab.title || "Media tab";
    const details = document.createElement("span");
    details.textContent = `${tab.host} · ${tab.playing ? "Playing" : "Paused"}`;
    card.append(title, details);
    list.append(card);
  }
  if (!state?.tabs?.length) {
    const empty = document.createElement("p");
    empty.textContent = "No browser tabs with media found.";
    list.append(empty);
  }
}

document.getElementById("setup").addEventListener("click", () => chrome.runtime.openOptionsPage());
void refresh();
