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
    return validPort(port) ? port : null;
  }

  const defaultOptions = {full: false, strict: false, reconnect: false};
  function normalizeOptions(raw) {
    return {full: raw?.full === true, strict: raw?.strict === true, reconnect: raw?.reconnect === true};
  }

  function optionsFrom(value) {
    const match = /\n\/\/ Dagami mode: (selective|full) (fallback|strict)\r?\n/.exec(value?.pacScript?.data ?? "");
    return normalizeOptions({full: match?.[1] === "full", strict: match?.[2] === "strict"});
  }

  // Keep loopback, local hostnames and private address literals outside full mode.
  function isPrivateHost(host) {
    let h = String(host || "").toLowerCase().replace(/^\[|\]$/g, "").replace(/\.+$/, "");
    if (!h || h === "localhost" || /\.(localhost|local|lan|internal)$/.test(h)) return true;
    if (h.includes(":")) {
      if (h.startsWith("::ffff:")) {
        const mapped = h.slice(7);
        if (mapped.includes(".")) return isPrivateHost(mapped);
        const pair = /^([0-9a-f]{1,4}):([0-9a-f]{1,4})$/.exec(mapped);
        if (pair) {
          const upper = parseInt(pair[1], 16), lower = parseInt(pair[2], 16);
          return isPrivateHost([upper >> 8, upper & 255, lower >> 8, lower & 255].join("."));
        }
      }
      return h === "::" || h === "::1" || /^(fc|fd|fe[89ab]|ff)/.test(h);
    }
    if (!h.includes(".")) return true;
    const match = /^(\d+)\.(\d+)\.(\d+)\.(\d+)$/.exec(h);
    if (!match) return false;
    const a = Number(match[1]), b = Number(match[2]);
    return a === 0 || a === 10 || a === 127 || (a === 169 && b === 254) ||
      (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168) ||
      (a === 100 && b >= 64 && b <= 127) || a >= 224;
  }

  function buildPac(port, rawOptions = defaultOptions) {
    if (!configValid) throw new Error(configError);
    if (!validPort(port)) throw new Error("Укажите порт от 1 до 65535.");
    const marker = `PROXY 127.0.0.1:${config.port};`;
    if (!config.pac.includes(marker)) {
      throw new Error(`В конфигурации расширения (config.js) не найден маркер ${marker}.`);
    }
    const options = normalizeOptions(rawOptions);
    const directive = `PROXY 127.0.0.1:${port}${options.strict ? "" : "; DIRECT"}`;
    const pac = options.full
      ? `${isPrivateHost.toString()}\nfunction FindProxyForURL(url, host) {\n  return isPrivateHost(host) ? "DIRECT" : "${directive}";\n}\n`
      : config.pac.split(`${marker} DIRECT`).join(directive);
    return `// Dagami local port: ${port}\n// Dagami mode: ${options.full ? "full" : "selective"} ${options.strict ? "strict" : "fallback"}\n${pac}`;
  }

  function apply(port, options = defaultOptions) {
    const data = buildPac(port, options);
    return runMutation(() => settings.set({
      scope,
      value: {mode: "pac_script", pacScript: {data, mandatory: options.strict === true}}
    }));
  }

  async function enable(port, rawOptions = defaultOptions, discover = false) {
    if (!configValid) throw new Error(configError);
    if (!validPort(port)) throw new Error("Укажите порт от 1 до 65535.");
    operationEpoch++;
    const current = await read();
    if (![own, available].includes(current.levelOfControl)) {
      throw new Error("Прокси контролирует политика браузера или другое расширение.");
    }
    const options = normalizeOptions(rawOptions);
    const probe = discover ? await discoverBridge(port) : await probePort(port);
    if (!probe.ready) {
      throw new Error("Маршрут не отвечает. Проверьте подключение в Dagami; настройки браузера не менялись.");
    }
    await chrome.storage.local.remove("offlineReason");
    const latest = await read();
    if (![own, available].includes(latest.levelOfControl) || !stableEqual(latest.value, current.value)) {
      throw new Error("Настройки прокси изменились во время проверки. Повторите включение.");
    }
    await apply(probe.port, options);
    await chrome.storage.local.set({port: probe.port, routeOptions: options, wanted: true, checkedAt: Date.now(), latencyMs: probe.latencyMs, bridgeOnline: true});
    return probe;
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
    if (current.levelOfControl !== own) {
      return {ok: true, migrated: false};
    }
    const port = portFrom(current.value);
    if (!validPort(port)) {
      return {ok: true, migrated: false};
    }
    const options = optionsFrom(current.value);
    const pac = current.value?.pacScript;
    // A store update may change the bundled domains while an older PAC is active.
    if (pac?.data === buildPac(port, options) && Boolean(pac.mandatory) === options.strict) {
      return {ok: true, migrated: false};
    }
    const latest = await read();
    if (
      latest.levelOfControl !== own ||
      !stableEqual(latest.value, current.value)
    ) {
      return {ok: false, migrated: false, reason: "Настройки прокси изменились во время миграции."};
    }
    await apply(port, options);
    await chrome.storage.local.set({port});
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

  async function probePort(port, timeoutMs = DEFAULT_HEALTH_TIMEOUT_MS) {
    const started = Date.now();
    const ready = await bridgeReady(port, timeoutMs);
    return {ready, port, latencyMs: Date.now() - started};
  }

  async function discoverBridge(port) {
    if (!validPort(port)) return {ready: false, port, latencyMs: 0};
    const first = await probePort(port);
    if (first.ready) return first;
    const advertised = await Promise.all([53210,53211,53212].map(async discoveryPort => {
      try {
        const response = await fetch(`http://127.0.0.1:${discoveryPort}/dagami-discovery`, {
          cache: "no-store", redirect: "error", credentials: "omit",
          signal: AbortSignal.timeout(1500)
        });
        if (!response.ok) return [];
        const data = await response.json();
        return data?.dagamiDiscovery === true && Array.isArray(data.ports)
          ? data.ports.filter(validPort).slice(0, 32) : [];
      } catch { return []; }
    }));
    const candidates = [...new Set([...advertised.flat(), ...[port, defaultPort]
      .filter(validPort)
      .flatMap(base => Array.from({length: 10}, (_, offset) => base + offset))]
      .filter(candidate => validPort(candidate) && candidate !== port))];
    const publishedPorts = new Set(advertised.flat());
    const results = await Promise.all(candidates.map(candidate =>
      probePort(candidate, publishedPorts.has(candidate) ? DEFAULT_HEALTH_TIMEOUT_MS : 3500)));
    return results.find(result => result.ready) || first;
  }

  function classifyHost(host, options) {
    const normalized = String(host || "").toLowerCase().replace(/\.+$/, "");
    if (isPrivateHost(normalized)) return false;
    if (normalizeOptions(options).full) return true;
    // The catalog is generated locally. Match its exact and suffix host tests.
    const matches = [...config.pac.matchAll(/host === "([a-z0-9.-]+)"( \|\| dnsDomainIs\(host, "\.[a-z0-9.-]+"\))?/g)];
    return matches.some(([, domain, suffix]) => normalized === domain || (suffix && normalized.endsWith("." + domain)));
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
    normalizeOptions,
    optionsFrom,
    classifyHost,
    probePort,
    discoverBridge,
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
