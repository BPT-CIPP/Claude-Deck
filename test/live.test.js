'use strict';

const test = require('node:test');
const assert = require('node:assert');
const fs = require('fs');
const path = require('path');
const { sandbox } = require('./helpers');

const box = sandbox();
const { Live } = require('../src/live');
const { Registry } = require('../src/registry');
const { HistoryIndex } = require('../src/history');
const prefs = require('../src/prefs');

test.after(() => box.cleanup());

const SID = 'cccccccc-dddd-4eee-8fff-000000000000';
// This test process stands in for Claude: its pid is guaranteed to be alive.
const claudePid = process.pid;

function writeRecord(patch) {
  fs.writeFileSync(path.join(box.claudeDir, 'sessions', `${claudePid}.json`), JSON.stringify({
    pid: claudePid, sessionId: SID, cwd: 'C:\\work', kind: 'interactive', status: 'busy', statusUpdatedAt: Date.now(), ...patch,
  }));
}

function writeTab(id, patch) {
  fs.writeFileSync(path.join(box.dataDir, 'tabs', `${id}.json`), JSON.stringify({ id, hostPid: process.pid, claudePid, state: 'running', sessionId: SID, ...patch }));
}

test('joins registry, tab host and Claude status; emits transitions', () => {
  const registry = new Registry();
  registry.add({ id: 'tab1', name: 'Demo', title: 'Demo', cwd: 'C:\\work', color: 'cyan', windowName: 'ClaudeDeck', launchedAt: Date.now(), expectedSessionId: SID });
  writeTab('tab1');
  writeRecord({ status: 'busy' });
  const live = new Live({ registry, history: new HistoryIndex() });
  const notes = [];
  live.on('notify', (n) => notes.push(n));

  live._compute();
  let s = live.state.sessions[0];
  assert.strictEqual(s.state, 'running');
  assert.strictEqual(s.status, 'busy');
  assert.strictEqual(s.sessionId, SID);
  assert.strictEqual(live.state.external.length, 0, 'claimed record is not listed as external');

  writeRecord({ status: 'waiting', waitingFor: 'permission prompt' });
  live._compute();
  s = live.state.sessions[0];
  assert.strictEqual(s.waitingFor, 'permission prompt');
  assert.deepStrictEqual(notes.map((n) => n.kind), ['waiting']);

  writeRecord({ status: 'busy' });
  live._compute();
  writeRecord({ status: 'idle' });
  live._compute();
  assert.deepStrictEqual(notes.map((n) => n.kind), ['waiting', 'finished']);

  writeTab('tab1', { state: 'exited', claudePid: null, exitCode: 0 });
  live._compute();
  assert.strictEqual(live.state.sessions[0].state, 'exited');
  assert.deepStrictEqual(notes.map((n) => n.kind), ['waiting', 'finished', 'exited']);
  assert.strictEqual(live.state.external.length, 1, 'once unclaimed, the running record shows as external');
});

test('drops closed tabs and marks tabs that never reported as failed', () => {
  const registry = new Registry();
  registry.add({ id: 'gone', title: 'x', cwd: 'C:\\', windowName: 'w', launchedAt: Date.now() });
  writeTab('gone', { hostPid: 999999999 });
  registry.add({ id: 'never', title: 'y', cwd: 'C:\\', windowName: 'w', launchedAt: Date.now() - 60 * 1000 });
  const live = new Live({ registry, history: new HistoryIndex() });
  live._compute();
  assert.ok(!registry.get('gone'), 'dead host removed from the registry');
  assert.ok(!fs.existsSync(path.join(box.dataDir, 'tabs', 'gone.json')), 'its tab files are cleaned up');
  const never = live.state.sessions.find((s) => s.id === 'never');
  assert.strictEqual(never.state, 'failed');
});

test("a Claude process of Claude Deck's own that isn't a session (the model probe) is not an outside session", () => {
  const registry = new Registry();
  for (const e of registry.all()) registry.remove(e.id);
  writeRecord({ status: 'idle' });
  const live = new Live({ registry, history: new HistoryIndex() });
  live.ignore(claudePid);
  live._compute();
  assert.strictEqual(live.state.external.length, 0, 'ignored while it runs');
  live.release(claudePid);
  live._compute();
  assert.strictEqual(live.state.external.length, 1, 'any other process with that pid later shows as usual');
  clearTimeout(live.pokeTimer);
});

test('external sessions can be hidden', () => {
  const registry = new Registry();
  for (const e of registry.all()) registry.remove(e.id);
  prefs.save({ showExternal: false });
  const live = new Live({ registry, history: new HistoryIndex() });
  live._compute();
  assert.strictEqual(live.state.external.length, 0);
  prefs.save({ showExternal: true });
});

test("an ended session's time is when its conversation was last active, as History has it, even after a restart", () => {
  const registry = new Registry();
  for (const e of registry.all()) registry.remove(e.id);
  const lastActive = Date.now() - 3 * 3600 * 1000;
  const metas = { [SID]: { sessionId: SID, updatedAt: lastActive, title: 'Old work' } };
  const history = { get: (sid) => metas[sid] || null, stamp: () => null, tokensFor: () => null };
  // As chats look straight after the server starts: ended, with the clock just started.
  const now = Date.now();
  const chats = { on: () => {}, list: () => [
    { id: 'ended', kind: 'chat', state: 'exited', status: null, sessionId: SID, statusSince: now },
    { id: 'never-started', kind: 'chat', state: 'exited', status: null, sessionId: null, statusSince: now },
    { id: 'running', kind: 'chat', state: 'running', status: 'idle', sessionId: SID, statusSince: now },
  ] };
  registry.add({ id: 'tab-ended', title: 't', cwd: 'C:\\work', windowName: 'w', launchedAt: now, expectedSessionId: SID });
  writeTab('tab-ended', { state: 'exited', claudePid: null, exitCode: 0, updatedAt: now });
  const live = new Live({ registry, history, chats });
  live._compute();
  const since = (id) => live.state.sessions.find((s) => s.id === id).statusSince;
  assert.strictEqual(since('ended'), lastActive);
  assert.strictEqual(since('tab-ended'), lastActive);
  // No transcript to go by: Claude Deck's own clock. Still running: how long in this status.
  assert.strictEqual(since('never-started'), now);
  assert.strictEqual(since('running'), now);
  registry.remove('tab-ended');
});

test('a terminal in the window gets its status from the record of the pid its host found, or by session id, and notifies', () => {
  const registry = new Registry();
  for (const e of registry.all()) registry.remove(e.id);
  const { EventEmitter } = require('events');
  const terminals = new EventEmitter();
  const learned = [];
  const term = { id: 'term1', kind: 'embedded', name: 'Here', color: 'cyan', cwd: 'C:\\work', state: 'running', exitCode: null, launchedAt: Date.now(), statusSince: Date.now(), sessionId: SID, claudePid: null, command: 'claude', cols: 120, rows: 30, note: null, launchError: null };
  terminals.list = () => [term];
  terminals.learn = (id, what) => learned.push([id, what]);
  writeRecord({ status: 'busy' });
  const live = new Live({ registry, history: new HistoryIndex(), terminals });
  const notes = [];
  live.on('notify', (n) => notes.push(n));
  // No pid from the host yet: the record is found by the conversation's id, and the pid learned.
  live._compute();
  let s = live.state.sessions.find((x) => x.id === 'term1');
  assert.deepStrictEqual([s.kind, s.state, s.status, s.claudePid], ['embedded', 'running', 'busy', claudePid]);
  assert.deepStrictEqual(learned, [['term1', { claudePid, sessionId: SID }]]);
  assert.strictEqual(live.state.external.length, 0, 'the claimed record is not an outside session');
  // With the pid known, the record is read by it; a change of status notifies, as for a tab.
  term.claudePid = claudePid;
  writeRecord({ status: 'waiting', waitingFor: 'permission prompt' });
  live._compute();
  s = live.state.sessions.find((x) => x.id === 'term1');
  assert.strictEqual(s.waitingFor, 'permission prompt');
  assert.deepStrictEqual(notes.map((n) => [n.kind, n.label]), [['waiting', 'Here']]);
  // Ended: no status, and the record (if any) is somebody else's.
  term.state = 'exited';
  term.exitCode = 0;
  live._compute();
  s = live.state.sessions.find((x) => x.id === 'term1');
  assert.deepStrictEqual([s.state, s.status], ['exited', null]);
  assert.deepStrictEqual(notes.map((n) => n.kind), ['waiting', 'exited']);
  clearTimeout(live.pokeTimer);
});

test('ended sessions leave the list once ended for the days in Preferences; newer, running and just-resumed ones stay', () => {
  const { ChatManager } = require('../src/chat');
  const registry = new Registry();
  for (const e of registry.all()) registry.remove(e.id);
  const DAY = 24 * 3600 * 1000;
  const now = Date.now();
  const metas = { [SID]: { sessionId: SID, updatedAt: now - 7 * DAY } };
  const history = { get: (sid) => metas[sid] || null, stamp: () => null, tokensFor: () => null };
  // Chats as saved: the time each ended comes back with them after a restart.
  const file = path.join(box.dataDir, 'chats-clear.json');
  fs.writeFileSync(file, JSON.stringify([
    { id: 'old', cwd: 'C:\\work', createdAt: now - 40 * DAY, endedAt: now - 15 * DAY, sessionId: SID },
    { id: 'recent', cwd: 'C:\\work', createdAt: now - 40 * DAY, endedAt: now - 13 * DAY },
    // Saved by a Claude Deck that didn't note when they ended: counted from the conversation's
    // last activity (a week ago), or with no conversation from when the chat started.
    { id: 'unnoted-active', cwd: 'C:\\work', createdAt: now - 40 * DAY, sessionId: SID },
    { id: 'unnoted-empty', cwd: 'C:\\work', createdAt: now - 40 * DAY },
  ]));
  const chats = new ChatManager({ history, file });
  const terms = [
    { id: 'term-old', kind: 'embedded', cwd: 'C:\\work', state: 'exited', endedAt: now - 20 * DAY, launchedAt: now - 30 * DAY, sessionId: null },
    { id: 'term-resumed', kind: 'embedded', cwd: 'C:\\work', state: 'exited', endedAt: now - 20 * DAY, launchedAt: now - 30 * DAY, sessionId: null },
    { id: 'term-running', kind: 'embedded', cwd: 'C:\\work', state: 'running', endedAt: null, launchedAt: now - 30 * DAY, sessionId: null },
  ];
  const removed = [];
  const terminals = { on: () => {}, list: () => terms, learn: () => {}, end: (id, o) => removed.push(['terminal', id, o]) };
  registry.add({ id: 'tab-old', title: 't', cwd: 'C:\\work', windowName: 'w', launchedAt: now - 30 * DAY });
  writeTab('tab-old', { state: 'exited', claudePid: null, sessionId: null, updatedAt: now - 15 * DAY });
  registry.add({ id: 'tab-new', title: 't', cwd: 'C:\\work', windowName: 'w', launchedAt: now - 30 * DAY });
  writeTab('tab-new', { state: 'exited', claudePid: null, sessionId: null, updatedAt: now - DAY });
  registry.add({ id: 'tab-failed', title: 't', cwd: 'C:\\work', windowName: 'w', launchedAt: now - 30 * DAY, launchError: 'wt.exe not found' });
  const launcher = { close: (id) => removed.push(['close', id]), dismiss: (id) => removed.push(['dismiss', id]) };
  const live = new Live({ registry, history, chats, terminals });
  const sweep = () => { const n = live.clearEnded(launcher, now); clearTimeout(live.pokeTimer); return n; };
  const left = () => chats.list().map((c) => c.id).sort();
  try {
    live._compute();
    const endedAt = (id) => live.state.sessions.find((s) => s.id === id).endedAt;
    assert.deepStrictEqual(['old', 'unnoted-active', 'unnoted-empty', 'term-running', 'tab-old', 'tab-failed'].map(endedAt),
      [now - 15 * DAY, now - 7 * DAY, now - 40 * DAY, null, now - 15 * DAY, now - 30 * DAY]);

    prefs.save({ clearEnded: false });
    assert.strictEqual(sweep(), 0, 'off: nothing goes');
    assert.strictEqual(left().length, 4);

    prefs.save({ clearEnded: true });
    terms[1].state = 'running'; // resumed since the list was worked out
    assert.strictEqual(sweep(), 5);
    assert.deepStrictEqual(left(), ['recent', 'unnoted-active']);
    assert.deepStrictEqual(removed, [['close', 'tab-old'], ['dismiss', 'tab-failed'], ['terminal', 'term-old', { remove: true }]]);

    // Fewer days: the ones ended longer ago than that go too.
    prefs.save({ clearEndedDays: 10 });
    live._compute();
    assert.strictEqual(sweep() >= 1, true);
    assert.deepStrictEqual(left(), ['unnoted-active']);
  } finally {
    prefs.save({ clearEnded: true, clearEndedDays: 14 });
    clearInterval(chats.sleepTimer);
    clearTimeout(chats.saveTimer);
    for (const id of ['tab-old', 'tab-new', 'tab-failed']) registry.remove(id);
  }
});

test('prefs reject unknown keys, wrong types and bad enum values', () => {
  assert.throws(() => prefs.save({ nope: 1 }), /Unknown preference/);
  assert.throws(() => prefs.save({ notifySound: 'yes' }), /wrong type/);
  assert.throws(() => prefs.save({ windowMode: 'tabs' }), /must be one of/);
  assert.throws(() => prefs.save({ runHereAs: 'tab' }), /must be one of/);
  assert.strictEqual(prefs.save({ runHereAs: 'terminal' }).runHereAs, 'terminal');
  prefs.save({ runHereAs: 'chat' });
  assert.strictEqual(prefs.save({ windowName: '  ' }).windowName, 'ClaudeDeck');
});
