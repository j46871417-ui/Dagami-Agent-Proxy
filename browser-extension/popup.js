"use strict";

const portField = document.querySelector("#port");
const toggle = document.querySelector("#toggle");
const status = document.querySelector("#status");
const state = document.querySelector("#state");
const refreshButton = document.querySelector("#refresh");
const fullMode = document.querySelector("#full-mode");
const strictMode = document.querySelector("#strict-mode");
const reconnect = document.querySelector("#reconnect");
const lastCheck = document.querySelector("#last-check");
const tabRoute = document.querySelector("#tab-route");
const HEALTH_TIMEOUT_MS = 14000;
const POLL_INTERVAL_MS = 15000;
let busy = false;
let activeChecks = 0;
let revision = 0;
let active = false;
let actionError = "";
let routeOptions = Dagami.normalizeOptions();

const configDiagnostic = Dagami.configError || (!Dagami.configValid ? "Конфигурация расширения (config.js) отсутствует или повреждена." : "");
portField.value = Dagami.defaultPort !== null && Dagami.defaultPort !== undefined ? Dagami.defaultPort : "";

function showState(kind, label) {
  if (!state) return;
  state.dataset.kind = kind;
  state.textContent = label;
}

async function mutate(action, port, options) {
  const result = await chrome.runtime.sendMessage({type: "dagami-proxy", action, port, options, discover: action === "enable" || action === "probe"});
  if (result?.ok !== true) throw new Error(result?.reason || "Не удалось изменить настройки Dagami.");
  return result;
}

function applyControlState(current) {
  active = current.levelOfControl === Dagami.own;
  const canControl = active || current.levelOfControl === Dagami.available;
  toggle.checked = active;
  toggle.disabled = !canControl || busy;
  portField.disabled = active || !canControl || busy;
  if (refreshButton) refreshButton.disabled = !canControl || busy;
  for (const control of [fullMode, strictMode, reconnect]) if (control) control.disabled = !canControl || busy;
  return canControl;
}

function renderOptions() {
  if (fullMode) fullMode.checked = routeOptions.full;
  if (strictMode) strictMode.checked = routeOptions.strict;
  if (reconnect) reconnect.checked = routeOptions.reconnect;
}

async function renderDiagnostics(current) {
  const stored = await chrome.storage.local.get(["checkedAt", "latencyMs", "routeOptions"]);
  if (lastCheck) lastCheck.textContent = stored.checkedAt
    ? new Date(stored.checkedAt).toLocaleTimeString("ru-RU") + (Number.isFinite(stored.latencyMs) ? ` · ${stored.latencyMs} мс` : "") : "—";
  if (!tabRoute || !chrome.tabs?.query) return;
  try {
    const [tab] = await chrome.tabs.query({active: true, currentWindow: true});
    const url = new URL(tab?.url || "");
    if (!["http:", "https:"].includes(url.protocol)) { tabRoute.textContent = "Системная страница"; return; }
    const controlled = current.levelOfControl === Dagami.own;
    const options = Dagami.optionsFrom(current.value);
    if (![Dagami.own, Dagami.available].includes(current.levelOfControl)) tabRoute.textContent = "Другой прокси";
    else tabRoute.textContent = controlled && Dagami.classifyHost(url.hostname, options) ? "Через мост" : "Обычный маршрут";
    tabRoute.title = url.hostname;
  } catch { tabRoute.textContent = "Недоступно"; }
}

async function refresh(options = {}) {
  const {preserveStatus = false} = options;
  if (configDiagnostic) {
    active = false;
    toggle.checked = false;
    toggle.disabled = true;
    portField.disabled = true;
    status.textContent = configDiagnostic;
    showState("error", "Ошибка");
    return;
  }
  const requested = ++revision;
  const current = await Dagami.read();
  if (requested !== revision) return;
  const wasActive = active;
  const canControl = applyControlState(current);
  if (active) routeOptions = {...routeOptions, ...Dagami.optionsFrom(current.value), reconnect: routeOptions.reconnect};
  renderOptions();
  await renderDiagnostics(current);
  if (requested !== revision) return;
  if (!canControl) {
    showState("error", "Недоступно");
    if (!preserveStatus) {
      status.textContent = "Прокси контролирует политика браузера или другое расширение.";
    }
    return;
  }
  if (!active) {
    if (preserveStatus) return;
    showState(actionError ? "error" : "off", actionError ? "Ошибка" : "Выключено");
    const stored = await chrome.storage.local.get("offlineReason");
    if (requested !== revision) return;
    status.textContent = stored.offlineReason || "Выключено. Действуют обычные настройки браузера.";
    return;
  }
  const port = Dagami.portFrom(current.value);
  if (port !== null && port !== undefined) portField.value = port;
  if (preserveStatus) return;
  if (!wasActive) status.textContent = "Проверяем локальный мост…";
  showState("pending", "Проверяем…");
  activeChecks++;
  let ready = false;
  try {
    ready = await Dagami.bridgeReady(port, HEALTH_TIMEOUT_MS);
  } finally {
    activeChecks = Math.max(0, activeChecks - 1);
  }
  if (requested !== revision) return;
  showState(ready ? "on" : "error", ready ? "Включено" : "Нет связи");
  const message = ready
    ? "Включено. Мост отвечает; доступ к модели зависит от сервиса."
    : routeOptions.strict ? "Мост недоступен. Защита оставляет выбранные запросы без прямого резерва." : "Маршрут Dagami не отвечает. Выключите расширение или восстановите подключение в приложении.";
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
  if (refreshButton) refreshButton.disabled = true;
  showState("pending", turnOn ? "Подключение…" : "Отключение…");
  let error = "";
  try {
    if (turnOn) {
      await mutate("enable", Number(portField.value), routeOptions);
    } else {
      await mutate("disable");
    }
  } catch (failure) {
    error = failure?.message || String(failure);
  } finally {
    busy = false;
    if (error) {
      actionError = error;
      showState("error", "Ошибка");
      status.textContent = error;
      await showStatus({preserveStatus: true});
    } else {
      await showStatus({clearError: true});
    }
  }
});

refreshButton?.addEventListener("click", async () => {
  if (busy || activeChecks) return;
  actionError = "";
  if (active) { await showStatus({clearError: true}); return; }
  if (!portField.reportValidity()) return;
  busy = true;
  refreshButton.disabled = toggle.disabled = portField.disabled = true;
  showState("pending", "Проверяем…");
  status.textContent = "Проверяем локальный мост…";
  try {
    const port = Number(portField.value);
    const {probe} = await mutate("probe", port);
    const ready = probe.ready;
    if (ready) portField.value = probe.port;
    await chrome.storage.local.set({port: ready ? probe.port : port});
    showState(ready ? "off" : "error", ready ? "Готово к включению" : "Нет связи");
    status.textContent = ready ? "Мост отвечает. Включите прокси переключателем." : "Мост не отвечает. Проверьте порт и запустите Dagami.";
    actionError = status.textContent;
  } catch {
    showState("error", "Ошибка");
    status.textContent = "Не удалось проверить мост. Повторите попытку.";
    actionError = status.textContent;
  } finally {
    busy = false;
    await showStatus({preserveStatus: true});
  }
});

for (const control of [fullMode, strictMode, reconnect]) control?.addEventListener("change", async () => {
  if (busy) return;
  const previous = {...routeOptions};
  const next = Dagami.normalizeOptions({full: fullMode.checked, strict: strictMode.checked, reconnect: reconnect.checked});
  busy = true;
  try {
    applyControlState(await Dagami.read());
    if (active) await mutate("enable", Number(portField.value), next);
    else await chrome.storage.local.set({routeOptions: next});
    routeOptions = next;
    actionError = "";
  } catch (error) {
    routeOptions = previous;
    actionError = error?.message || String(error);
    status.textContent = actionError;
    showState("error", "Ошибка");
  } finally {
    busy = false;
    renderOptions();
    await showStatus({preserveStatus: Boolean(actionError)});
  }
});

portField.addEventListener("change", () => {
  const port = Number(portField.value);
  if (Dagami.validPort(port)) chrome.storage.local.set({port}).catch(() => {});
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
  chrome.storage.local.get(["port", "routeOptions"]).then(stored => {
    if (Dagami.validPort(stored.port)) portField.value = stored.port;
    routeOptions = Dagami.normalizeOptions(stored.routeOptions);
    renderOptions();
  }).catch(() => {}).then(() => mutate("migrate")).catch(() => {}).finally(() => showStatus({clearError: true}));
  setInterval(() => {
    if (active && !busy && activeChecks === 0 && !actionError) {
      showStatus();
    }
  }, POLL_INTERVAL_MS);
}
