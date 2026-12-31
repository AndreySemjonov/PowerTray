// The number of the process behind each page, and the name of its site. No addresses, no titles, nothing of what a page shows.
// PowerTray measures the processes itself. It forgets a site after a few minutes, so everything is told again every minute.
const receiver = "http://127.0.0.1:47621/sites/";
let waiting;

function siteOf(address) {
  try {
    const url = new URL(address);
    return url.protocol.startsWith("http") ? url.hostname.replace(/^www\./, "") : "";
  } catch {
    return "";
  }
}

async function tell() {
  waiting = undefined;
  const pages = new Map();
  for (const tab of await chrome.tabs.query({})) {
    const page = siteOf(tab.url ?? "");
    for (const frame of page && await chrome.webNavigation.getAllFrames({ tabId: tab.id }) || []) {
      const site = siteOf(frame.url);
      if (frame.processId > 0 && site) {
        pages.set(`${frame.processId} ${site} ${page}`, { process: frame.processId, site, page });
      }
    }
  }

  try {
    await fetch(receiver, { method: "POST", body: JSON.stringify([...pages.values()]) });
  } catch {
    // PowerTray is not running, or its switch is off.
  }
}

// A page loads in many small steps.
const tellSoon = () => waiting ??= setTimeout(tell, 1500);

chrome.webNavigation.onCompleted.addListener(tellSoon);
chrome.webNavigation.onHistoryStateUpdated.addListener(tellSoon);
chrome.runtime.onStartup.addListener(tellSoon);
chrome.runtime.onInstalled.addListener(tellSoon);
chrome.alarms.onAlarm.addListener(tell);
chrome.alarms.create("tell", { periodInMinutes: 1 });
