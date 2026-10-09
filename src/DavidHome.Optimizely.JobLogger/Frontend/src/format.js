const levels = { Trace: 0, Debug: 1, Information: 2, Warning: 3, Error: 4, Critical: 5 };

export function includeEntry(entry, minimumLevel) {
  return minimumLevel === 'all' || (levels[entry.level] ?? -1) >= (levels[minimumLevel] ?? 0);
}

export function formatEntry(entry) {
  let line = `${entry.timestamp} [${entry.level}] ${entry.category} ${entry.message}\n`;
  if (entry.scopes?.length) {
    line += `  Scopes: ${entry.scopes.join(' => ')}\n`;
  }
  if (entry.exception) {
    line += `${entry.exception}\n`;
  }
  return line;
}

export function endpointUrl(endpoint, storage, runId = null, continuationToken = null) {
  const url = new URL(endpoint, globalThis.location?.href ?? 'http://localhost');
  if (storage) {
    url.searchParams.set('storage', storage);
  }
  if (runId) {
    url.searchParams.set('id', runId);
  }
  if (continuationToken) {
    url.searchParams.set('continuationToken', continuationToken);
  }
  return url.toString();
}
