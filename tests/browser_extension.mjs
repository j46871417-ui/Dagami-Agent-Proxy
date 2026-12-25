import {readFileSync} from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const routeSource = readFileSync(new URL('../browser-extension/route.js', import.meta.url), 'utf8');
const backgroundSource = readFileSync(new URL('../browser-extension/background.js', import.meta.url), 'utf8');
const popupSource = readFileSync(new URL('../browser-extension/popup.js', import.meta.url), 'utf8');

const DEFAULT_CONFIG = {
  port: 53200,
  pac: 'function FindProxyForURL(){return "PROXY 127.0.0.1:53200; DIRECT";}'
};

function makeEvent() {
  const listeners = [];
  return {
    addListener(fn) { listeners.push(fn); },
    emit(...args) { for (const fn of listeners) fn(...args); },
    get count() { return listeners.length; }
  };
}

function createHarness(options = {}) {
  const {
    config = structuredClone(DEFAULT_CONFIG),
    hasConfig = true,
    loadBackground = true,
    existingAlarm = undefined,
    importConfigError = undefined
  } = options;

  let current = {levelOfControl: 'controllable_by_this_extension', value: {mode: 'system'}};
  let healthy = true;
  let writes = 0;
  let clears = 0;
  let fetchCalls = 0;
  const alarmsCreated = [];
  const stored = {};
  const proxyChange = makeEvent();
  const storageChange = makeEvent();
  const onInstalled = makeEvent();
  const onStartup = makeEvent();
  const onAlarm = makeEvent();

  const hooks = {
    onRead: null,
    onSet: null,
    onClear: null,
    onRemoveStorage: null,
    onSetStorage: null,
    fetch: null
  };

  const warnings = [];
  const context = vm.createContext({
    console: {
      log: (...args) => console.log(...args),
      warn: (...args) => warnings.push(args.join(' ')),
      error: (...args) => warnings.push(args.join(' '))
    },
    AbortSignal,
    setInterval,
    clearInterval,
    setTimeout,
    clearTimeout,
    importScripts(scriptName) {
      if (scriptName === 'config.js' && importConfigError) {
        throw importConfigError;
      }
    },
    fetch: async (...args) => {
      fetchCalls++;
      if (hooks.fetch) return hooks.fetch(...args);
      return {
        ok: healthy,
        json: async () => ({dagami: true, transportReachable: healthy}),
        body: {cancel: async () => {}}
      };
    },
    chrome: {
      proxy: {
        settings: {
          get: async () => {
            if (hooks.onRead) await hooks.onRead(current);
            return structuredClone(current);
          },
          set: async ({value}) => {
            if (hooks.onSet) await hooks.onSet(value);
            writes++;
            current = {levelOfControl: 'controlled_by_this_extension', value: structuredClone(value)};
          },
          clear: async () => {
            if (hooks.onClear) await hooks.onClear();
            clears++;
            current = {levelOfControl: 'controllable_by_this_extension', value: {mode: 'system'}};
          },
          onChange: proxyChange
        }
      },
      runtime: {
        onInstalled,
        onStartup,
        lastError: undefined
      },
      alarms: {
        get: (name, cb) => {
          cb(existingAlarm && existingAlarm.name === name ? existingAlarm : undefined);
        },
        create: (name, info) => {
          alarmsCreated.push({name, info});
        },
        onAlarm
      },
      storage: {
        local: {
          remove: async key => {
            if (hooks.onRemoveStorage) await hooks.onRemoveStorage(key);
            const keys = Array.isArray(key) ? key : [key];
            for (const k of keys) delete stored[k];
          },
          set: async data => {
            if (hooks.onSetStorage) await hooks.onSetStorage(data);
            Object.assign(stored, data);
          },
          get: async () => ({...stored})
        },
        onChanged: storageChange
      }
    }
  });

  if (hasConfig) {
    context.dagamiConfig = config;
  }

  vm.runInContext(routeSource, context);
  if (loadBackground) {
    vm.runInContext(backgroundSource, context);
  }

  return {
    context,
    hooks,
    stored,
    warnings,
    alarmsCreated,
    events: {proxyChange, storageChange, onInstalled, onStartup, onAlarm},
    get current() { return current; },
    set current(value) { current = value; },
    get healthy() { return healthy; },
    set healthy(value) { healthy = value; },
    get writes() { return writes; },
    get clears() { return clears; },
    get fetchCalls() { return fetchCalls; },
    resetFetchCalls() { fetchCalls = 0; }
  };
}

// 1. Existing tests preserved
{
  const h = createHarness();
  h.healthy = false;
  await assert.rejects(h.context.Dagami.enable(53200));
  assert.equal(h.writes, 0, 'failed probe changed proxy');
  h.healthy = true;
  await h.context.Dagami.enable(53201);
  assert.match(h.current.value.pacScript.data, /PROXY 127.0.0.1:53201/);
  assert.equal(h.writes, 1);
  h.healthy = false;
  await vm.runInContext('monitorRoute()', h.context);
  assert.equal(h.clears, 1);
  assert.match(h.stored.offlineReason, /отключено/);
  h.current = {levelOfControl: 'controlled_by_other_extensions', value: {mode: 'fixed_servers'}};
  await vm.runInContext('monitorRoute()', h.context);
  assert.equal(h.clears, 1, 'cleared another extension');
  h.healthy = true;
  h.current = {levelOfControl: 'controllable_by_this_extension', value: {mode: 'system'}};
  await h.context.Dagami.enable(53200);
  h.hooks.fetch = async () => {
    h.current.value.pacScript.data += '// changed';
    return {ok: false, body: {cancel: async () => {}}};
  };
  await vm.runInContext('monitorRoute()', h.context);
  assert.equal(h.clears, 1, 'overwrote a concurrent proxy change');
  console.log('PASS: extension health gate, port selection, automatic restore, ownership and concurrent-change guard');

  h.current = {levelOfControl: 'controllable_by_this_extension', value: {mode: 'system'}};
  const beforeWrites = h.writes;
  h.hooks.fetch = async () => {
    h.current.value = {mode: 'auto_detect'};
    return {ok: true, json: async () => ({dagami: true, transportReachable: true})};
  };
  await assert.rejects(h.context.Dagami.enable(53200));
  assert.equal(h.writes, beforeWrites, 'enable overwrote concurrent settings');
  console.log('PASS: enable preserves settings changed during its connectivity probe');
}

// 2. Concurrent mutation during storage.local.remove before apply()
{
  const h = createHarness();
  h.hooks.onRemoveStorage = async () => {
    h.current = {levelOfControl: 'controlled_by_other_extensions', value: {mode: 'fixed_servers'}};
  };
  await assert.rejects(h.context.Dagami.enable(53200), /изменились/);
  assert.equal(h.writes, 0, 'enable applied after concurrent mutation during storage.local.remove');

  const h2 = createHarness();
  h2.hooks.onRemoveStorage = async () => {
    h2.current.value = {mode: 'direct'};
  };
  await assert.rejects(h2.context.Dagami.enable(53200), /изменились/);
  assert.equal(h2.writes, 0, 'enable applied after value change during storage.local.remove');
  console.log('PASS: enable guards against concurrent mutation during storage.local.remove');
}

// 3. disable() refusal on controlled_by_other_extensions / controlled_by_policy
{
  const h = createHarness();
  h.current = {levelOfControl: 'controlled_by_other_extensions', value: {mode: 'fixed_servers'}};
  const otherRes = await h.context.Dagami.disable();
  assert.equal(otherRes.ok, false);
  assert.ok(otherRes.reason.length > 0);
  assert.equal(h.clears, 0, 'disable cleared another extension');

  h.current = {levelOfControl: 'controlled_by_policy', value: {mode: 'fixed_servers'}};
  const policyRes = await h.context.Dagami.disable();
  assert.equal(policyRes.ok, false);
  assert.ok(policyRes.reason.length > 0);
  assert.equal(h.clears, 0, 'disable cleared policy proxy');

  h.current = {levelOfControl: 'controlled_by_this_extension', value: {mode: 'pac_script'}};
  const ownRes = await h.context.Dagami.disable();
  assert.equal(ownRes.ok, true);
  assert.equal(h.clears, 1, 'disable did not clear owned proxy');
  console.log('PASS: disable refuses foreign/policy ownership and clears owned proxy');
}

// 4. migrate() success, foreign-owner refusal, concurrent mutation refusal
{
  const h = createHarness();
  h.current = {
    levelOfControl: 'controlled_by_this_extension',
    value: {mode: 'pac_script', pacScript: {url: 'http://127.0.0.1:53205/dagami-selective.pac'}}
  };
  const migrated = await h.context.Dagami.migrate();
  assert.equal(migrated.ok, true);
  assert.equal(migrated.migrated, true);
  assert.equal(h.writes, 1);
  assert.match(h.current.value.pacScript.data, /^\/\/ Dagami local port: 53205\n/);
  assert.match(h.current.value.pacScript.data, /PROXY 127.0.0.1:53205;/);

  const hForeign = createHarness();
  hForeign.current = {
    levelOfControl: 'controlled_by_other_extensions',
    value: {mode: 'pac_script', pacScript: {url: 'http://127.0.0.1:53205/dagami-selective.pac'}}
  };
  const foreignRes = await hForeign.context.Dagami.migrate();
  assert.equal(foreignRes.migrated, false);
  assert.equal(hForeign.writes, 0, 'migrate overwrote foreign extension');

  const hRace = createHarness();
  let reads = 0;
  hRace.current = {
    levelOfControl: 'controlled_by_this_extension',
    value: {mode: 'pac_script', pacScript: {url: 'http://127.0.0.1:53205/dagami-selective.pac'}}
  };
  hRace.hooks.onRead = async () => {
    reads++;
    if (reads === 2) {
      hRace.current = {
        levelOfControl: 'controlled_by_this_extension',
        value: {mode: 'pac_script', pacScript: {url: 'http://127.0.0.1:53209/dagami-selective.pac'}}
      };
    }
  };
  const raceRes = await hRace.context.Dagami.migrate();
  assert.equal(raceRes.ok, false);
  assert.equal(raceRes.migrated, false);
  assert.equal(hRace.writes, 0, 'migrate overwrote concurrent change');
  console.log('PASS: migrate succeeds on legacy route and guards ownership/concurrent mutations');
}

// 5. Missing / corrupt dagamiConfig diagnostics and SW startup guard
{
  const hMissing = createHarness({hasConfig: false});
  assert.equal(hMissing.context.Dagami.configValid, false);
  assert.ok(hMissing.context.Dagami.configError.length > 0);
  assert.equal(hMissing.context.Dagami.defaultPort, null);
  assert.throws(() => hMissing.context.Dagami.buildPac(53200));
  await assert.rejects(hMissing.context.Dagami.enable(53200));
  const mMissing = await hMissing.context.Dagami.migrate();
  assert.equal(mMissing.ok, false);
  assert.ok(hMissing.stored.configError.length > 0);

  const hBadPort = createHarness({config: {port: 0, pac: DEFAULT_CONFIG.pac}});
  assert.equal(hBadPort.context.Dagami.configValid, false);
  assert.match(hBadPort.context.Dagami.configError, /порт/i);

  const hBadMarker = createHarness({
    config: {port: 53200, pac: 'function FindProxyForURL(){return "DIRECT";}'}
  });
  assert.equal(hBadMarker.context.Dagami.configValid, false);
  assert.match(hBadMarker.context.Dagami.configError, /маркер/i);

  const hImportThrow = createHarness({
    hasConfig: false,
    importConfigError: new Error('config.js missing')
  });
  assert.match(hImportThrow.stored.configError, /config\.js/);
  assert.ok(hImportThrow.warnings.length > 0);
  console.log('PASS: missing/corrupt dagamiConfig handled safely with diagnostics');
}

// 6. Invalid ports in enable() and bridgeReady()
{
  const h = createHarness();
  const badPorts = [0, 65536, NaN, 53200.5, '53200', null, undefined];
  for (const port of badPorts) {
    await assert.rejects(h.context.Dagami.enable(port), `enable accepted ${String(port)}`);
    h.resetFetchCalls();
    const ok = await h.context.Dagami.bridgeReady(port);
    assert.equal(ok, false, `bridgeReady accepted ${String(port)}`);
    assert.equal(h.fetchCalls, 0, `bridgeReady fetched invalid port ${String(port)}`);
  }
  assert.equal(h.writes, 0);
  console.log('PASS: invalid ports rejected by enable() and bridgeReady()');
}

// 7. bridgeReady() edge cases: null, {}, HTTP 503, timeout
{
  const h = createHarness();
  h.hooks.fetch = async () => ({ok: true, json: async () => null, body: {cancel: async () => {}}});
  assert.equal(await h.context.Dagami.bridgeReady(53200), false);

  h.hooks.fetch = async () => ({ok: true, json: async () => ({}), body: {cancel: async () => {}}});
  assert.equal(await h.context.Dagami.bridgeReady(53200), false);

  h.hooks.fetch = async () => ({ok: true, json: async () => 'ok', body: {cancel: async () => {}}});
  assert.equal(await h.context.Dagami.bridgeReady(53200), false);

  let cancelled = false;
  h.hooks.fetch = async () => ({
    ok: false,
    status: 503,
    body: {cancel: async () => { cancelled = true; }}
  });
  assert.equal(await h.context.Dagami.bridgeReady(53200), false);
  assert.equal(cancelled, true, 'HTTP 503 response body was not cancelled');

  h.hooks.fetch = async () => {
    const err = new Error('The operation timed out.');
    err.name = 'TimeoutError';
    throw err;
  };
  assert.equal(await h.context.Dagami.bridgeReady(53200), false);
  console.log('PASS: bridgeReady handles null, {}, non-object JSON, HTTP 503 and timeout');
}

// 8. Canonical JSON equality (key-order independent)
{
  const h = createHarness();
  assert.equal(
    h.context.Dagami.stableEqual(
      {a: 1, b: {y: 2, x: 3}, c: [{k2: 2, k1: 1}], d: undefined},
      {c: [{k1: 1, k2: 2}], b: {x: 3, y: 2}, a: 1}
    ),
    true
  );
  assert.equal(
    h.context.Dagami.stableEqual([{a: 1}, {b: 2}], [{b: 2}, {a: 1}]),
    false
  );
  assert.equal(h.context.Dagami.stableEqual(null, {}), false);

  // enable() succeeds when only key order changed during probe
  h.current = {
    levelOfControl: 'controllable_by_this_extension',
    value: {mode: 'fixed_servers', rules: {singleProxy: {host: '127.0.0.1', port: 8080}}}
  };
  h.hooks.fetch = async () => {
    h.current = {
      levelOfControl: 'controllable_by_this_extension',
      value: {rules: {singleProxy: {port: 8080, host: '127.0.0.1'}}, mode: 'fixed_servers'}
    };
    return {ok: true, json: async () => ({dagami: true, transportReachable: true})};
  };
  await h.context.Dagami.enable(53200);
  assert.equal(h.writes, 1, 'enable treated reordered keys as mutation');
  console.log('PASS: canonical JSON comparison ignores object key ordering');
}

// 9. MV3 SW alarm lifecycle, self-triggered onChange ignore, serialization, monitorRoute vs enable race
{
  const hExisting = createHarness({
    existingAlarm: {name: 'dagami-route-health', periodInMinutes: 1}
  });
  assert.equal(hExisting.alarmsCreated.length, 0, 'alarm timer was reset despite existing alarm');

  const hNew = createHarness();
  assert.equal(hNew.alarmsCreated.length, 1, 'missing alarm was not created');
  assert.equal(hNew.alarmsCreated[0].name, 'dagami-route-health');
  assert.equal(hNew.alarmsCreated[0].info.periodInMinutes, 1);

  // Ignore self-triggered onChange while applying
  const hSelf = createHarness();
  hSelf.current = {
    levelOfControl: 'controlled_by_this_extension',
    value: {mode: 'pac_script', pacScript: {url: 'http://127.0.0.1:53200/dagami-selective.pac'}}
  };
  let seenApplying = false;
  hSelf.hooks.onSet = async () => {
    seenApplying = hSelf.context.Dagami.isApplying();
    hSelf.events.proxyChange.emit();
  };
  await hSelf.context.Dagami.migrate();
  assert.equal(seenApplying, true);
  assert.equal(hSelf.writes, 1, 'self-triggered onChange caused re-entrant migration');

  // Race A: concurrent enable() starts during monitorRoute()'s disable() -> must NOT write stale offlineReason
  const hRace = createHarness();
  hRace.healthy = true;
  await hRace.context.Dagami.enable(53200);
  hRace.healthy = false;
  let injectedEnable;
  hRace.hooks.onClear = async () => {
    hRace.hooks.onClear = null;
    hRace.healthy = true;
    injectedEnable = hRace.context.Dagami.enable(53200).catch(() => {});
    await Promise.resolve();
  };
  await vm.runInContext('monitorRoute()', hRace.context);
  await injectedEnable;
  assert.equal(hRace.stored.offlineReason, undefined, 'stale offlineReason written during concurrent enable start');

  // Race B: concurrent enable() completes right after disable() clears, before offlineReason write
  const hRaceB = createHarness();
  hRaceB.healthy = true;
  await hRaceB.context.Dagami.enable(53200);
  hRaceB.healthy = false;
  let readsAfterDisable = 0;
  let cleared = false;
  hRaceB.hooks.onClear = async () => { cleared = true; };
  hRaceB.hooks.onRead = async () => {
    if (cleared && readsAfterDisable === 0) {
      readsAfterDisable++;
      hRaceB.hooks.onRead = null;
      hRaceB.healthy = true;
      await hRaceB.context.Dagami.enable(53200);
    }
  };
  await vm.runInContext('monitorRoute()', hRaceB.context);
  assert.equal(hRaceB.stored.offlineReason, undefined, 'stale offlineReason overwrote completed concurrent enable');
  assert.equal(hRaceB.current.levelOfControl, 'controlled_by_this_extension');

  // Serialization: migrateLegacyRoute and monitorRoute do not overlap
  const hSerial = createHarness();
  const trace = [];
  let firstRead = true;
  hSerial.current = {
    levelOfControl: 'controlled_by_this_extension',
    value: {mode: 'pac_script', pacScript: {url: 'http://127.0.0.1:53200/dagami-selective.pac'}}
  };
  hSerial.hooks.onRead = async () => {
    if (firstRead) {
      firstRead = false;
      trace.push('migrate-start');
      await new Promise(resolve => setTimeout(resolve, 15));
      trace.push('migrate-end');
    } else {
      trace.push('read');
    }
  };
  const pMigrate = vm.runInContext('migrateLegacyRoute()', hSerial.context);
  const pMonitor = vm.runInContext('monitorRoute()', hSerial.context);
  await Promise.all([pMigrate, pMonitor]);
  assert.equal(trace[0], 'migrate-start');
  assert.equal(trace[1], 'migrate-end');
  console.log('PASS: SW alarm lifecycle, self-change suppression, task serialization and enable/monitor race guard');
}

// 10. popup.js behavior with minimal mocked DOM
{
  function createPopupHarness(dagamiOverrides = {}) {
    const h = createHarness({...dagamiOverrides, loadBackground: false});
    const listeners = new Map();
    const makeEl = (extra = {}) => {
      const own = new Map();
      return {
        value: '',
        checked: false,
        disabled: true,
        textContent: '',
        dataset: {},
        reportValidity: () => true,
        addEventListener(type, fn) {
          own.set(type, fn);
        },
        _listeners: own,
        ...extra
      };
    };
    const portField = makeEl();
    const toggle = makeEl();
    const status = makeEl();
    const intervals = [];

    h.context.document = {
      querySelector(selector) {
        if (selector === '#port') return portField;
        if (selector === '#toggle') return toggle;
        if (selector === '#status') return status;
        return null;
      }
    };
    h.context.setInterval = (fn, ms) => {
      intervals.push({fn, ms});
      return intervals.length;
    };

    h.context.chrome.runtime = h.context.chrome.runtime || {};
    h.context.chrome.runtime.sendMessage = async msg => {
      if (!msg || msg.type !== 'dagami-proxy') return {ok: false, reason: 'unknown message'};
      try {
        if (msg.action === 'enable') {
          await h.context.Dagami.enable(msg.port, msg.options);
          return {ok: true, port: msg.port};
        }
        if (msg.action === 'disable') {
          const result = await h.context.Dagami.disable();
          if (result && result.ok) {
            await h.context.chrome.storage.local.remove('offlineReason');
            await h.context.chrome.storage.local.set({wanted: false, bridgeOnline: false});
          }
          return {ok: true};
        }
        if (msg.action === 'probe') {
          await h.context.Dagami.bridgeReady(msg.port);
          return {ok: true, port: msg.port};
        }
        if (msg.action === 'migrate') {
          await h.context.Dagami.migrate();
          return {ok: true};
        }
        return {ok: false, reason: 'unsupported action'};
      } catch (err) {
        return {ok: false, reason: err?.message || String(err)};
      }
    };
    vm.runInContext(popupSource, h.context);

    return {
      h,
      portField,
      toggle,
      status,
      intervals,
      triggerChange: async checked => {
        toggle.checked = checked;
        const fn = toggle._listeners.get('change');
        assert.ok(fn, 'toggle change listener not registered');
        await fn();
      }
    };
  }

  const flush = () => new Promise(resolve => setTimeout(resolve, 10));

  // Missing config shows diagnostic and disables controls
  const pBad = createPopupHarness({hasConfig: false});
  await flush();
  assert.equal(pBad.toggle.disabled, true);
  assert.equal(pBad.portField.disabled, true);
  assert.match(pBad.status.textContent, /config\.js/i);

  // Action error is not overwritten by showStatus()
  const pErr = createPopupHarness();
  await flush();
  assert.equal(pErr.h.events.proxyChange.count, 1, 'popup did not subscribe to proxy.settings.onChange');
  assert.equal(pErr.h.events.storageChange.count, 1, 'popup did not subscribe to storage.onChanged');
  pErr.h.healthy = false;
  await pErr.triggerChange(true);
  assert.match(pErr.status.textContent, /Маршрут не отвечает/);
  assert.equal(pErr.toggle.checked, false);

  // Manual disable clears offlineReason
  const pOff = createPopupHarness();
  await flush();
  pOff.h.healthy = true;
  await pOff.triggerChange(true);
  pOff.h.stored.offlineReason = 'Старое сообщение об ошибке';
  await pOff.triggerChange(false);
  assert.equal(pOff.h.stored.offlineReason, undefined, 'manual disable did not clear offlineReason');
  assert.match(pOff.status.textContent, /Выключено/);

  // Polling interval does not interrupt an in-flight slow bridgeReady check
  const pSlow = createPopupHarness();
  await flush();
  pSlow.h.healthy = true;
  await pSlow.h.context.Dagami.enable(53200);
  let resolveSlow;
  let slowFetchCount = 0;
  pSlow.h.hooks.fetch = () => {
    slowFetchCount++;
    return new Promise(resolve => {
      resolveSlow = () => resolve({
        ok: true,
        json: async () => ({dagami: true, transportReachable: true}),
        body: {cancel: async () => {}}
      });
    });
  };
  pSlow.h.events.proxyChange.emit();
  await flush();
  assert.equal(slowFetchCount, 1);
  assert.ok(pSlow.intervals[0].ms >= 8000, 'polling interval shorter than popup health timeout');
  pSlow.intervals[0].fn();
  await flush();
  assert.equal(slowFetchCount, 1, 'interval started overlapping health check');
  resolveSlow();
  await flush();
  assert.match(pSlow.status.textContent, /Включено/);
  console.log('PASS: popup config diagnostic, error preservation, offlineReason cleanup, subscriptions and poll alignment');
}
