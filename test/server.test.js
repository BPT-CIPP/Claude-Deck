'use strict';

const test = require('node:test');
const assert = require('node:assert');
const path = require('path');
const { spawn, spawnSync } = require('child_process');
const { sandbox } = require('./helpers');

const box = sandbox();
const prefs = require('../src/prefs');

const SERVER = path.join(__dirname, '..', 'src', 'server.js');
// Keep the servers hermetic: the fake answers `--version` without touching the real Claude.
prefs.save({ claudePath: path.join(__dirname, 'fixtures', 'fake-claude.js') });
const env = { ...process.env, CLAUDE_CONFIG_DIR: box.claudeDir, CLAUDE_DECK_DATA: box.dataDir };

let first;
test.after(() => {
  if (first && first.exitCode === null) first.kill();
  box.cleanup();
});

test('a second server exits with code 3 when one is already running', async () => {
  first = spawn(process.execPath, [SERVER, '--port', '0'], { env, stdio: ['ignore', 'pipe', 'pipe'] });
  await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('first server did not start')), 15000);
    first.stdout.on('data', (d) => { if (String(d).includes('Claude Deck running at')) { clearTimeout(timer); resolve(); } });
    first.on('exit', (code) => reject(new Error(`first server exited early (${code})`)));
  });
  const second = spawnSync(process.execPath, [SERVER, '--port', '0'], { env, encoding: 'utf8', timeout: 20000 });
  assert.strictEqual(second.status, 3, second.stderr);
  assert.match(second.stdout, /already running/);
  assert.strictEqual(first.exitCode, null, 'the first server keeps running');
});

// Raw requests, so the path goes out exactly as written (fetch would normalize it).
function raw(port, urlPath, { method = 'GET', headers = {}, body } = {}) {
  const http = require('http');
  return new Promise((resolve) => {
    const req = http.request({ host: '127.0.0.1', port, path: urlPath, method, headers: { host: `127.0.0.1:${port}`, ...headers } }, (res) => {
      res.resume();
      res.on('end', () => resolve(res.statusCode));
    });
    req.on('error', (err) => resolve(`error: ${err.code}`));
    req.end(body);
  });
}

test('malformed, unauthorized and misaddressed requests get an error, and the server keeps running', async () => {
  const fs = require('fs');
  const { port } = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const auth = { 'x-deck-token': token };
  // Each of these once ended the server (an unhandled exception in the request handler).
  assert.strictEqual(await raw(port, '/%'), 400, 'a lone % in a page path');
  assert.strictEqual(await raw(port, '/%00'), 400, 'NUL in a page path');
  assert.strictEqual(await raw(port, `/api/events?t=${'%C3%A9'.repeat(48)}`), 401, 'a token of the right length in characters, not bytes');
  assert.strictEqual(await raw(port, '/api/chats/%/send', { method: 'POST', headers: auth }), 400, 'a lone % in an API path');
  // A body that parses but isn't an object: the handler would read fields off null otherwise.
  assert.strictEqual(await raw(port, '/api/prefs', { method: 'PUT', headers: auth, body: 'null' }), 400, 'a null body');
  assert.strictEqual(await raw(port, '/api/prefs', { method: 'PUT', headers: auth, body: '"text"' }), 400, 'a string body');
  assert.strictEqual(await raw(port, '/api/prefs', { method: 'PUT', headers: auth, body: '[1]' }), 400, 'a list body');
  assert.strictEqual(await raw(port, '/api/prefs', { method: 'PUT', headers: auth, body: '{' }), 400, 'not JSON');
  // And the usual refusals.
  assert.strictEqual(await raw(port, '/api/ping'), 401, 'no token');
  assert.strictEqual(await raw(port, '/api/ping', { headers: { 'x-deck-token': 'x'.repeat(token.length) } }), 401, 'wrong token');
  assert.strictEqual(await raw(port, '/api/ping', { headers: { ...auth, host: `evil.example:${port}` } }), 421, 'another host name');
  assert.strictEqual(await raw(port, '/..%2f..%2fpackage.json'), 403, 'outside the page folder');
  assert.strictEqual(await raw(port, '/api/ping', { headers: auth }), 200, 'still serving');
  assert.strictEqual(first.exitCode, null, 'still running');
});

test('a Claude Code path set to a .cmd shim does not stop the server from starting', async () => {
  const fs = require('fs');
  const os = require('os');
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'claude-deck-test-'));
  const data = path.join(dir, 'data');
  fs.mkdirSync(data);
  fs.writeFileSync(path.join(dir, 'claude.cmd'), '@echo 1.0.0\r\n');
  fs.writeFileSync(path.join(data, 'prefs.json'), JSON.stringify({ claudePath: path.join(dir, 'claude.cmd') }));
  const child = spawn(process.execPath, [SERVER, '--port', '0'], { env: { ...env, CLAUDE_DECK_DATA: data }, stdio: ['ignore', 'pipe', 'pipe'] });
  try {
    await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('server did not start')), 15000);
      child.stdout.on('data', (d) => { if (String(d).includes('Claude Deck running at')) { clearTimeout(timer); resolve(); } });
      child.on('exit', (code) => reject(new Error(`server exited (${code})`)));
    });
    // Checking the version happens just after start; give it time to fail if it's going to.
    await new Promise((r) => setTimeout(r, 1500));
    assert.strictEqual(child.exitCode, null, 'still running');
  } finally {
    if (child.exitCode === null) child.kill();
    await new Promise((r) => setTimeout(r, 300));
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('Claude Code updated while the server runs: its new version is noticed when the page loads, without a restart', async () => {
  const fs = require('fs');
  const os = require('os');
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'claude-deck-test-'));
  const data = path.join(dir, 'data');
  fs.mkdirSync(data);
  // A copy of the stand-in, so it can be "updated" by rewriting what --version prints.
  const fake = path.join(dir, 'fake-claude.js');
  const source = fs.readFileSync(path.join(__dirname, 'fixtures', 'fake-claude.js'), 'utf8');
  fs.writeFileSync(fake, source);
  fs.writeFileSync(path.join(data, 'prefs.json'), JSON.stringify({ claudePath: fake }));
  const child = spawn(process.execPath, [SERVER, '--port', '0'], { env: { ...env, CLAUDE_DECK_DATA: data }, stdio: ['ignore', 'pipe', 'pipe'] });
  try {
    await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('server did not start')), 15000);
      child.stdout.on('data', (d) => { if (String(d).includes('Claude Deck running at')) { clearTimeout(timer); resolve(); } });
      child.on('exit', (code) => reject(new Error(`server exited (${code})`)));
    });
    const { port } = JSON.parse(fs.readFileSync(path.join(data, 'runtime.json'), 'utf8'));
    const token = JSON.parse(fs.readFileSync(path.join(data, 'secret.json'), 'utf8')).token;
    const boot = () => fetch(`http://127.0.0.1:${port}/api/bootstrap`, { headers: { 'x-deck-token': token } }).then((r) => r.json());
    let claude = null;
    for (let i = 0; i < 40 && !(claude && claude.version); i++) {
      claude = (await boot()).claude;
      if (!claude.version) await new Promise((r) => setTimeout(r, 250));
    }
    assert.strictEqual(claude.version, '0.0.0 (fake Claude Code)');
    assert.strictEqual(claude.updateAvailable, false, 'no newer release looked up in tests');
    assert.strictEqual(claude.latest, null);
    fs.writeFileSync(fake, source.replace("'0.0.0 (fake Claude Code)'", "'9.9.9 (fake Claude Code)'"));
    assert.strictEqual((await boot()).claude.version, '9.9.9 (fake Claude Code)');
  } finally {
    if (child.exitCode === null) child.kill();
    await new Promise((r) => setTimeout(r, 300));
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('History files each conversation under its folder, and a move is remembered without touching the transcript', async () => {
  const fs = require('fs');
  const { line } = require('./helpers');
  const { port } = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const call = async (method, url, body) => {
    const r = await fetch(`http://127.0.0.1:${port}${url}`, { method, headers: { 'x-deck-token': token, ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined });
    return { status: r.status, body: await r.json() };
  };
  const SID = 'dddddddd-4444-4444-8444-444444444444';
  const dir = path.join(box.claudeDir, 'projects', 'C--work-filed');
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, `${SID}.jsonl`);
  fs.writeFileSync(file, line({ sessionId: SID, cwd: 'C:\\work\\filed', type: 'user', message: { role: 'user', content: 'File me' }, timestamp: '2026-10-01T10:00:00.000Z' }));
  const before = fs.readFileSync(file);
  let r = await call('GET', '/api/history?refresh=1');
  let m = r.body.sessions.find((s) => s.sessionId === SID);
  assert.deepStrictEqual([m.folder, m.movedFrom], ['C:\\work\\filed', null]);
  r = await call('PUT', `/api/history/${SID}/folder`, { folder: 'C:\\work\\elsewhere' });
  assert.strictEqual(r.status, 200);
  m = r.body.sessions.find((s) => s.sessionId === SID);
  assert.deepStrictEqual([m.folder, m.movedFrom, m.cwd], ['C:\\work\\elsewhere', 'C:\\work\\filed', 'C:\\work\\filed']);
  assert.deepStrictEqual(fs.readFileSync(file), before, "Claude Code's transcript is untouched");
  assert.strictEqual((await call('PUT', `/api/history/${SID}/folder`, { folder: 'not\\a\\full\\path' })).status, 400);
  assert.strictEqual((await call('PUT', '/api/history/eeeeeeee-5555-4555-8555-555555555555/folder', { folder: 'C:\\x' })).status, 404);
  r = await call('PUT', `/api/history/${SID}/folder`, { folder: null });
  m = r.body.sessions.find((s) => s.sessionId === SID);
  assert.deepStrictEqual([m.folder, m.movedFrom], ['C:\\work\\filed', null], 'put back');
  // A folder's name in History: returned with the list, and cleared with an empty name.
  assert.deepStrictEqual(r.body.folderNames, {});
  r = await call('PUT', '/api/history/folder-name', { folder: 'C:\\work\\filed', name: 'Filed work' });
  assert.strictEqual(r.status, 200);
  assert.deepStrictEqual(r.body.folderNames, { 'c:\\work\\filed': 'Filed work' });
  assert.deepStrictEqual((await call('GET', '/api/history')).body.folderNames, { 'c:\\work\\filed': 'Filed work' });
  assert.deepStrictEqual(fs.readFileSync(file), before, "naming the folder doesn't touch the transcript either");
  assert.strictEqual((await call('PUT', '/api/history/folder-name', { folder: 'relative', name: 'x' })).status, 400);
  r = await call('PUT', '/api/history/folder-name', { folder: 'C:\\work\\filed', name: '' });
  assert.deepStrictEqual(r.body.folderNames, {});
});

test('Update Claude Code tries again when npm was too slow, says so if it stays slow, and logs what Claude Code printed', async () => {
  const fs = require('fs');
  const { port } = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const update = () => fetch(`http://127.0.0.1:${port}/api/claude/update`, { method: 'POST', headers: { 'x-deck-token': token } }).then((r) => r.json());
  const slowRuns = (n) => fs.writeFileSync(path.join(box.claudeDir, 'fake-update.json'), JSON.stringify({ npmSlowRuns: n }));
  const logged = () => fs.readFileSync(path.join(box.dataDir, 'logs', 'claude-deck.log'), 'utf8');

  slowRuns(1); // slow once, then fine: the second try updates
  let res = await update();
  assert.deepStrictEqual([res.ok, res.npmLookup, res.reason], [true, false, null]);
  assert.match(logged(), /attempt 1: failed\n {4}Current version: 0\.0\.0[\s\S]*Check if you need to log in: npm whoami[\s\S]*attempt 2: finished/);

  slowRuns(5); // slow every time: three tries, then the reason
  res = await update();
  assert.deepStrictEqual([res.ok, res.npmLookup, res.locked], [false, true, false]);
  assert.strictEqual(res.reason, "Claude Code couldn't get the newest version number from npm in time");
  assert.match(logged(), /attempt 3: failed/);
  assert.doesNotMatch(logged(), /attempt 4/);
  assert.strictEqual(JSON.parse(fs.readFileSync(path.join(box.claudeDir, 'fake-update.json'), 'utf8')).npmSlowRuns, 2, 'ran three times');
  assert.doesNotMatch(logged(), new RegExp(token), "the install's token is never logged");
  assert.match(logged(), /Claude Deck \d+\.\d+\.\d+ starting/);
});

test('Update Claude Code runs once when asked twice at the same time, and says how far it is', async () => {
  const fs = require('fs');
  const http = require('http');
  const { port } = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const update = () => fetch(`http://127.0.0.1:${port}/api/claude/update`, { method: 'POST', headers: { 'x-deck-token': token } }).then((r) => r.json());
  const runs = () => (fs.readFileSync(path.join(box.dataDir, 'logs', 'claude-deck.log'), 'utf8').match(/claude update \(.*\), attempt \d/g) || []).length;
  // The page's event stream, for the progress events.
  let stream = '';
  const events = await new Promise((resolve, reject) => {
    const req = http.get(`http://127.0.0.1:${port}/api/events?t=${token}`, (res) => {
      res.setEncoding('utf8');
      res.on('data', (d) => { stream += d; });
      resolve(req);
    });
    req.on('error', reject);
  });
  try {
    fs.writeFileSync(path.join(box.claudeDir, 'fake-update.json'), JSON.stringify({ npmSlowRuns: 1 }));
    const before = runs();
    const [a, b] = await Promise.all([update(), update()]);
    assert.deepStrictEqual([a.ok, b.ok], [true, true]);
    assert.deepStrictEqual(b, a, 'the second request got the first one\'s answer');
    assert.strictEqual(runs() - before, 2, 'one update: a slow try, then the one that worked');
    for (let i = 0; i < 50 && !/"running":false/.test(stream); i++) await new Promise((r) => setTimeout(r, 100));
    const progress = stream.split('\n\n').filter((m) => m.startsWith('event: claude-update\n')).map((m) => JSON.parse(m.split('\ndata: ')[1]));
    assert.deepStrictEqual(progress, [{ running: true, attempt: 1, of: 3 }, { running: true, attempt: 2, of: 3 }, { running: false }]);
    assert.strictEqual((await update()).ok, true, 'and another can run afterwards');
  } finally {
    events.destroy();
  }
});

test('a chat forks into a new one (named, with a first message), and only the listed queries are run', async () => {
  const fs = require('fs');
  const { port } = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const call = async (method, url, body) => {
    const r = await fetch(`http://127.0.0.1:${port}${url}`, { method, headers: { 'x-deck-token': token, ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined });
    return { status: r.status, body: await r.json() };
  };
  const until = async (fn, what) => {
    for (let i = 0; i < 80; i++) { const v = await fn(); if (v) return v; await new Promise((r) => setTimeout(r, 100)); }
    throw new Error(`timed out waiting for ${what}`);
  };
  const folder = path.join(box.root, 'fork-here');
  fs.mkdirSync(folder, { recursive: true });
  const chat = (await call('POST', '/api/chats', { cwd: folder, name: 'Original' })).body;
  await until(async () => (await call('GET', `/api/chats/${chat.id}`)).body.status === 'idle', 'the chat to start');
  assert.match((await call('POST', `/api/chats/${chat.id}/fork`, {})).body.error, /Nothing to fork yet/);
  await call('POST', `/api/chats/${chat.id}/send`, { text: 'first' });
  await until(async () => (await call('GET', `/api/chats/${chat.id}`)).body.items.some((i) => i.kind === 'result'), 'the reply');
  const fork = await call('POST', `/api/chats/${chat.id}/fork`, { name: 'Branched', prompt: 'carry on' });
  assert.strictEqual(fork.status, 200);
  assert.strictEqual(fork.body.name, 'Branched');
  assert.notStrictEqual(fork.body.id, chat.id);
  assert.match(fork.body.command, /--resume \S+ --fork-session/);
  await until(async () => (await call('GET', `/api/chats/${fork.body.id}`)).body.items.some((i) => i.kind === 'user' && i.text === 'carry on'), "the fork's first message");
  assert.strictEqual((await call('GET', `/api/chats/${chat.id}/query/status`)).status, 200);
  assert.strictEqual((await call('GET', `/api/chats/${chat.id}/query/rewind_files`)).status, 404, 'not a listed query');
  for (const id of [chat.id, fork.body.id]) await call('POST', `/api/chats/${id}/end`, {});
});

test('a session renamed in Sessions is listed under that name in History, and several conversations move at once', async () => {
  const fs = require('fs');
  const { line } = require('./helpers');
  const { port } = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const call = async (method, url, body) => {
    const r = await fetch(`http://127.0.0.1:${port}${url}`, { method, headers: { 'x-deck-token': token, ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined });
    return { status: r.status, body: await r.json() };
  };
  const folder = path.join(box.root, 'rename-here');
  fs.mkdirSync(folder, { recursive: true });
  const chat = (await call('POST', '/api/chats', { cwd: folder })).body;
  // Its conversation's transcript, as Claude Code would have written it, with Claude Code's own title.
  const dir = path.join(box.claudeDir, 'projects', 'C--rename-here');
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, `${chat.sessionId}.jsonl`),
    line({ sessionId: chat.sessionId, cwd: folder, type: 'user', message: { role: 'user', content: 'Hello' }, timestamp: '2026-11-01T10:00:00.000Z' })
    + line({ sessionId: chat.sessionId, type: 'custom-title', customTitle: 'Title from Claude Code' }));
  const titleNow = async () => (await call('GET', '/api/history?refresh=1')).body.sessions.find((s) => s.sessionId === chat.sessionId).title;
  assert.strictEqual(await titleNow(), 'Title from Claude Code');
  assert.strictEqual((await call('PATCH', `/api/chats/${chat.id}`, { name: 'Renamed in Sessions' })).status, 200);
  assert.strictEqual(await titleNow(), 'Renamed in Sessions');
  // The name outlasts the session.
  await call('POST', `/api/chats/${chat.id}/end`, {});
  assert.strictEqual(await titleNow(), 'Renamed in Sessions');
  // Resumed from History, the session has the name History listed it under; a fork's says which it is.
  const resumed = (await call('POST', '/api/history/resume', { sessionId: chat.sessionId })).body;
  assert.strictEqual(resumed.name, 'Renamed in Sessions');
  const forked = (await call('POST', '/api/history/resume', { sessionId: chat.sessionId, fork: true })).body;
  assert.strictEqual(forked.name, 'Renamed in Sessions (fork)');
  assert.strictEqual((await call('POST', '/api/history/resume', { sessionId: chat.sessionId, fork: true, name: 'Asked for' })).body.name, 'Asked for');
  // Ended but still listed: the time it ended is noted, which clearing old ended sessions counts from.
  const listed = async () => (await call('GET', '/api/state')).body.sessions.find((s) => s.id === resumed.id);
  assert.strictEqual((await listed()).endedAt, null, 'running');
  const before = Date.now();
  await call('POST', `/api/chats/${resumed.id}/end`, { keep: true });
  let ended = null;
  for (let i = 0; i < 80 && !(ended && ended.endedAt); i++) { ended = await listed(); await new Promise((r) => setTimeout(r, 100)); }
  assert.ok(ended.endedAt >= before && ended.endedAt <= Date.now(), 'ended just now');
  // Ended a moment ago, so turning the clearing on (it is by default) or changing its days leaves it listed.
  assert.strictEqual((await call('PUT', '/api/prefs', { clearEndedDays: 1 })).body.clearEndedDays, 1);
  assert.ok(await listed(), 'still listed');
  assert.strictEqual((await call('PUT', '/api/prefs', { clearEndedDays: 0 })).status, 400);
  await call('PUT', '/api/prefs', { clearEndedDays: 14 });
  for (const c of (await call('GET', '/api/state')).body.sessions.filter((s) => s.kind === 'chat' && s.id !== chat.id)) await call('POST', `/api/chats/${c.id}/end`, {});

  // Reorganize's move: all or none.
  const SID = 'dddddddd-4444-4444-8444-444444444444';
  let r = await call('POST', '/api/history/move', { moves: [{ sessionId: SID, folder: 'C:\\sorted' }, { sessionId: chat.sessionId, folder: 'C:\\sorted' }] });
  assert.strictEqual(r.status, 200);
  assert.deepStrictEqual(r.body.sessions.filter((s) => s.folder === 'C:\\sorted').map((s) => s.sessionId).sort(), [SID, chat.sessionId].sort());
  r = await call('POST', '/api/history/move', { moves: [{ sessionId: SID, folder: null }, { sessionId: chat.sessionId, folder: 'relative' }] });
  assert.strictEqual(r.status, 400);
  assert.strictEqual((await call('GET', '/api/history')).body.sessions.find((s) => s.sessionId === SID).folder, 'C:\\sorted', 'nothing moved when one move was refused');
  r = await call('POST', '/api/history/move', { moves: [{ sessionId: SID, folder: null }, { sessionId: chat.sessionId, folder: null }] });
  assert.deepStrictEqual(r.body.sessions.find((s) => s.sessionId === SID).movedFrom, null);
});

test('restart hands over to a new server on the same port, exiting as "another copy is serving"', async () => {
  const fs = require('fs');
  const runtime = () => JSON.parse(fs.readFileSync(path.join(box.dataDir, 'runtime.json'), 'utf8'));
  const token = JSON.parse(fs.readFileSync(path.join(box.dataDir, 'secret.json'), 'utf8')).token;
  const { port, pid } = runtime();
  const call = (method, url) => fetch(`http://127.0.0.1:${port}${url}`, { method, headers: { 'x-deck-token': token } }).then((r) => r.json());
  const exited = new Promise((resolve) => first.on('exit', resolve));
  const res = await call('POST', '/api/restart');
  assert.strictEqual(res.pid, pid);
  // 3 keeps the sign-in task's supervisor watching instead of staying stopped (Start-ClaudeDeck.ps1).
  assert.strictEqual(await exited, 3);
  let next = null;
  for (let i = 0; i < 60 && !next; i++) {
    await new Promise((r) => setTimeout(r, 250));
    next = await call('GET', '/api/ping').catch(() => null);
  }
  assert.ok(next, 'the new server answers on the same port');
  assert.notStrictEqual(next.pid, pid);
  assert.strictEqual(runtime().pid, next.pid);
  await call('POST', '/api/shutdown');
  for (let i = 0; i < 40; i++) {
    try { process.kill(next.pid, 0); } catch { return; }
    await new Promise((r) => setTimeout(r, 250));
  }
  process.kill(next.pid);
  assert.fail('the new server did not stop when asked');
});
