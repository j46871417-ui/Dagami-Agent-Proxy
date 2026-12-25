"use strict";

globalThis.DagamiSites = Object.freeze({
  flow: {label: "Google Flow", origins: ["https://flow.google.com/*"]},
  flowmusic: {label: "Flow Music", origins: ["https://flowmusic.app/*", "https://www.flowmusic.app/*"]},
  aistudio: {label: "Google AI Studio", origins: ["https://aistudio.google.com/*"]}
});

globalThis.dagamiSiteForUrl = url => {
  try {
    const origin = new URL(url).origin + "/*";
    return Object.keys(DagamiSites).find(key => DagamiSites[key].origins.includes(origin)) || null;
  } catch { return null; }
};
