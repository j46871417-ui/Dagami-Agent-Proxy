/**
 * Dagami Proxy — standalone page geo-unlock hook (MAIN world content script).
 *
 * Runs at `document_start`, before application scripts, independently of
 * whether the desktop Dagami Proxy bridge is running:
 *   1. https://flow.google.com     — flips the country/account availability
 *      flag in `batchexecute` RPC `cPZSdc` and adjusts chunk length prefixes.
 *   2. https://www.flowmusic.app   — rewrites blocked `ssr.country` in
 *      `#__NEXT_DATA__` / `window.__NEXT_DATA__` / `/_next/data/*.json`, sends
 *      `x-country-override: US` on `/__api/*`, and normalizes regional flags.
 *   3. https://aistudio.google.com — intercepts `MakerSuiteService/GetLoggingContext`
 *      when it fails with gRPC `PERMISSION_DENIED` ("Region not supported."),
 *      suppressing the client redirect to `/docs/available-regions`, and flags
 *      downstream server-side 403 geo-blocks in popup diagnostics.
 */
(() => {
  'use strict';

  const FLOW_ORIGIN = 'https://flow.google.com';
  const FLOW_CONFIG_PATH = '/_/AiSandboxAngularFrontend/data/batchexecute';
  const FLOW_CONFIG_RPC_ID = 'cPZSdc';
  const FLOW_TOOL_AVAILABILITY_RPC_ID = 'KV2T2d';
  const FLOW_TOOL_STATUS_AVAILABLE = 1;
  const FLOW_TOOL_STATUS_BLOCKED = new Set([4, 5, 6, 7, 8]);

  const CONFIG_FLAG_INDEX = 30;
  const FLAG_SEARCH_WINDOW = 10;
  const LENGTH_TOLERANCE = 2;

  const FLOWMUSIC_ORIGINS = new Set(['https://flowmusic.app', 'https://www.flowmusic.app']);
  const FLOWMUSIC_BLOCKED_COUNTRIES = new Set(['AF', 'BY', 'CN', 'CU', 'IR', 'KP', 'RU', 'SY']);
  const FLOWMUSIC_OVERRIDE_COUNTRY = 'US';

  const AISTUDIO_ORIGIN = 'https://aistudio.google.com';
  const AISTUDIO_API_RPC_PREFIX = '/$rpc/google.internal.alkali.applications.makersuite.v1.';
  const AISTUDIO_RPC_PREFIX = `${AISTUDIO_API_RPC_PREFIX}MakerSuiteService/`;
  const AISTUDIO_LOGGING_CONTEXT_SUFFIX = `${AISTUDIO_RPC_PREFIX}GetLoggingContext`;
  // Valid jspb Dmb message: field 1 (owa) = false, field 2 = "B", field 11 = 3.
  const AISTUDIO_LOGGING_CONTEXT_BODY = '[false,"B",null,null,null,null,null,null,null,null,3]';

  const READY_STATE_LOADING = 3;
  const READY_STATE_DONE = 4;

  const STATE_EVENT = 'dagami-unlock:state';
  const REQUEST_EVENT = 'dagami-unlock:request';

  const STATE = {
    armed: 'armed',
    applied: 'applied',
    alreadyEnabled: 'already-enabled',
    noConfigEntry: 'no-config-entry',
    schemaMismatch: 'schema-mismatch',
    frameMismatch: 'frame-length-mismatch',
    serverGeoBlocked: 'server-geo-blocked',
  };

  const fail = (code, message) => Object.assign(Error(message), { code });
  const isFlagLike = (value) => value === null || typeof value === 'boolean';

  function detectSite(origin) {
    if (origin === FLOW_ORIGIN) return 'flow';
    if (FLOWMUSIC_ORIGINS.has(origin)) return 'flowmusic';
    if (origin === AISTUDIO_ORIGIN) return 'aistudio';
    return null;
  }

  /* ===================================================================== Flow */

  function findFlagIndex(payload) {
    if (isFlagLike(payload[CONFIG_FLAG_INDEX])) return CONFIG_FLAG_INDEX;

    const from = Math.max(0, CONFIG_FLAG_INDEX - FLAG_SEARCH_WINDOW);
    const to = Math.min(payload.length - 1, CONFIG_FLAG_INDEX + FLAG_SEARCH_WINDOW);
    const booleans = [];
    const nulls = [];

    for (let index = from; index <= to; index++) {
      if (typeof payload[index] === 'boolean') booleans.push(index);
      else if (payload[index] === null) nulls.push(index);
    }

    const closest = (list) =>
      list.reduce(
        (best, index) =>
          Math.abs(index - CONFIG_FLAG_INDEX) < Math.abs(best - CONFIG_FLAG_INDEX) ? index : best,
        list[0],
      );

    if (booleans.length === 1) return booleans[0];
    if (booleans.length > 1) {
      const nearest = closest(booleans);
      if (booleans.includes(CONFIG_FLAG_INDEX)) return CONFIG_FLAG_INDEX;
      throw fail(
        STATE.schemaMismatch,
        `ambiguous flag field: booleans at ${booleans.join(',')} (nearest ${nearest})`,
      );
    }
    if (nulls.length) return closest(nulls);

    throw fail(STATE.schemaMismatch, 'no boolean or null flag field in the search window');
  }

  function selectLengthUnit(declared, line) {
    const units = [(value) => new TextEncoder().encode(value).length, (value) => value.length];
    return units
      .map((fn) => ({ fn, delta: declared - fn(line) }))
      .filter((candidate) => Math.abs(candidate.delta) <= LENGTH_TOLERANCE)
      .sort((a, b) => Math.abs(a.delta) - Math.abs(b.delta))[0];
  }

  function patchConfigResponse(text) {
    const lines = text.split('\n');
    let before;
    let toolBefore;
    let configPatched = 0;
    let toolPatched = 0;
    let toolSeen = false;

    for (let index = 0; index < lines.length; index++) {
      if (!lines[index].startsWith('[[')) continue;

      let envelope;
      try {
        envelope = JSON.parse(lines[index]);
      } catch {
        continue;
      }
      if (!Array.isArray(envelope)) continue;

      let changed = false;
      for (const entry of envelope) {
        if (!Array.isArray(entry) || entry[0] !== 'wrb.fr') continue;

        if (entry[1] === FLOW_CONFIG_RPC_ID) {
          if (typeof entry[2] !== 'string') {
            throw fail(STATE.schemaMismatch, 'config payload is not a string');
          }

          let payload;
          try {
            payload = JSON.parse(entry[2]);
          } catch {
            throw fail(STATE.schemaMismatch, 'config payload is not valid JSON');
          }
          if (!Array.isArray(payload) || payload.length <= CONFIG_FLAG_INDEX) {
            throw fail(
              STATE.schemaMismatch,
              `expected at least ${CONFIG_FLAG_INDEX + 1} fields, got ${
                Array.isArray(payload) ? payload.length : typeof payload
              }`,
            );
          }

          const flagIndex = findFlagIndex(payload);
          if (configPatched === 0) before = payload[flagIndex];
          payload[flagIndex] = true;
          configPatched++;
          entry[2] = JSON.stringify(payload);
          changed = true;
          continue;
        }

        if (entry[1] === FLOW_TOOL_AVAILABILITY_RPC_ID && typeof entry[2] === 'string') {
          let payload;
          try {
            payload = JSON.parse(entry[2]);
          } catch {
            continue;
          }
          if (!Array.isArray(payload)) continue;
          toolSeen = true;
          const status = payload[0];
          if (FLOW_TOOL_STATUS_BLOCKED.has(status)) {
            if (toolPatched === 0) toolBefore = status;
            payload[0] = FLOW_TOOL_STATUS_AVAILABLE;
            toolPatched++;
            entry[2] = JSON.stringify(payload);
            changed = true;
          }
        }
      }

      if (!changed) continue;

      const originalLine = lines[index].replace(/\r$/, '');
      const declared = Number(lines[index - 1]);
      if (!Number.isFinite(declared)) {
        throw fail(STATE.frameMismatch, `length prefix is not a number: ${lines[index - 1]}`);
      }

      const unit = selectLengthUnit(declared, originalLine);
      if (!unit) {
        throw fail(
          STATE.frameMismatch,
          `prefix ${declared} does not match the chunk (${originalLine.length} chars / ${
            new TextEncoder().encode(originalLine).length
          } bytes)`,
        );
      }

      const patchedLine = JSON.stringify(envelope);
      const newLength = unit.fn(patchedLine) + unit.delta;
      if (!Number.isFinite(newLength) || newLength < 0) {
        throw fail(STATE.frameMismatch, `cannot compute a new length prefix (${newLength})`);
      }

      lines[index - 1] = String(newLength);
      lines[index] = patchedLine;
    }

    return {
      body: configPatched || toolPatched ? lines.join('\n') : text,
      before,
      toolBefore,
      patched: configPatched + toolPatched,
      configPatched,
      toolPatched,
      toolSeen,
    };
  }

  /* =============================================================== Flow Music */

  function patchFlowMusicObjectFlags(target) {
    let patched = 0;
    if (!target || typeof target !== 'object') return patched;

    const candidates = [target, target.user, target.profile, target.data].filter(
      (obj) => obj && typeof obj === 'object',
    );
    const seen = new Set();

    for (const obj of candidates) {
      if (seen.has(obj)) continue;
      seen.add(obj);

      if (obj.is_in_restricted_remix_region === true) {
        obj.is_in_restricted_remix_region = false;
        patched++;
      }
      if (obj.is_top_up_available_in_region === false) {
        obj.is_top_up_available_in_region = true;
        patched++;
      }
    }

    return patched;
  }

  function patchFlowMusicNextData(data) {
    let patched = 0;
    let before;
    let alreadySupported = false;

    if (!data || typeof data !== 'object') {
      return { data, patched, before, alreadySupported };
    }

    const seenObjects = new Set();
    const seenSsr = new Set();

    function inspectSsr(ssr) {
      if (!ssr || typeof ssr !== 'object' || seenSsr.has(ssr)) return;
      seenSsr.add(ssr);

      if (typeof ssr.country === 'string') {
        const normalized = ssr.country.trim().toUpperCase();
        if (FLOWMUSIC_BLOCKED_COUNTRIES.has(normalized)) {
          if (before === undefined) before = ssr.country;
          ssr.country = FLOWMUSIC_OVERRIDE_COUNTRY;
          patched++;
        } else if (normalized.length > 0) {
          if (before === undefined) before = ssr.country;
          alreadySupported = true;
        }
      }
    }

    function walk(node, depth) {
      if (!node || typeof node !== 'object' || depth > 6 || seenObjects.has(node)) return;
      seenObjects.add(node);
      if (Array.isArray(node)) return;

      if (node.ssr && typeof node.ssr === 'object') {
        inspectSsr(node.ssr);
      }

      if (Array.isArray(node.dehydratedState?.queries)) {
        for (const query of node.dehydratedState.queries) {
          patched += patchFlowMusicObjectFlags(query?.state?.data);
        }
      }

      for (const key of ['props', 'initialProps', 'pageProps']) {
        if (node[key] && typeof node[key] === 'object') {
          walk(node[key], depth + 1);
        }
      }
    }

    walk(data, 0);
    return { data, patched, before, alreadySupported };
  }

  function patchFlowMusicApiResponse(pathname, text) {
    if (typeof text !== 'string' || !text.length) {
      return { body: text, patched: 0, before: undefined, alreadySupported: false };
    }
    const trimmed = text.trimStart();
    if (!trimmed.startsWith('{') && !trimmed.startsWith('[')) {
      return { body: text, patched: 0, before: undefined, alreadySupported: false };
    }

    let parsed;
    try {
      parsed = JSON.parse(text);
    } catch {
      return { body: text, patched: 0, before: undefined, alreadySupported: false };
    }

    if (pathname.startsWith('/_next/data/') && pathname.endsWith('.json')) {
      const result = patchFlowMusicNextData(parsed);
      return {
        body: result.patched ? JSON.stringify(result.data) : text,
        patched: result.patched,
        before: result.before,
        alreadySupported: result.alreadySupported,
      };
    }

    if (pathname.startsWith('/__api/')) {
      const patched = patchFlowMusicObjectFlags(parsed);
      return {
        body: patched ? JSON.stringify(parsed) : text,
        patched,
        before: undefined,
        alreadySupported: false,
      };
    }

    return { body: text, patched: 0, before: undefined, alreadySupported: false };
  }

  /* ================================================================ AI Studio */

  function isAiStudioLoggingContextUrl(rawUrl, baseHref = `${AISTUDIO_ORIGIN}/`) {
    try {
      const target = new URL(rawUrl, baseHref);
      return target.origin === AISTUDIO_ORIGIN && target.pathname.endsWith(AISTUDIO_LOGGING_CONTEXT_SUFFIX);
    } catch {
      return false;
    }
  }

  function isAiStudioMakerSuiteRpcUrl(rawUrl, baseHref = `${AISTUDIO_ORIGIN}/`) {
    try {
      const target = new URL(rawUrl, baseHref);
      return target.origin === AISTUDIO_ORIGIN && target.pathname.startsWith(AISTUDIO_API_RPC_PREFIX);
    } catch {
      return false;
    }
  }

  function isAiStudioRegionDenied(status, body) {
    if (typeof body !== 'string' || !body.includes('Region not supported.')) return false;

    try {
      const parsed = JSON.parse(body);
      if (Array.isArray(parsed)) {
        return parsed[0] === 7 && typeof parsed[1] === 'string' && parsed[1].includes('Region not supported.');
      }
      if (parsed && typeof parsed === 'object') {
        const message = parsed?.error?.message || parsed?.message;
        return typeof message === 'string' && message.includes('Region not supported.');
      }
    } catch {}

    return status === 403 || status === 400;
  }

  function isAiStudioPermissionDenied(status, body) {
    if (isAiStudioRegionDenied(status, body)) return true;
    if (status !== 403 || typeof body !== 'string') return false;
    try {
      const parsed = JSON.parse(body);
      if (Array.isArray(parsed) && parsed[0] === 7) return true;
      if (parsed && typeof parsed === 'object' && (parsed.code === 7 || parsed?.error?.code === 403)) {
        return true;
      }
    } catch {}
    return /permission denied/i.test(body);
  }

  function patchAiStudioResponse(rawUrl, status, body, baseHref = `${AISTUDIO_ORIGIN}/`) {
    if (isAiStudioLoggingContextUrl(rawUrl, baseHref)) {
      if (isAiStudioRegionDenied(status, body)) {
        return {
          action: 'patch',
          status: 200,
          statusText: 'OK',
          body: AISTUDIO_LOGGING_CONTEXT_BODY,
          before: 'region-not-supported',
        };
      }
      if (status >= 200 && status < 300) {
        return { action: 'already-enabled', status, body };
      }
      return { action: 'passthrough', status, body };
    }

    if (isAiStudioMakerSuiteRpcUrl(rawUrl, baseHref) && isAiStudioPermissionDenied(status, body)) {
      let method = 'MakerSuiteService';
      try {
        const target = new URL(rawUrl, baseHref);
        method = target.pathname.split('/').pop() || method;
      } catch {}
      return { action: 'server-blocked', method, status, body };
    }

    return { action: 'passthrough', status, body };
  }

  // Node / unit-test entry point.
  if (typeof module === 'object' && module.exports && typeof XMLHttpRequest === 'undefined') {
    module.exports = {
      patch: patchConfigResponse,
      findFlagIndex,
      selectLengthUnit,
      detectSite,
      patchFlowMusicNextData,
      patchFlowMusicApiResponse,
      patchAiStudioResponse,
      isAiStudioRegionDenied,
      isAiStudioPermissionDenied,
      isAiStudioLoggingContextUrl,
      isAiStudioMakerSuiteRpcUrl,
      FLOWMUSIC_BLOCKED_COUNTRIES,
      AISTUDIO_LOGGING_CONTEXT_BODY,
      STATE,
    };
    return;
  }

  const site = detectSite(location.origin);
  if (!site || window.__dagamiUnlockDiagnostic) return;

  const diagnostic = {
    site,
    state: STATE.armed,
    applied: 0,
    patched: 0,
    requestsSeen: 0,
    heldPartial: false,
    serverBlocked: false,
    before: undefined,
    detail: undefined,
  };

  window.__dagamiUnlockDiagnostic = diagnostic;

  function setStatus(state, extra = {}) {
    const changed = diagnostic.state !== state;
    Object.assign(diagnostic, { state, detail: undefined }, extra);
    if (changed) console.info('[Dagami unlock]', site, state);
    try {
      window.dispatchEvent(new CustomEvent(STATE_EVENT, { detail: JSON.stringify(diagnostic) }));
    } catch {}
  }

  window.addEventListener(REQUEST_EVENT, () => {
    try {
      window.dispatchEvent(new CustomEvent(STATE_EVENT, { detail: JSON.stringify(diagnostic) }));
    } catch {}
  });

  /* ========================================================= Flow Runtime Hook */
  function installFlowHooks() {
    function matchFlowRpc(rawUrl) {
      try {
        const target = new URL(rawUrl, location.href);
        if (target.origin !== location.origin || !target.pathname.endsWith(FLOW_CONFIG_PATH)) return null;
        const ids = (target.searchParams.get('rpcids') || '').split(',');
        const kind = {
          config: ids.includes(FLOW_CONFIG_RPC_ID),
          tool: ids.includes(FLOW_TOOL_AVAILABILITY_RPC_ID),
        };
        return kind.config || kind.tool ? kind : null;
      } catch {
        return null;
      }
    }

    function applyPatch(body, kind) {
      try {
        const result = patchConfigResponse(body);
        if (result.patched === 0) {
          if (kind.config) setStatus(STATE.noConfigEntry);
          else if (kind.tool && result.toolSeen && diagnostic.applied === 0) {
            setStatus(STATE.alreadyEnabled);
          }
          return body;
        }
        diagnostic.applied += result.patched;
        diagnostic.patched = result.patched;
        const already = result.configPatched > 0 && result.before === true && result.toolPatched === 0;
        setStatus(already ? STATE.alreadyEnabled : STATE.applied, {
          before: result.before !== undefined ? result.before : result.toolBefore,
        });
        return result.body;
      } catch (error) {
        setStatus(error.code === STATE.frameMismatch ? STATE.frameMismatch : STATE.schemaMismatch, {
          detail: String(error.message).slice(0, 200),
        });
        return body;
      }
    }

    const requestKinds = new WeakMap();
    const patchedBodies = new WeakMap();

    const xhrPrototype = XMLHttpRequest.prototype;
    const nativeOpen = xhrPrototype.open;

    xhrPrototype.open = function (method, url, ...rest) {
      const kind = matchFlowRpc(url);
      if (kind) diagnostic.requestsSeen++;
      requestKinds.set(this, kind);
      patchedBodies.delete(this);
      return Reflect.apply(nativeOpen, this, [method, url, ...rest]);
    };

    for (const property of ['responseText', 'response']) {
      const descriptor = Object.getOwnPropertyDescriptor(xhrPrototype, property);
      if (!descriptor?.get || !descriptor.configurable) continue;

      Object.defineProperty(xhrPrototype, property, {
        ...descriptor,
        get() {
          const value = Reflect.apply(descriptor.get, this, []);
          const kind = requestKinds.get(this);
          if (!kind || typeof value !== 'string') return value;

          if (this.readyState === READY_STATE_LOADING) {
            diagnostic.heldPartial = true;
            return '';
          }
          if (this.readyState !== READY_STATE_DONE) return value;

          if (!patchedBodies.has(this)) patchedBodies.set(this, applyPatch(value, kind));
          return patchedBodies.get(this);
        },
      });
    }

    const nativeFetch = window.fetch;
    if (typeof nativeFetch === 'function' && typeof Response === 'function') {
      window.fetch = async function (input, init) {
        const url = typeof input === 'string' ? input : input && input.url;
        const kind = matchFlowRpc(url);
        if (!kind) return Reflect.apply(nativeFetch, window, [input, init]);

        diagnostic.requestsSeen++;
        const response = await Reflect.apply(nativeFetch, window, [input, init]);
        try {
          const body = await response.clone().text();
          const patched = applyPatch(body, kind);
          if (patched === body) return response;

          const headers = new Headers(response.headers);
          headers.delete('content-length');
          headers.delete('content-encoding');
          return new Response(patched, {
            status: response.status,
            statusText: response.statusText,
            headers,
          });
        } catch {
          return response;
        }
      };
    }
  }

  /* =================================================== Flow Music Runtime Hook */
  function installFlowMusicHooks() {
    const processedScripts = new WeakSet();

    function recordFlowMusicResult(result) {
      if (result.patched > 0) {
        diagnostic.applied += result.patched;
        diagnostic.patched = result.patched;
        setStatus(STATE.applied, { before: result.before });
      } else if (result.alreadySupported && diagnostic.applied === 0) {
        setStatus(STATE.alreadyEnabled, { before: result.before });
      }
    }

    function tryPatchNextDataScript(node) {
      if (!node || node.id !== '__NEXT_DATA__' || processedScripts.has(node)) return false;
      const raw = node.textContent;
      if (!raw || !raw.trim()) return false;

      let parsed;
      try {
        parsed = JSON.parse(raw);
      } catch {
        return false;
      }

      processedScripts.add(node);
      diagnostic.requestsSeen++;
      const result = patchFlowMusicNextData(parsed);
      if (result.patched > 0) {
        node.textContent = JSON.stringify(result.data);
      }
      recordFlowMusicResult(result);
      return true;
    }

    try {
      let nextDataStore;
      if (Object.prototype.hasOwnProperty.call(window, '__NEXT_DATA__')) {
        const current = window.__NEXT_DATA__;
        if (current && typeof current === 'object') {
          diagnostic.requestsSeen++;
          recordFlowMusicResult(patchFlowMusicNextData(current));
        }
      } else {
        Object.defineProperty(window, '__NEXT_DATA__', {
          configurable: true,
          enumerable: true,
          get() {
            return nextDataStore;
          },
          set(value) {
            if (value && typeof value === 'object') {
              diagnostic.requestsSeen++;
              recordFlowMusicResult(patchFlowMusicNextData(value));
            }
            nextDataStore = value;
          },
        });
      }
    } catch {}

    try {
      const docProto = typeof Document === 'function' ? Document.prototype : Object.getPrototypeOf(document);
      const nativeGetElementById = docProto?.getElementById;
      if (typeof nativeGetElementById === 'function') {
        docProto.getElementById = function (id) {
          const el = Reflect.apply(nativeGetElementById, this, [id]);
          if (id === '__NEXT_DATA__' && el) tryPatchNextDataScript(el);
          return el;
        };
      }
    } catch {}

    if (typeof MutationObserver === 'function' && typeof document !== 'undefined') {
      const scan = () => tryPatchNextDataScript(document.getElementById('__NEXT_DATA__'));
      scan();

      const observer = new MutationObserver(() => {
        if (scan() && document.readyState !== 'loading') {
          observer.disconnect();
        }
      });

      observer.observe(document, {
        childList: true,
        subtree: true,
      });

      document.addEventListener(
        'DOMContentLoaded',
        () => {
          scan();
          observer.disconnect();
        },
        { once: true },
      );
    }

    function classifyFlowMusicUrl(rawUrl) {
      try {
        const target = new URL(rawUrl, location.href);
        if (target.origin !== location.origin) return null;
        if (target.pathname.startsWith('/__api/')) return { kind: 'api', pathname: target.pathname };
        if (target.pathname.startsWith('/_next/data/') && target.pathname.endsWith('.json')) {
          return { kind: 'next-data', pathname: target.pathname };
        }
        return null;
      } catch {
        return null;
      }
    }

    const nativeFetch = window.fetch;
    if (typeof nativeFetch === 'function' && typeof Response === 'function') {
      window.fetch = async function (input, init) {
        const rawUrl = typeof input === 'string' ? input : input && input.url;
        const info = classifyFlowMusicUrl(rawUrl);
        if (!info) return Reflect.apply(nativeFetch, window, [input, init]);

        let nextInput = input;
        let nextInit = init;

        if (info.kind === 'api') {
          try {
            const headers = new Headers(
              init?.headers || (input instanceof Request ? input.headers : undefined),
            );
            if (!headers.has('x-country-override')) {
              headers.set('x-country-override', FLOWMUSIC_OVERRIDE_COUNTRY);
            }
            if (input instanceof Request && !init) {
              nextInput = new Request(input, { headers });
            } else {
              nextInit = { ...(init || {}), headers };
            }
          } catch {}
        }

        const response = await Reflect.apply(nativeFetch, window, [nextInput, nextInit]);
        const contentType = (response.headers.get('content-type') || '').toLowerCase();
        if (contentType && !contentType.includes('json')) return response;

        try {
          const body = await response.clone().text();
          const result = patchFlowMusicApiResponse(info.pathname, body);
          if (result.patched > 0) {
            diagnostic.requestsSeen++;
            recordFlowMusicResult(result);
            const headers = new Headers(response.headers);
            headers.delete('content-length');
            headers.delete('content-encoding');
            return new Response(result.body, {
              status: response.status,
              statusText: response.statusText,
              headers,
            });
          }
          if (info.kind === 'next-data' && result.alreadySupported) {
            diagnostic.requestsSeen++;
            recordFlowMusicResult(result);
          }
          return response;
        } catch {
          return response;
        }
      };
    }

    const xhrInfo = new WeakMap();
    const xhrHasOverrideHeader = new WeakMap();
    const xhrPatchedBodies = new WeakMap();

    const xhrPrototype = XMLHttpRequest.prototype;
    const nativeOpen = xhrPrototype.open;
    const nativeSetRequestHeader = xhrPrototype.setRequestHeader;
    const nativeSend = xhrPrototype.send;

    xhrPrototype.open = function (method, url, ...rest) {
      xhrInfo.set(this, classifyFlowMusicUrl(url));
      xhrHasOverrideHeader.delete(this);
      xhrPatchedBodies.delete(this);
      return Reflect.apply(nativeOpen, this, [method, url, ...rest]);
    };

    xhrPrototype.setRequestHeader = function (name, value) {
      if (typeof name === 'string' && name.toLowerCase() === 'x-country-override') {
        xhrHasOverrideHeader.set(this, true);
      }
      return Reflect.apply(nativeSetRequestHeader, this, [name, value]);
    };

    xhrPrototype.send = function (body) {
      const info = xhrInfo.get(this);
      if (info?.kind === 'api' && !xhrHasOverrideHeader.get(this)) {
        try {
          Reflect.apply(nativeSetRequestHeader, this, [
            'x-country-override',
            FLOWMUSIC_OVERRIDE_COUNTRY,
          ]);
        } catch {}
      }
      return Reflect.apply(nativeSend, this, [body]);
    };

    for (const property of ['responseText', 'response']) {
      const descriptor = Object.getOwnPropertyDescriptor(xhrPrototype, property);
      if (!descriptor?.get || !descriptor.configurable) continue;

      Object.defineProperty(xhrPrototype, property, {
        ...descriptor,
        get() {
          const value = Reflect.apply(descriptor.get, this, []);
          const info = xhrInfo.get(this);
          if (!info || typeof value !== 'string' || this.readyState !== READY_STATE_DONE) {
            return value;
          }
          if (!xhrPatchedBodies.has(this)) {
            const result = patchFlowMusicApiResponse(info.pathname, value);
            if (result.patched > 0 || (info.kind === 'next-data' && result.alreadySupported)) {
              diagnostic.requestsSeen++;
              recordFlowMusicResult(result);
            }
            xhrPatchedBodies.set(this, result.body);
          }
          return xhrPatchedBodies.get(this);
        },
      });
    }
  }

  /* ==================================================== AI Studio Runtime Hook */
  function installAiStudioHooks() {
    const xhrMeta = new WeakMap();
    const xhrOverrides = new WeakMap();

    const xhrPrototype = XMLHttpRequest.prototype;
    const nativeOpen = xhrPrototype.open;
    const nativeGetResponseHeader = xhrPrototype.getResponseHeader;
    const nativeGetAllResponseHeaders = xhrPrototype.getAllResponseHeaders;

    const statusDesc = Object.getOwnPropertyDescriptor(xhrPrototype, 'status');
    const statusTextDesc = Object.getOwnPropertyDescriptor(xhrPrototype, 'statusText');
    const responseTextDesc = Object.getOwnPropertyDescriptor(xhrPrototype, 'responseText');
    const responseDesc = Object.getOwnPropertyDescriptor(xhrPrototype, 'response');

    function handleAiStudioResult(result) {
      if (result.action === 'patch') {
        diagnostic.applied++;
        diagnostic.patched++;
        if (!diagnostic.serverBlocked) {
          setStatus(STATE.applied, { before: result.before });
        }
        return true;
      }
      if (result.action === 'already-enabled') {
        if (diagnostic.applied === 0 && !diagnostic.serverBlocked) {
          setStatus(STATE.alreadyEnabled);
        }
        return false;
      }
      if (result.action === 'server-blocked') {
        diagnostic.serverBlocked = true;
        setStatus(STATE.serverGeoBlocked, { detail: result.method });
        return false;
      }
      return false;
    }

    function readRawXhrBody(xhr, rawStatus) {
      const type = xhr.responseType;
      if (type === '' || type === 'text') {
        return responseTextDesc?.get ? Reflect.apply(responseTextDesc.get, xhr, []) : '';
      }
      if (type === 'arraybuffer' && rawStatus >= 400 && responseDesc?.get) {
        const buffer = Reflect.apply(responseDesc.get, xhr, []);
        if (buffer instanceof ArrayBuffer && buffer.byteLength <= 16384) {
          try {
            return new TextDecoder().decode(buffer);
          } catch {}
        }
      }
      return '';
    }

    function resolveXhrOverride(xhr) {
      const meta = xhrMeta.get(xhr);
      if (!meta || xhr.readyState !== READY_STATE_DONE) return null;
      if (xhrOverrides.has(xhr)) return xhrOverrides.get(xhr);

      const rawStatus = statusDesc?.get ? Reflect.apply(statusDesc.get, xhr, []) : 0;
      const rawBody = readRawXhrBody(xhr, rawStatus);
      const result = patchAiStudioResponse(meta.url, rawStatus, rawBody, location.href);
      const shouldOverride = handleAiStudioResult(result);

      const override = shouldOverride
        ? {
            status: result.status,
            statusText: result.statusText,
            body: result.body,
            isArrayBuffer: xhr.responseType === 'arraybuffer',
          }
        : null;

      xhrOverrides.set(xhr, override);
      return override;
    }

    xhrPrototype.open = function (method, url, ...rest) {
      const isLoggingContext = isAiStudioLoggingContextUrl(url, location.href);
      const isMakerSuiteRpc = isLoggingContext || isAiStudioMakerSuiteRpcUrl(url, location.href);
      if (isLoggingContext) diagnostic.requestsSeen++;
      xhrMeta.set(this, isMakerSuiteRpc ? { url: String(url), isLoggingContext } : null);
      xhrOverrides.delete(this);
      return Reflect.apply(nativeOpen, this, [method, url, ...rest]);
    };

    if (statusDesc?.get && statusDesc.configurable) {
      Object.defineProperty(xhrPrototype, 'status', {
        ...statusDesc,
        get() {
          const override = resolveXhrOverride(this);
          return override ? override.status : Reflect.apply(statusDesc.get, this, []);
        },
      });
    }

    if (statusTextDesc?.get && statusTextDesc.configurable) {
      Object.defineProperty(xhrPrototype, 'statusText', {
        ...statusTextDesc,
        get() {
          const override = resolveXhrOverride(this);
          return override ? override.statusText : Reflect.apply(statusTextDesc.get, this, []);
        },
      });
    }

    if (responseTextDesc?.get && responseTextDesc.configurable) {
      Object.defineProperty(xhrPrototype, 'responseText', {
        ...responseTextDesc,
        get() {
          const override = resolveXhrOverride(this);
          return override ? override.body : Reflect.apply(responseTextDesc.get, this, []);
        },
      });
    }

    if (responseDesc?.get && responseDesc.configurable) {
      Object.defineProperty(xhrPrototype, 'response', {
        ...responseDesc,
        get() {
          const override = resolveXhrOverride(this);
          if (!override) return Reflect.apply(responseDesc.get, this, []);
          return override.isArrayBuffer
            ? new TextEncoder().encode(override.body).buffer
            : override.body;
        },
      });
    }

    xhrPrototype.getResponseHeader = function (name) {
      const override = resolveXhrOverride(this);
      const original = Reflect.apply(nativeGetResponseHeader, this, [name]);
      if (!override || typeof name !== 'string') return original;

      const lower = name.toLowerCase();
      if (lower === 'grpc-status') return '0';
      if (lower === 'grpc-message') return null;
      if (lower === 'content-type' && (!original || !original.toLowerCase().includes('json'))) {
        return 'application/json+protobuf; charset=UTF-8';
      }
      return original;
    };

    xhrPrototype.getAllResponseHeaders = function () {
      const override = resolveXhrOverride(this);
      const original = Reflect.apply(nativeGetAllResponseHeaders, this, []);
      if (!override || typeof original !== 'string') return original;

      return original
        .replace(/^grpc-status\s*:.*$/gim, 'grpc-status: 0')
        .replace(/^grpc-message\s*:.*\r?\n?/gim, '');
    };

    const nativeFetch = window.fetch;
    if (typeof nativeFetch === 'function' && typeof Response === 'function') {
      window.fetch = async function (input, init) {
        const rawUrl = typeof input === 'string' ? input : input && input.url;
        const isLoggingContext = isAiStudioLoggingContextUrl(rawUrl, location.href);
        const isMakerSuiteRpc =
          isLoggingContext || isAiStudioMakerSuiteRpcUrl(rawUrl, location.href);
        if (!isMakerSuiteRpc) return Reflect.apply(nativeFetch, window, [input, init]);

        if (isLoggingContext) diagnostic.requestsSeen++;
        const response = await Reflect.apply(nativeFetch, window, [input, init]);

        if (!isLoggingContext && response.ok) return response;

        try {
          const body = await response.clone().text();
          const result = patchAiStudioResponse(rawUrl, response.status, body, location.href);
          const shouldOverride = handleAiStudioResult(result);
          if (!shouldOverride) return response;

          const headers = new Headers(response.headers);
          headers.delete('content-length');
          headers.delete('content-encoding');
          headers.delete('grpc-message');
          if (headers.has('grpc-status')) headers.set('grpc-status', '0');
          if (!headers.get('content-type')?.toLowerCase().includes('json')) {
            headers.set('content-type', 'application/json+protobuf; charset=UTF-8');
          }
          return new Response(result.body, {
            status: result.status,
            statusText: result.statusText,
            headers,
          });
        } catch {
          return response;
        }
      };
    }
  }

  if (site === 'flow') {
    installFlowHooks();
    const gate = location.pathname.match(/^(.*)\/(?:unsupported-country|unavailable|age-restricted)\/?$/);
    if (gate) {
      try {
        const key = 'dagami-unlock-gate-redirect';
        const last = Number(sessionStorage.getItem(key) || 0);
        if (Date.now() - last > 5000) {
          sessionStorage.setItem(key, String(Date.now()));
          location.replace((gate[1] || '') + '/');
        }
      } catch {}
    }
  } else if (site === 'flowmusic') installFlowMusicHooks();
  else if (site === 'aistudio') installAiStudioHooks();

  setStatus(STATE.armed);
})();
