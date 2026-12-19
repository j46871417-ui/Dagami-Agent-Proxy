"use strict";

globalThis.Dagami = (() => {
  const settings = chrome.proxy.settings;
  const scope = "regular_only";
  const config = globalThis.dagamiConfig;
  const own = "controlled_by_this_extension";
  const available = "controllable_by_this_extension";
  const legacy = /^http:\/\/127\.0\.0\.1:(\d+)\/dagami-selective\.pac$/;
  const DEFAULT_HEALTH_TIMEOUT_MS = 14000;
  const read = () => settings.get({incognito: false});
  const validPort = port => Number.isInteger(port) && port >= 1 && port <= 65535;

  let configError = "";
  if (!config || typeof config !== "object" || Array.isArray(config)) {
    configError = "Конфигурация расширения (config.js) отсутствует или повреждена.";
  } else if (!validPort(config.port)) {
    configError = "В конфигурации расширения (config.js) указан некорректный порт.";
  } else if (typeof config.pac !== "string" || !config.pac.trim()) {
    configError = "В конфигурации расширения (config.js) отсутствует PAC-сценарий.";
  } else if (!config.pac.includes(`PROXY 127.0.0.1:${config.port};`)) {
    configError = `В конфигурации расширения (config.js) не найден маркер PROXY 127.0.0.1:${config.port};.`;
  }
  const configValid = configError === "";
  const defaultPort = configValid ? config.port : null;

  let activeOps = 0;
  let operationEpoch = 0;

  function canonicalize(value) {
    if (value === null || typeof value !== "object") return value;
    if (Array.isArray(value)) return value.map(canonicalize);
    const sorted = {};
    for (const key of Object.keys(value).sort()) {
      if (value[key] !== undefined) sorted[key] = canonicalize(value[key]);
    }
    return sorted;
  }

  function stableEqual(a, b) {
    try {
      return JSON.stringify(canonicalize(a)) === JSON.stringify(canonicalize(b));
    } catch {
      return false;
    }
  }

  async function runMutation(fn) {
    activeOps++;
    operationEpoch++;
    try {
      return await fn();
    } finally {
      activeOps--;
    }
  }

  function portFrom(value) {
    const pac = value?.pacScript;
    const match = legacy.exec(pac?.url ?? "") ||
      /^\/\/ Dagami local port: (\d+)\r?\n/.exec(pac?.data ?? "");
    const port = Number(match?.[1]);
    return validPort(port) ? port : defaultPort;
  }

  function buildPac(port) {
    if (!configValid) throw new Error(configError);
    if (!validPort(port)) throw new Error("Укажите порт от 1 до 65535.");
    const marker = `PROXY 127.0.0.1:${config.port};`;
    if (!config.pac.includes(marker)) {
      throw new Error(`В конфигурации расширения (config.js) не найден маркер ${marker}.`);
    }
    const pac = config.pac.split(marker).join(`PROXY 127.0.0.1:${port};`);
    return `// Dagami local port: ${port}\n${pac}`;
  }

  function apply(port) {
    const data = buildPac(port);
    return runMutation(() => settings.set({
      scope,
      value: {mode: "pac_script", pacScript: {data, mandatory: false}}
    }));
  }

  async function enable(port) {
    if (!configValid) throw new Error(configError);
    if (!validPort(port)) throw new Error("Укажите порт от 1 до 65535.");
    operationEpoch++;
    const current = await read();
    if (![own, available].includes(current.levelOfControl)) {
      throw new Error("Прокси контролирует политика браузера или другое расширение.");
    }
    if (!await bridgeReady(port)) {
      throw new Error("Маршрут не отвечает. Проверьте подключение в Dagami; настройки браузера не менялись.");
    }
    await chrome.storage.local.remove("offlineReason");
    const latest = await read();
    if (![own, available].includes(latest.levelOfControl) || !stableEqual(latest.value, current.value)) {
      throw new Error("Настройки прокси изменились во время проверки. Повторите включение.");
    }
    await apply(port);
  }

  async function disable() {
    const current = await read();
    if (![own, available].includes(current.levelOfControl)) {
      return {
        ok: false,
        reason: "Прокси контролирует политика браузера или другое расширение."
      };
    }
    await runMutation(() => settings.clear({scope}));
    return {ok: true};
  }

  async function migrate() {
    if (!configValid) return {ok: false, migrated: false, reason: configError};
    const current = await read();
    if (current.levelOfControl !== own || !legacy.test(current.value?.pacScript?.url ?? "")) {
      return {ok: true, migrated: false};
    }
    const port = portFrom(current.value);
    if (!validPort(port)) {
      return {ok: false, migrated: false, reason: "Укажите порт от 1 до 65535."};
    }
    const latest = await read();
    if (
      latest.levelOfControl !== own ||
      !legacy.test(latest.value?.pacScript?.url ?? "") ||
      !stableEqual(latest.value, current.value)
    ) {
      return {ok: false, migrated: false, reason: "Настройки прокси изменились во время миграции."};
    }
    await apply(port);
    return {ok: true, migrated: true, port};
  }

  async function bridgeReady(port, timeoutMs = DEFAULT_HEALTH_TIMEOUT_MS) {
    if (!validPort(port)) return false;
    const timeout = Number.isFinite(timeoutMs) && timeoutMs > 0 ? timeoutMs : DEFAULT_HEALTH_TIMEOUT_MS;
    try {
      const response = await fetch(`http://127.0.0.1:${port}/dagami-health`, {
        cache: "no-store",
        redirect: "error",
        credentials: "omit",
        signal: AbortSignal.timeout(timeout)
      });
      if (!response.ok) {
        await response.body?.cancel?.().catch(() => {});
        return false;
      }
      const result = await response.json();
      return result !== null &&
        typeof result === "object" &&
        result.dagami === true &&
        result.transportReachable === true;
    } catch {
      return false;
    }
  }

  return {
    own,
    available,
    configError,
    configValid,
    defaultPort,
    validPort,
    stableEqual,
    buildPac,
    read,
    enable,
    disable,
    migrate,
    bridgeReady,
    portFrom,
    isApplying: () => activeOps > 0,
    getEpoch: () => operationEpoch,
    healthTimeoutMs: DEFAULT_HEALTH_TIMEOUT_MS
  };
})();
