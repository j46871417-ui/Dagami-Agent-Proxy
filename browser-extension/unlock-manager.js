"use strict";

// Flow is always granted and enabled by default; other sites are opt-in and
// limited to the exact granted origins.
const unlockEntries = Object.entries(DagamiSites);
const scriptIds = unlockEntries.flatMap(([key]) => [`dagami-${key}-hook`, `dagami-${key}-status`]);

async function syncUnlockSites(preferences) {
  if (!chrome.scripting?.getRegisteredContentScripts) throw new Error("Браузер не поддерживает региональные исправления.");
  const registered = await chrome.scripting.getRegisteredContentScripts({ids: scriptIds});
  const existing = new Map(registered.map(item => [item.id, item]));
  const enabled = {};
  for (const [key, site] of unlockEntries) {
    const ids = [`dagami-${key}-hook`, `dagami-${key}-status`];
    const allowed = preferences?.[key] === true && await chrome.permissions.contains({origins: site.origins});
    enabled[key] = allowed;
    if (!allowed) {
      const remove = ids.filter(id => existing.has(id));
      if (remove.length) await chrome.scripting.unregisterContentScripts({ids: remove});
      continue;
    }
    const desired = [
      {id: ids[0], matches: site.origins, js: ["unlock-hook.js"], runAt: "document_start", world: "MAIN", persistAcrossSessions: true},
      {id: ids[1], matches: site.origins, js: ["unlock-status.js"], runAt: "document_idle", world: "ISOLATED", persistAcrossSessions: true}
    ];
    const missing = desired.filter(item => !existing.has(item.id));
    if (missing.length) await chrome.scripting.registerContentScripts(missing);
    const changed = desired.filter(item => existing.has(item.id) &&
      JSON.stringify(existing.get(item.id).matches) !== JSON.stringify(item.matches));
    if (changed.length) await chrome.scripting.updateContentScripts(changed);
  }
  await chrome.storage.local.set({unlockSites: enabled});
  return enabled;
}

let unlockQueue = Promise.resolve();
function enqueueUnlock(change) {
  const task = unlockQueue.then(async () => {
    const stored = await chrome.storage.local.get("unlockSites");
    const settings = {flow: true, ...stored.unlockSites};
    if (change) settings[change.site] = change.enabled;
    return syncUnlockSites(settings);
  });
  unlockQueue = task.catch(() => {});
  return task;
}

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (sender.id !== chrome.runtime.id || message?.type !== "dagami-unlock") return false;
  if (message.action === "set" && (!Object.hasOwn(DagamiSites, message.site) || typeof message.enabled !== "boolean")) return false;
  if (message.action !== "set" && message.action !== "get") return false;
  enqueueUnlock(message.action === "set" ? message : null).then(
    settings => respond({ok: true, settings}),
    error => respond({ok: false, reason: error?.message || String(error)})
  );
  return true;
});

chrome.runtime.onInstalled.addListener(() => enqueueUnlock().catch(console.warn));
chrome.runtime.onStartup.addListener(() => enqueueUnlock().catch(console.warn));
chrome.permissions.onRemoved?.addListener(() => enqueueUnlock().catch(console.warn));
