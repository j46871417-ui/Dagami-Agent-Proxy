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
const HEALTH_ALARM_PERIOD_MINUTES = 0.5;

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
  if (before.levelOfControl !== Dagami.own) return;
  const port = Dagami.portFrom(before.value);
  if (!Dagami.validPort(port)) return;
  const epochBeforeProbe = Dagami.getEpoch();
  if (await Dagami.bridgeReady(port)) return;
  const current = await Dagami.read();
  if (
    Dagami.isApplying() ||
    Dagami.getEpoch() !== epochBeforeProbe ||
    current.levelOfControl !== Dagami.own ||
    !Dagami.stableEqual(current.value, before.value)
  ) {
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
    offlineReason: "Соединение Dagami потеряно. Расширение отключено, возвращены обычные настройки браузера. Проверьте маршрут в приложении и включите расширение снова."
  });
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
});
chrome.runtime.onStartup.addListener(() => {
  ensureHealthAlarm();
  migrateLegacyRoute();
  monitorRoute().catch(console.warn);
});
chrome.proxy.settings.onChange.addListener(() => {
  if (typeof Dagami !== "undefined" && Dagami.isApplying()) return;
  migrateLegacyRoute();
});

ensureHealthAlarm();
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm?.name === HEALTH_ALARM_NAME) {
    monitorRoute().catch(console.warn);
  }
});
