'use strict';

const test = require('node:test');
const assert = require('node:assert');
const path = require('path');
const { spawnSync } = require('child_process');
const fs = require('fs');
const { blockReason } = require('../.claude/hooks/guard-git-push');
const { notes, INSTALL_ONE_LINER } = require('../tools/changelog');

const on = (branch) => () => branch;

test('the push guard blocks every way of pushing to main or force-pushing', () => {
  const blocked = [
    ['git push origin main', 'feature/x'],
    ['git push -u origin main', 'feature/x'],
    ['git push origin HEAD:main', 'feature/x'],
    ['git push origin feature/x:refs/heads/main', 'feature/x'],
    ['git push origin :main', 'feature/x'],
    ['git push', 'main'],
    ['git push origin', 'main'],
    ['git push origin HEAD', 'main'],
    ['git push --force', 'feature/x'],
    ['git push -f origin feature/x', 'feature/x'],
    ['git push -uf origin feature/x', 'feature/x'],
    ['git push --force-with-lease origin feature/x', 'feature/x'],
    ['git push origin feature/x --force', 'feature/x'],
    ['git push origin +feature/x', 'feature/x'],
    ['git push --all origin', 'feature/x'],
    ['git -C . push origin main', 'feature/x'],
    ['git -c core.x=y push origin main', 'feature/x'],
    ['npm run verify && git push origin main', 'feature/x'],
    ['cd repo; git push "origin" "main"', 'feature/x'],
    ['C:\\Program Files\\Git\\cmd\\git.exe push origin main', 'feature/x'],
  ];
  for (const [cmd, branch] of blocked) assert.ok(blockReason(cmd, on(branch)), `blocked: ${cmd} (on ${branch})`);
});

test('the push guard lets feature-branch pushes and other commands through', () => {
  const allowed = [
    ['git push -u origin feature/x', 'feature/x'],
    ['git push', 'feature/x'],
    ['git push origin HEAD', 'feature/x'],
    ['git push origin main:feature/x', 'feature/x'],
    ['git status && git log --oneline -3', 'main'],
    ['echo "git push origin main"', 'feature/x'],
    ['git pull --rebase origin main', 'main'],
  ];
  for (const [cmd, branch] of allowed) assert.strictEqual(blockReason(cmd, on(branch)), null, `allowed: ${cmd} (on ${branch})`);
});

test('the push guard runs as a hook: exit code 2 with the reason blocks the call', () => {
  const hook = path.join(__dirname, '..', '.claude', 'hooks', 'guard-git-push.js');
  const run = (command) => spawnSync(process.execPath, [hook], { input: JSON.stringify({ tool_name: 'Bash', tool_input: { command }, cwd: process.cwd() }), encoding: 'utf8' });
  const r = run('git push origin HEAD:main');
  assert.strictEqual(r.status, 2);
  assert.match(r.stderr, /pull requests/);
  assert.strictEqual(run('git log --oneline -1').status, 0);
});

const changelogText = [
  '# Changelog',
  '',
  '## [2.0.0] - 2026-01-02',
  '',
  '### Added',
  '- A thing.',
  '',
  '## [1.0.0] - 2026-01-01',
  '',
  '### Added',
  '- First.',
  '',
  '[2.0.0]: https://example.test/compare/v1.0.0...v2.0.0',
].join('\n');

test('release notes are the version section followed by the install instructions', () => {
  const out = notes(changelogText, '2.0.0');
  assert.ok(out.startsWith('### Added\n- A thing.\n'), 'the version section comes first');
  assert.ok(!out.includes('- First.'), 'only that version');
  assert.ok(!out.includes('[2.0.0]:'), 'the link references are left out');
  const i = out.indexOf('## Install or update');
  assert.ok(i > out.indexOf('- A thing.'), 'the install section comes after the changes');
  assert.ok(out.includes(INSTALL_ONE_LINER), 'it carries the one-line install command');
  assert.ok(out.includes('Update and restart'), 'it says how an existing copy updates');
  assert.ok(!out.includes('from any folder'), 'it names the default folder instead');
  assert.ok(out.includes('Claude-Deck` folder in your user profile'));
  assert.ok(out.endsWith('\n'));
  assert.strictEqual(notes(changelogText, '9.9.9'), null);
});

test('the install command sets TLS 1.2, downloads the script from main and runs it with the 5.1 flags', () => {
  assert.ok(INSTALL_ONE_LINER.startsWith('[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; '));
  assert.match(INSTALL_ONE_LINER, /raw\.githubusercontent\.com\/BPT-CIPP\/Claude-Deck\/main\/Start-ClaudeDeckApp\.ps1/);
  assert.match(INSTALL_ONE_LINER, /-OutFile \$s; powershell -NoProfile -ExecutionPolicy Bypass -File \$s$/);
});

test('the notes command prints the package version\'s notes with the install section; the changelog stays free of it', () => {
  const root = path.join(__dirname, '..');
  const { version } = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8'));
  const r = spawnSync(process.execPath, [path.join(root, 'tools', 'changelog.js'), 'notes'], { encoding: 'utf8' });
  assert.strictEqual(r.status, 0, r.stderr);
  assert.match(r.stdout, /## Install or update/);
  const changelog = fs.readFileSync(path.join(root, 'CHANGELOG.md'), 'utf8');
  assert.ok(!changelog.includes('## Install or update'));
  assert.ok(changelog.includes(`## [${version}]`));
});
