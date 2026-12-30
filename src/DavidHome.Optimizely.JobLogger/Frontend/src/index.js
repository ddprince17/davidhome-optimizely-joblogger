import * as monaco from 'monaco-editor/editor/editor.api.js';
import './style.css';
import { endpointUrl, formatEntry, includeEntry } from './format.js';

const bootstrapElement = document.getElementById('jl-bootstrap');
if (bootstrapElement) {
  initialize(JSON.parse(bootstrapElement.textContent)).catch(showError);
}

function showError(error) {
  const banner = document.getElementById('jl-error');
  banner.textContent = error?.message ?? String(error);
  banner.hidden = false;
}

function registerLogLanguage() {
  monaco.languages.register({ id: 'joblog' });
  monaco.languages.setMonarchTokensProvider('joblog', {
    defaultToken: '',
    errors: ['[Error]', '[Critical]'],
    warnings: ['[Warning]'],
    tokenizer: {
      root: [
        [/^(\d{4}-\d\d-\d\dT[\d:.+Z-]+ )(\[\w+\])/, ['timestamp', {
          cases: { '@errors': 'severity.error', '@warnings': 'severity.warning', '@default': 'severity' }
        }]],
        [/.+/, '']
      ]
    }
  });
  monaco.editor.defineTheme('joblog', {
    base: 'vs-dark', inherit: true,
    colors: { 'editor.background': '#152133', 'editor.foreground': '#e5edf6', 'editorLineNumber.foreground': '#92a5bf' },
    rules: [
      { token: 'timestamp', foreground: '9eafc6' },
      { token: 'severity', foreground: '82d2f4' },
      { token: 'severity.warning', foreground: 'ffcd70', fontStyle: 'bold' },
      { token: 'severity.error', foreground: 'ff9a99', fontStyle: 'bold' }
    ]
  });
}

async function initialize(config) {
  const elements = Object.fromEntries(['storage', 'refresh', 'empty', 'runs', 'more', 'title', 'details', 'status', 'level', 'follow', 'count', 'download', 'truncated', 'summary-panel', 'summary']
    .map(name => [name, document.getElementById(`jl-${name}`)]));
  const editorContainer = document.getElementById('jl-editor');
  document.getElementById('jl-editor-loading').remove();
  registerLogLanguage();
  const editor = monaco.editor.create(editorContainer, {
    value: '', language: 'joblog', readOnly: true, domReadOnly: true, links: false,
    automaticLayout: true, minimap: { enabled: false }, theme: 'joblog',
    fontSize: 13, lineHeight: 21, lineNumbers: 'on', scrollBeyondLastLine: false,
    padding: { top: 10, bottom: 10 }, renderLineHighlight: 'none',
    wordWrap: 'on', renderWhitespace: 'none', accessibilitySupport: 'auto',
    ariaLabel: 'Scheduled job execution logs'
  });
  const model = editor.getModel();
  for (const name of config.storages) {
    const option = new Option(name, name, false, name === config.storage);
    elements.storage.add(option);
  }
  let storage = elements.storage.value;
  let runId = config.runId;
  let activeRun = null;
  let source = null;
  let records = [];
  let count = 0;
  let cursor = 0;
  let nextPage = null;
  let listAbort = null;
  let updateTimer = null;
  let pendingOutput = '';
  let rebuild = false;
  const runs = new Map();

  function setStatus(text) {
    elements.status.textContent = text;
    elements.status.dataset.outcome = text;
  }

  function flush() {
    clearTimeout(updateTimer);
    updateTimer = null;
    if (rebuild) {
      model.setValue(records.filter(entry => includeEntry(entry, elements.level.value)).map(formatEntry).join(''));
      rebuild = false;
    } else if (pendingOutput) {
      const line = model.getLineCount();
      const column = model.getLineMaxColumn(line);
      model.applyEdits([{ range: new monaco.Range(line, column, line, column), text: pendingOutput }]);
    }
    pendingOutput = '';
    elements.count.textContent = `${count.toLocaleString()} ${count === 1 ? 'entry' : 'entries'}`;
    if (elements.follow.checked) {
      editor.revealLine(model.getLineCount());
    }
  }

  function scheduleFlush() {
    if (!updateTimer) {
      updateTimer = setTimeout(flush, 100);
    }
  }

  function updateRun(run) {
    activeRun = run;
    elements.title.textContent = run.displayName;
    elements.details.textContent = `${new Date(run.startedAt).toLocaleString()} · ${run.id}`;
    setStatus(run.outcome);
    if (run.summary) {
      elements.summary.textContent = run.summary;
      elements['summary-panel'].hidden = false;
      elements['summary-panel'].open = run.outcome !== 'Running';
    }
    const card = runs.get(run.id);
    if (card) {
      card.querySelector('.jl-run-state').textContent = run.outcome;
    }
  }

  function openExecution(id) {
    source?.close();
    runId = id;
    activeRun = null;
    cursor = 0;
    records = [];
    count = 0;
    pendingOutput = '';
    rebuild = true;
    elements.truncated.hidden = true;
    elements['summary-panel'].hidden = true;
    elements.title.textContent = 'Loading execution…';
    elements.details.textContent = id;
    setStatus('Connecting');
    document.getElementById('jl-error').hidden = true;
    elements.download.href = endpointUrl(config.endpoints.download, storage, id);
    elements.download.hidden = false;
    for (const [key, card] of runs) {
      card.classList.toggle('selected', key === id);
    }
    flush();
    const current = new EventSource(endpointUrl(config.endpoints.stream, storage, id));
    source = current;
    current.addEventListener('entry', event => {
      if (source !== current) {
        return;
      }
      const position = Number(event.lastEventId);
      if (!Number.isSafeInteger(position) || position <= cursor) {
        return;
      }
      cursor = position;
      const entry = JSON.parse(event.data);
      records.push(entry);
      count += 1;
      if (records.length > 10_000) {
        records.splice(0, records.length - 9_000);
        elements.truncated.hidden = false;
        rebuild = true;
      }
      if (includeEntry(entry, elements.level.value)) {
        pendingOutput += formatEntry(entry);
      }
      scheduleFlush();
    });
    current.addEventListener('running', event => {
      if (source === current) {
        updateRun(JSON.parse(event.data));
      }
    });
    current.addEventListener('complete', event => {
      if (source !== current) {
        return;
      }
      updateRun(JSON.parse(event.data));
      flush();
      current.close();
    });
    current.addEventListener('stream-error', event => {
      if (source !== current) {
        return;
      }
      current.close();
      setStatus('Unavailable');
      showError(JSON.parse(event.data));
    });
    current.onerror = () => {
      if (source !== current) {
        return;
      }
      setStatus(current.readyState === EventSource.CLOSED ? 'Unavailable' : 'Reconnecting');
    };
  }

  function addRun(run) {
    if (runs.has(run.id)) {
      return;
    }
    const card = document.createElement('button');
    card.type = 'button';
    card.className = 'jl-run';
    card.classList.toggle('selected', run.id === runId);
    const title = document.createElement('strong');
    title.textContent = run.displayName;
    const time = document.createElement('span');
    time.textContent = new Date(run.startedAt).toLocaleString();
    const status = document.createElement('span');
    status.className = 'jl-run-state';
    // A slow history page may arrive after the stream has already completed.
    status.textContent = activeRun?.id === run.id ? activeRun.outcome : run.outcome;
    card.append(title, time, status);
    card.addEventListener('click', () => openExecution(run.id));
    runs.set(run.id, card);
    elements.runs.append(card);
  }

  async function loadRuns(append = false) {
    listAbort?.abort();
    const abort = new AbortController();
    listAbort = abort;
    elements.more.disabled = true;
    try {
      const response = await fetch(endpointUrl(config.endpoints.list, storage, null, append ? nextPage : null), { signal: abort.signal });
      if (!response.ok) {
        throw new Error('Could not load executions. Check your permissions and the selected storage provider.');
      }
      const page = await response.json();
      if (listAbort !== abort) {
        return;
      }
      if (!append) {
        runs.clear();
        elements.runs.replaceChildren();
      }
      page.items.forEach(addRun);
      nextPage = page.continuationToken;
      elements.more.hidden = !nextPage;
      elements.empty.hidden = runs.size > 0;
      elements.empty.textContent = 'No executions recorded yet.';
    } catch (error) {
      if (error.name !== 'AbortError') {
        showError(error);
      }
    } finally {
      if (listAbort === abort) {
        elements.more.disabled = false;
      }
    }
  }

  elements.storage.addEventListener('change', () => {
    storage = elements.storage.value;
    loadRuns();
    if (runId) {
      openExecution(runId);
    }
  });
  elements.level.addEventListener('change', () => {
    rebuild = true;
    flush();
  });
  elements.follow.addEventListener('change', () => {
    if (elements.follow.checked) {
      editor.revealLine(model.getLineCount());
    }
  });
  elements.refresh.addEventListener('click', () => loadRuns());
  elements.more.addEventListener('click', () => loadRuns(true));
  window.addEventListener('pagehide', () => {
    source?.close();
    listAbort?.abort();
    clearTimeout(updateTimer);
    editor.dispose();
    model.dispose();
  }, { once: true });
  if (!storage) {
    elements.empty.textContent = 'No log storage provider is configured.';
    return;
  }
  // A direct link must not wait for the entire history page to be read from storage.
  if (runId) {
    openExecution(runId);
  }
  await loadRuns();
}
