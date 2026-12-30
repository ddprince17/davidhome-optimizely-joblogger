import test from 'node:test';
import assert from 'node:assert/strict';
import { endpointUrl, formatEntry, includeEntry } from '../src/format.js';

test('renders multiline logs, exception details, and scopes as plain text', () => {
  const text = formatEntry({ timestamp: '2026-10-06T12:00:00Z', level: 'Error', category: 'ImportJob', message: '<script>text</script>\nsecond line', exception: 'Exception: failed', scopes: ['batch 2', 'item 4'] });
  assert.equal(text, '2026-10-06T12:00:00Z [Error] ImportJob <script>text</script>\nsecond line\n  Scopes: batch 2 => item 4\nException: failed\n');
});

test('keeps the original job host offset and level at the start of each entry', () => {
  for (const level of ['Information', 'Warning', 'Error', 'Critical']) {
    const entry = { timestamp: '2026-12-31T04:15:00.1234567+05:30', level, category: 'ImportJob', message: 'Message' };
    assert.equal(formatEntry(entry), entry.timestamp + ' [' + level + '] ImportJob Message\n');
  }
});

test('minimum level filtering preserves critical errors', () => {
  assert.equal(includeEntry({ level: 'Critical' }, 'Error'), true);
  assert.equal(includeEntry({ level: 'Information' }, 'Warning'), false);
  assert.equal(includeEntry({ level: 'Trace' }, 'all'), true);
});

test('query parameters preserve provider names and opaque continuation tokens', () => {
  const result = new URL(endpointUrl('/cms/logs/list', 'primary & backup', null, 'token+/='));
  assert.equal(result.pathname, '/cms/logs/list');
  assert.equal(result.searchParams.get('storage'), 'primary & backup');
  assert.equal(result.searchParams.get('continuationToken'), 'token+/=');
});
