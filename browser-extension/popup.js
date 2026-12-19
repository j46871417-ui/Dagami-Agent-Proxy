"use strict";

const portField = document.querySelector("#port");
const toggle = document.querySelector("#toggle");
const status = document.querySelector("#status");
const HEALTH_TIMEOUT_MS = 8000;
const POLL_INTERVAL_MS = 10000;
let busy = false;
let activeChecks = 0;
let revision = 0;
let active = false;
let actionError = "";

const configDiagnostic = Dagami.configError || (!Dagami.configValid ? "Конфигурация расширения (config.js) отсутствует или повреждена." : "");
portField.value = Dagami.defaultPort !== null && Dagami.defaultPort !== undefined ? Dagami.defaultPort : "";

function applyControlState(current) {
  active = current.levelOfControl === Dagami.own;
  const canControl = active || current.levelOfControl === Dagami.available;
  toggle.checked = active;
  toggle.disabled = !canControl || busy;
  portField.disabled = active || !canControl || busy;
  return canControl;
}

async function refresh(options = {}) {
  const {preserveStatus = false} = options;
  if (configDiagnostic) {
    active = false;
    toggle.checked = false;
    toggle.disabled = true;
    portField.disabled = true;
    status.textContent = configDiagnostic;
    return;
  }
  const requested = ++revision;
  const current = await Dagami.read();
  if (requested !== revision) return;
  const wasActive = active;
  const canControl = applyControlState(current);
  if (!canControl) {
    if (!preserveStatus) {
      status.textContent = "Прокси контролирует политика браузера или другое расширение.";
    }
    return;
  }
  if (!active) {
    if (preserveStatus) return;
    const stored = await chrome.storage.local.get("offlineReason");
    if (requested !== revision) return;
    status.textContent = stored.offlineReason || "Выключено. Действуют обычные настройки браузера.";
    return;
  }
  const port = Dagami.portFrom(current.value);
  if (port !== null && port !== undefined) portField.value = port;
  if (preserveStatus) return;
  if (!wasActive) status.textContent = "Проверяем локальный мост…";
  activeChecks++;
  let ready = false;
  try {
    ready = await Dagami.bridgeReady(port, HEALTH_TIMEOUT_MS);
  } finally {
    activeChecks = Math.max(0, activeChecks - 1);
  }
  if (requested !== revision) return;
  const message = ready
    ? "Включено. Проверочный маршрут отвечает; доступ конкретной модели зависит от сервиса."
    : "Маршрут Dagami не отвечает. Выключите расширение или восстановите подключение в приложении.";
  if (status.textContent !== message) status.textContent = message;
}

async function showStatus(options = {}) {
  const {preserveStatus = false, clearError = false} = options;
  if (clearError) actionError = "";
  try {
    await refresh({preserveStatus: preserveStatus || Boolean(actionError)});
  } catch {
    toggle.disabled = true;
    portField.disabled = true;
    if (!preserveStatus && !actionError) {
      status.textContent = "Браузер не дал прочитать настройки прокси.";
    }
  }
}

toggle.addEventListener("change", async () => {
  if (configDiagnostic) {
    toggle.checked = false;
    toggle.disabled = true;
    portField.disabled = true;
    status.textContent = configDiagnostic;
    return;
  }
  const turnOn = toggle.checked;
  if (turnOn && !portField.reportValidity()) {
    toggle.checked = false;
    return;
  }
  ++revision;
  actionError = "";
  busy = toggle.disabled = portField.disabled = true;
  let error = "";
  try {
    if (turnOn) {
      await Dagami.enable(Number(portField.value));
    } else {
      const result = await Dagami.disable();
      if (result && result.ok === false) {
        throw new Error(result.reason || "Не удалось отключить прокси.");
      }
      await chrome.storage.local.remove("offlineReason");
    }
  } catch (failure) {
    error = failure?.message || String(failure);
  } finally {
    busy = false;
    if (error) {
      actionError = error;
      status.textContent = error;
      await showStatus({preserveStatus: true});
    } else {
      await showStatus({clearError: true});
    }
  }
});

if (chrome.proxy?.settings?.onChange?.addListener) {
  chrome.proxy.settings.onChange.addListener(() => {
    if (!busy) showStatus({clearError: true});
  });
}

if (chrome.storage?.onChanged?.addListener) {
  chrome.storage.onChanged.addListener((changes, areaName) => {
    if (areaName !== "local" || busy) return;
    if ("offlineReason" in changes || "configError" in changes) {
      showStatus({clearError: true});
    }
  });
}

if (configDiagnostic) {
  showStatus();
} else {
  Dagami.migrate().catch(() => {}).finally(() => showStatus({clearError: true}));
  setInterval(() => {
    if (active && !busy && activeChecks === 0 && !actionError) {
      showStatus();
    }
  }, POLL_INTERVAL_MS);
}
