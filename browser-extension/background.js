"use strict";

let configLoadError = "";
try {
  importScripts("config.js");
} catch (error) {
  configLoadError = `Не удалось загрузить config.js: ${error?.message || String(error)}`;
  console.warn("Dagami config load:", configLoadError);
}

try {
  importScripts("route.js");
} catch (error) {
  console.warn("Dagami route load:", error?.message || String(error));
}

try { importScripts("unlock-sites.js", "unlock-manager.js"); }
catch (error) { console.warn("Dagami site settings:", error?.message || String(error)); }

if (typeof Dagami !== "undefined") {
  const startupConfigError = configLoadError || (!Dagami.configValid ? Dagami.configError : "");
  if (startupConfigError) {
    console.warn("Dagami configuration error:", startupConfigError);
    chrome.storage.local.set({configError: startupConfigError}).catch(() => {});
  } else {
    chrome.storage.local.remove("configError").catch(() => {});
  }
}

const HEALTH_ALARM_NAME = "dagami-route-health";
const HEALTH_ALARM_PERIOD_MINUTES = 1;

let taskQueue = Promise.resolve();
function enqueue(task) {
  const run = taskQueue.then(task, task);
  taskQueue = run.catch(() => {});
  return run;
}

let migratePending = false;
function migrateLegacyRoute() {
  if (typeof Dagami === "undefined" || !Dagami.configValid || Dagami.isApplying() || migratePending) {
    return taskQueue;
  }
  migratePending = true;
  return enqueue(async () => {
    try {
      if (Dagami.isApplying()) return;
      await Dagami.migrate();
    } catch (error) {
      console.warn("Dagami proxy migration:", error?.message || error);
    } finally {
      migratePending = false;
    }
  });
}

// Restore the browser's prior proxy configuration if a live bridge cannot reach
// its upstream. A localhost listener alone is not a working internet connection.
let monitorPending = false;
function monitorRoute() {
  if (typeof Dagami === "undefined" || monitorPending) {
    return taskQueue;
  }
  monitorPending = true;
  return enqueue(async () => {
    try {
      await runMonitorRoute();
    } finally {
      monitorPending = false;
    }
  });
}

async function runMonitorRoute() {
  if (Dagami.isApplying()) return;
  const before = await Dagami.read();
  if (before.levelOfControl !== Dagami.own) {
    const stored = await chrome.storage.local.get(["port", "wanted", "routeOptions"]);
    if (before.levelOfControl === Dagami.available && stored.wanted && stored.routeOptions?.reconnect && Dagami.validPort(stored.port)) {
      try { await Dagami.enable(stored.port, stored.routeOptions, true); } catch { /* Retry at the next alarm. */ }
    }
    await updateBadge();
    return;
  }
  const port = Dagami.portFrom(before.value);
  if (!Dagami.validPort(port)) return;
  const epochBeforeProbe = Dagami.getEpoch();
  const probe = await Dagami.probePort(port);
  if (probe.ready) {
    await chrome.storage.local.set({checkedAt: Date.now(), latencyMs: probe.latencyMs, bridgeOnline: true});
    if (Dagami.optionsFrom(before.value).strict) await chrome.storage.local.remove("offlineReason");
    await updateBadge();
    return;
  }
  const current = await Dagami.read();
  if (
    Dagami.isApplying() ||
    Dagami.getEpoch() !== epochBeforeProbe ||
    current.levelOfControl !== Dagami.own ||
    !Dagami.stableEqual(current.value, before.value)
  ) {
    return;
  }
  if (Dagami.optionsFrom(before.value).strict) {
    const stored = await chrome.storage.local.get(["wanted", "routeOptions"]);
    if (stored.wanted && stored.routeOptions?.reconnect) {
      try {
        await Dagami.enable(port, {...Dagami.optionsFrom(before.value), reconnect: true}, true);
        await updateBadge();
        return;
      } catch {
        // Keep the existing strict PAC if no replacement bridge is reachable.
        const latest = await Dagami.read();
        if (latest.levelOfControl !== Dagami.own || !Dagami.stableEqual(latest.value, before.value)) return;
      }
    }
    await chrome.storage.local.set({checkedAt: Date.now(), latencyMs: null, bridgeOnline: false,
      offlineReason: "Мост недоступен. Прямой выход для выбранного режима отключён защитой соединения."});
    await updateBadge();
    return;
  }
  const preDisableEpoch = Dagami.getEpoch();
  const result = await Dagami.disable();
  if (!result || result.ok !== true) return;
  if (Dagami.isApplying() || Dagami.getEpoch() !== preDisableEpoch + 1) return;
  const after = await Dagami.read();
  if (
    Dagami.isApplying() ||
    Dagami.getEpoch() !== preDisableEpoch + 1 ||
    after.levelOfControl === Dagami.own
  ) {
    return;
  }
  await chrome.storage.local.set({
    checkedAt: Date.now(), latencyMs: null, bridgeOnline: false,
    offlineReason: "Соединение Dagami потеряно. Расширение отключено, возвращены обычные настройки браузера. Проверьте маршрут в приложении и включите расширение снова."
  });
  await updateBadge();
}

async function updateBadge() {
  if (!chrome.action?.setBadgeText || typeof Dagami === "undefined") return;
  const current = await Dagami.read();
  const data = await chrome.storage.local.get(["bridgeOnline"]);
  const active = current.levelOfControl === Dagami.own && Dagami.validPort(Dagami.portFrom(current.value));
  const mode = Dagami.optionsFrom(current.value);
  const conflict = ![Dagami.own, Dagami.available].includes(current.levelOfControl);
  const badge = conflict ? ["!", "#b45309", "Прокси занят другим расширением"]
    : active && data.bridgeOnline === false ? [mode.strict ? "KS" : "!", "#b91c1c", "Мост недоступен"]
    : active ? [mode.full ? "ALL" : "ON", "#047857", "Мост включён"] : ["", "#64748b", "Выключено"];
  await chrome.action.setBadgeText({text: badge[0]});
  await chrome.action.setBadgeBackgroundColor({color: badge[1]});
  await chrome.action.setTitle({title: "Dagami Proxy — " + badge[2]});
}

function ensureHealthAlarm() {
  if (!chrome.alarms?.get) {
    chrome.alarms.create(HEALTH_ALARM_NAME, {periodInMinutes: HEALTH_ALARM_PERIOD_MINUTES});
    return;
  }
  chrome.alarms.get(HEALTH_ALARM_NAME, existing => {
    if (chrome.runtime?.lastError) {
      console.warn("Dagami alarm check:", chrome.runtime.lastError.message);
      return;
    }
    if (!existing) {
      chrome.alarms.create(HEALTH_ALARM_NAME, {periodInMinutes: HEALTH_ALARM_PERIOD_MINUTES});
    }
  });
}

chrome.runtime.onInstalled.addListener(() => {
  ensureHealthAlarm();
  migrateLegacyRoute();
  monitorRoute().catch(console.warn);
});

// All proxy writes from the popup share the monitor's queue. The service worker
// keeps ownership even when the popup closes during a slow health check.
chrome.runtime.onMessage?.addListener((message, sender, respond) => {
  if (sender.id !== chrome.runtime.id || message?.type !== "dagami-proxy") return false;
  if (!["enable", "disable", "migrate", "probe", "state"].includes(message.action)) return false;
  enqueue(async () => {
    if (typeof Dagami === "undefined") throw new Error("Не удалось загрузить правила Dagami.");
    if (message.action === "enable") {
      const probe = await Dagami.enable(message.port, message.options, message.discover === true);
      await chrome.storage.local.set({bridgeOnline: true});
      await updateBadge();
      return {ok: true, probe};
    }
    if (message.action === "migrate") return Dagami.migrate();
    if (message.action === "probe") {
      const probe = message.discover ? await Dagami.discoverBridge(message.port) : await Dagami.probePort(message.port);
      await chrome.storage.local.set({checkedAt: Date.now(), latencyMs: probe.ready ? probe.latencyMs : null, bridgeOnline: probe.ready});
      await updateBadge();
      return {ok: true, probe};
    }
    if (message.action === "state") return {ok: true, value: await Dagami.read()};
    const result = await Dagami.disable();
    if (result.ok) {
      await chrome.storage.local.remove("offlineReason");
      await chrome.storage.local.set({wanted: false, bridgeOnline: false});
    }
    await updateBadge();
    return result;
  }).then(respond, error => respond({ok: false, reason: error?.message || String(error)}));
  return true;
});
chrome.runtime.onStartup.addListener(() => {
  ensureHealthAlarm();
  migrateLegacyRoute();
  monitorRoute().catch(console.warn);
});
chrome.proxy.settings.onChange.addListener(() => {
  if (typeof Dagami !== "undefined" && Dagami.isApplying()) return;
  migrateLegacyRoute();
  updateBadge().catch(console.warn);
});

ensureHealthAlarm();
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm?.name === HEALTH_ALARM_NAME) {
    monitorRoute().catch(console.warn);
  }
});
