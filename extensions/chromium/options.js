const tokenInput = document.getElementById("token");
const status = document.getElementById("status");

chrome.storage.local.get("token").then(({ token = "" }) => { tokenInput.value = token; });
document.getElementById("save").addEventListener("click", async () => {
  const token = tokenInput.value.trim();
  if (token.length < 40) {
    status.textContent = "Paste the token copied from LinkDeck on Windows.";
    return;
  }
  await chrome.runtime.sendMessage({ type: "setToken", token });
  status.textContent = "Saved. Open a media tab, then check the LinkDeck media source list.";
});
