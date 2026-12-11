'use strict';
// Stand-in for claude.exe that shows what reaches a session's console: one line per chunk of input,
// as hex and as text, after asking for bracketed paste (?2004h) as Claude Code does. Used to check
// what the terminal pane sends for a key (tools/smoke-app.ps1 -Claude test/fixtures/keys-claude.js
// -Keys "key:ctrl+v"). Ctrl+C twice ends it.
const out = (s) => process.stdout.write(s);
const show = (s) => s.replace(/[\x00-\x1f\x7f]/g, (c) => `<${c.charCodeAt(0).toString(16).padStart(2, '0')}>`);

out('keys-claude: input as it arrives\r\n');
out('\x1b[?2004h');
if (process.stdin.setRawMode) process.stdin.setRawMode(true);
process.stdin.resume();
let ctrlC = 0;
process.stdin.on('data', (chunk) => {
  const text = chunk.toString('utf8');
  out(`bytes ${[...chunk].map((b) => b.toString(16).padStart(2, '0')).join(' ')}  text ${show(text)}\r\n`);
  ctrlC = text === '\x03' ? ctrlC + 1 : 0;
  if (ctrlC >= 2) process.exit(0);
});
