'use strict';
// CHANGELOG.md helpers for the release process (docs/CONTRIBUTING.md#versioning-and-releases).
//
//   node tools/changelog.js check              fail unless the package.json version is valid semver
//                                              and CHANGELOG.md has a dated section for it
//   node tools/changelog.js notes [version]    print that version's section (default: package.json's)
//                                              followed by an "Install or update" section, used as
//                                              the GitHub release notes

const fs = require('fs');
const path = require('path');

const root = path.join(__dirname, '..');
const SEMVER = /^\d+\.\d+\.\d+$/;

// The body of "## [version] - date", up to the next "## " heading or the link references.
function section(text, version) {
  const lines = text.split(/\r?\n/);
  const start = lines.findIndex((l) => l.startsWith(`## [${version}]`));
  if (start === -1) return null;
  let end = lines.findIndex((l, i) => i > start && (l.startsWith('## ') || /^\[[^\]]+\]: /.test(l)));
  if (end === -1) end = lines.length;
  return { heading: lines[start], body: lines.slice(start + 1, end).join('\n').trim() };
}

// The one-line install command: downloads the script to a temp file, then runs it. The script
// downloads Claude Deck itself when no source sits beside it.
const INSTALL_ONE_LINER = "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; $s = Join-Path $env:TEMP 'Start-ClaudeDeckApp.ps1'; Invoke-WebRequest -UseBasicParsing 'https://raw.githubusercontent.com/BPT-CIPP/Claude-Deck/main/Start-ClaudeDeckApp.ps1' -OutFile $s; powershell -NoProfile -ExecutionPolicy Bypass -File $s";

// Ends every GitHub release's notes; CHANGELOG.md itself carries no copy.
const INSTALL_NOTES = [
  '## Install or update',
  '',
  '**With the installer.** Download the `.msi` file from this release\'s assets and open it. It is attached shortly after the release is published, and it installs over an older installed version.',
  '',
  '**From source, on a new PC.** In Windows PowerShell. It asks which folder to put Claude Deck in (a `Claude-Deck` folder in your user profile unless you choose another) and offers to install Git, the .NET 8 SDK, the WebView2 Runtime and Claude Code if they are missing:',
  '',
  '```powershell',
  INSTALL_ONE_LINER,
  '```',
  '',
  '**From source, on a PC that has Claude Deck.** Choose **Update and restart** in Claude Deck when it offers this version, or from your Claude-Deck folder run `git pull`, then `.\\Start-ClaudeDeckApp.ps1`.',
  '',
  'For a copy built from source, keep the Claude-Deck folder under a location your organization\'s Defender policy excludes from the rule that blocks programs Windows has not seen before. See the [README](https://github.com/BPT-CIPP/Claude-Deck#install).',
].join('\n');

// The release notes for a version: its CHANGELOG.md section, then the install instructions.
// Returns null when CHANGELOG.md has no section for it.
function notes(text, version) {
  const s = section(text, version);
  if (!s) return null;
  return `${s.body}\n\n${INSTALL_NOTES}\n`;
}

function main() {
  const [cmd, arg] = process.argv.slice(2);
  const { version } = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8'));
  const text = fs.readFileSync(path.join(root, 'CHANGELOG.md'), 'utf8');
  if (cmd === 'notes') {
    const out = notes(text, arg || version);
    if (!out) { console.error(`CHANGELOG.md has no section for ${arg || version}.`); process.exit(1); }
    process.stdout.write(out);
    return;
  }
  if (cmd !== 'check') { console.error('Usage: node tools/changelog.js check | notes [version]'); process.exit(2); }
  const problems = [];
  if (!SEMVER.test(version)) problems.push(`package.json version "${version}" isn't MAJOR.MINOR.PATCH.`);
  const s = section(text, version);
  if (!s) problems.push(`CHANGELOG.md has no "## [${version}] - YYYY-MM-DD" section. Add one describing this change.`);
  else {
    if (!/^## \[[^\]]+\] - \d{4}-\d{2}-\d{2}$/.test(s.heading)) problems.push(`CHANGELOG.md heading "${s.heading}" should read "## [${version}] - YYYY-MM-DD".`);
    if (!s.body) problems.push(`CHANGELOG.md section for ${version} is empty.`);
    if (!new RegExp(`^\\[${version.replace(/\./g, '\\.')}\\]: `, 'm').test(text)) problems.push(`CHANGELOG.md has no "[${version}]: <link>" reference at the bottom.`);
  }
  if (problems.length) { console.error(`Changelog check failed:\n  ${problems.join('\n  ')}`); process.exit(1); }
  console.log(`Changelog OK: ${version}.`);
}

if (require.main === module) main();
module.exports = { section, notes, INSTALL_ONE_LINER };
