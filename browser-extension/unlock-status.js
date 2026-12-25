/**
 * Dagami Proxy — isolated status bridge for the standalone geo-unlock hook.
 *
 * Receives CustomEvents published by `unlock-hook.js` (MAIN world) and replies
 * to `{ type: "unlockStatus" }` messages from the extension popup.
 */
(() => {
  'use strict';

  const STATE_EVENT = 'dagami-unlock:state';
  const REQUEST_EVENT = 'dagami-unlock:request';
  const STATES = new Set(["armed", "applied", "already-enabled", "no-config-entry", "schema-mismatch", "frame-length-mismatch", "server-geo-blocked"]);
  const REPLY_TIMEOUT_MS = 250;

  let cached = null;

  const remember = (diagnostic) => {
    cached = { diagnostic, at: Date.now() };
  };

  window.addEventListener(STATE_EVENT, (event) => {
    let diagnostic;
    try {
      diagnostic = JSON.parse(typeof event.detail === 'string' ? event.detail : 'null');
    } catch {
      return;
    }
    if (diagnostic && typeof diagnostic === 'object') remember(diagnostic);
  });

  function requestFresh() {
    return new Promise((resolve) => {
      let settled = false;
      const onState = (event) => {
        if (settled) return;
        settled = true;
        window.removeEventListener(STATE_EVENT, onState);
        try {
          resolve(JSON.parse(event.detail));
        } catch {
          resolve(null);
        }
      };
      window.addEventListener(STATE_EVENT, onState);
      window.dispatchEvent(new CustomEvent(REQUEST_EVENT));
      setTimeout(() => {
        if (settled) return;
        settled = true;
        window.removeEventListener(STATE_EVENT, onState);
        resolve(null);
      }, REPLY_TIMEOUT_MS);
    });
  }

  /** Falls back to the marker object the hook keeps on `window`. */
  function readMarker() {
    try {
      const marker = window.__dagamiUnlockDiagnostic;
      return marker && typeof marker === 'object' ? marker : null;
    } catch {
      return null;
    }
  }

  function describe(diagnostic) {
    return {
      site: ["flow", "flowmusic", "aistudio"].includes(diagnostic?.site) ? diagnostic.site : null,
      state: STATES.has(diagnostic?.state) ? diagnostic.state : 'not-loaded',
      applied: Number.isFinite(diagnostic?.applied) && diagnostic.applied > 0,
      serverBlocked: Boolean(diagnostic?.serverBlocked),
      stale: cached ? Date.now() - cached.at > 60000 : false,
    };
  }

  chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
    if (sender.id !== chrome.runtime.id || message?.type !== 'unlockStatus') return;

    (async () => {
      const diagnostic = cached?.diagnostic || (await requestFresh()) || readMarker();
      sendResponse(describe(diagnostic));
    })();

    return true;
  });
})();
