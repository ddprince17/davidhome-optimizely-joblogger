// The CMS 12 and 13 scheduled job details screens render currentStatusMessage as text.
// Match only the viewer in this protected module, even with a custom CMS path prefix.
const viewerPath = new URL('../JobLogs/Index', document.currentScript.src).pathname;
const label = 'View live job logs';
const prefix = ' - ' + label + ': ';
const runAndStorage = /^\?id=[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}&storage=(?:[\w.~\-]|%[\da-f]{2})+$/i;

function linkStatus() {
  for (const span of document.querySelectorAll('span')) {
    if (span.childElementCount || !span.textContent.startsWith(prefix + viewerPath)) continue;
    const suffix = span.textContent.slice(prefix.length + viewerPath.length);
    if (!runAndStorage.test(suffix)) continue;

    const link = document.createElement('a');
    link.href = location.origin + viewerPath + suffix;
    link.textContent = label;
    link.target = '_blank';
    link.rel = 'noopener';
    span.replaceChildren(' - ', link);
  }
}

// Settings is a single-page app. Handle both direct navigation and the status arriving
// after Start. Disconnect when the user leaves the job details page.
const changes = new MutationObserver(linkStatus);
function watchJob() {
  changes.disconnect();
  if (/^#\/ScheduledJobs\/detailScheduledJob\//i.test(location.hash)) {
    changes.observe(document.body, { childList: true, characterData: true, subtree: true });
    linkStatus();
  }
}

window.addEventListener('hashchange', watchJob);
if (document.readyState === 'loading') {
  document.addEventListener('DOMContentLoaded', watchJob, { once: true });
} else {
  watchJob();
}
