"use strict";

const proxyTab = document.querySelector("#proxy-tab");
const sitesTab = document.querySelector("#sites-tab");
const proxyPanel = document.querySelector("#proxy-panel");
const sitesPanel = document.querySelector("#sites-panel");
const siteStatus = document.querySelector("#site-status");
const reloadSite = document.querySelector("#site-reload");
const openSite = document.querySelector("#site-open");
const FLOW_ORIGIN = "https://flow.google.com/";
const FLOW_GATE_PATHS = ["/unsupported-country", "/unavailable", "/age-restricted"];
const siteControls = Object.fromEntries(Object.keys(DagamiSites).map(key => [key, document.querySelector(`#unlock-${key}`)]));
let activeSiteTab = null;
let activeSite = null;
let siteSettings = {};

async function siteRequest(action, site, enabled) {
  const result = await chrome.runtime.sendMessage({type: "dagami-unlock", action, site, enabled});
  if (!result?.ok) throw new Error(result?.reason || "Не удалось изменить настройку сайта.");
  return result.settings;
}

function renderSiteControls(busy = false) {
  for (const [key, control] of Object.entries(siteControls)) {
    control.checked = siteSettings[key] === true;
    control.disabled = busy;
  }
  reloadSite.disabled = busy || !activeSite || !activeSiteTab?.id;
}

async function refreshSites() {
  renderSiteControls(true);
  try {
    siteSettings = await siteRequest("get");
    [activeSiteTab] = await chrome.tabs.query({active: true, currentWindow: true});
    activeSite = dagamiSiteForUrl(activeSiteTab?.url);
    if (!activeSite) {
      siteStatus.textContent = "Откройте один из указанных сайтов для просмотра диагностики.";
      return;
    }
    const name = DagamiSites[activeSite].label;
    const path = new URL(activeSiteTab.url).pathname.replace(/\/$/, "");
    if (activeSite === "flow") {
      if (path.endsWith("/unsupported-country")) {
        siteStatus.textContent = "Google Flow сообщил, что сервис недоступен в вашей стране.";
        return;
      }
      if (path.endsWith("/unavailable")) {
        siteStatus.textContent = "Google Flow сообщил об отсутствии доступа. Сервис не указал точную причину.";
        return;
      }
    }
    if (activeSite === "aistudio" && path === "/docs/available-regions") {
      siteStatus.textContent = "Google AI Studio показывает страницу доступных регионов. Доступ к редактору и модели не подтверждён.";
      return;
    }
    if (!siteSettings[activeSite]) {
      siteStatus.textContent = `${name} · исправление выключено.`;
      return;
    }
    let diagnostic;
    try { diagnostic = await chrome.tabs.sendMessage(activeSiteTab.id, {type: "unlockStatus"}); }
    catch { /* The enabled scripts require a new navigation. */ }
    const states = {
      armed: "Исправление подключено, ожидается запрос.",
      applied: "Клиентская проверка скорректирована.",
      "already-enabled": "Сайт не сообщил о региональном ограничении.",
      "no-config-entry": "Региональная настройка не обнаружена.",
      "schema-mismatch": "Формат ответа изменился.",
      "frame-length-mismatch": "Формат ответа изменился.",
      "server-geo-blocked": "Сервер отклонил запрос по региону.",
    };
    siteStatus.textContent = `${name} · ${states[diagnostic?.state] || "Обновите страницу для применения."}`;
  } catch (error) {
    siteStatus.textContent = error?.message || String(error);
  } finally { renderSiteControls(); }
}

for (const [key, control] of Object.entries(siteControls)) {
  control.addEventListener("change", async () => {
    const enabled = control.checked;
    const origins = DagamiSites[key].origins;
    // Permission requests must be triggered directly by the user's click.
    const granted = enabled ? chrome.permissions.request({origins}) : Promise.resolve(true);
    renderSiteControls(true);
    try {
      if (!await granted) throw new Error("Доступ к сайту не предоставлен.");
      siteSettings = await siteRequest("set", key, enabled);
      if (!enabled) await chrome.permissions.remove({origins}).catch(() => {});
      await refreshSites();
      if (activeSite !== key) siteStatus.textContent = `${DagamiSites[key].label} · ${enabled ? "включено" : "выключено"}. Обновите открытую страницу.`;
    } catch (error) { siteStatus.textContent = error?.message || String(error); }
    finally { renderSiteControls(); }
  });
}

function switchPanel(sites) {
  proxyPanel.hidden = sites;
  sitesPanel.hidden = !sites;
  proxyTab.classList.toggle("selected", !sites);
  sitesTab.classList.toggle("selected", sites);
  proxyTab.setAttribute("aria-pressed", String(!sites));
  sitesTab.setAttribute("aria-pressed", String(sites));
  if (sites) refreshSites();
}
proxyTab.addEventListener("click", () => switchPanel(false));
sitesTab.addEventListener("click", () => switchPanel(true));
reloadSite.addEventListener("click", async () => {
  if (!activeSiteTab?.id) return;
  try {
    const current = await chrome.tabs.get(activeSiteTab.id);
    const url = new URL(current?.url || "");
    if (activeSite === "flow" && FLOW_GATE_PATHS.some(path => url.pathname.endsWith(path))) {
      url.pathname = url.pathname.replace(/\/(?:unsupported-country|unavailable|age-restricted)\/?$/, "/");
      await chrome.tabs.update(activeSiteTab.id, {url: url.href});
    } else {
      await chrome.tabs.reload(activeSiteTab.id);
    }
    window.close();
  } catch { siteStatus.textContent = "Не удалось обновить страницу."; }
});
openSite?.addEventListener("click", () => {
  chrome.tabs.create({url: FLOW_ORIGIN});
});
