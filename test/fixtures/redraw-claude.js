'use strict';
// Stand-in for claude.exe that draws a screen the way Claude Code 2.1.x does: on the alternate
// screen, with a colored rule above and below the prompt and a footer whose left part has the
// permission mode's color, drawn once; it redraws everything when the console is resized. Then
// (FLOOD_FRAMES, default 900) it rewrites rows 4 to 20 over and over, so the console writes far more
// than the 512 KB Claude Deck keeps while the rules and the footer stay as they were drawn.
// Ctrl+C ends it. Used by test/TerminalTests.cs and for checking the terminal pane by eye
// (tools/smoke-app.ps1 -Claude test/fixtures/redraw-claude.js).
const out = (s) => process.stdout.write(s);
const MODE = '38;2;255;107;128'; // the color of bypass permissions
const GRAY = '38;2;153;153;153';

// The handle asks the console each time; columns and rows would stay as they were at the start.
function size() {
  const dims = [0, 0];
  process.stdout._handle.getWindowSize(dims);
  return { w: dims[0] || 120, h: dims[1] || 30 };
}

function draw() {
  const { w, h } = size();
  out('\x1b[?25l\x1b[2J');
  out(`\x1b[2;1H\x1b[1mClaude Code\x1b[22m \x1b[${GRAY}mredraw-claude\x1b[m`);
  out(`\x1b[${h - 4};1H\x1b[${GRAY}mCompacted while idle, before the prompt cache expired\x1b[m`);
  out(`\x1b[${h - 3};1H\x1b[${MODE}m${'─'.repeat(w)}\x1b[m`);
  out(`\x1b[${h - 2};1H❯ \x1b[7m \x1b[27m`);
  out(`\x1b[${h - 1};1H\x1b[${MODE}m${'─'.repeat(w)}\x1b[m`);
  out(`\x1b[${h};1H  \x1b[${MODE}m⏵⏵ bypass permissions on \x1b[${GRAY}m(shift+tab to cycle)\x1b[m`);
  const right = 'claude-sonnet-5-5 · Session 12%';
  out(`\x1b[${h};${w - right.length + 1}H\x1b[${GRAY}m${right}\x1b[m`);
}

out('\x1b[?1049h');
draw();
// The size is watched; Node on Windows does not report a console resize reliably.
let shown = `${size().w}x${size().h}`;
setInterval(() => {
  const now = `${size().w}x${size().h}`;
  if (now !== shown) {
    shown = now;
    draw();
  }
}, 25);

const frames = Number(process.env.FLOOD_FRAMES || 900);
let n = 0;
const timer = setInterval(() => {
  const { w, h } = size();
  let text = '';
  n++;
  for (let r = 4; r < Math.min(h - 5, 21); r++) {
    text += `\x1b[${r};1H\x1b[${GRAY}mrow ${r} #${n} ${((n * 7 + r) * 2654435761 >>> 0).toString(36).repeat(8).slice(0, Math.max(0, w - 20))}\x1b[K\x1b[m`;
  }
  out(text);
  if (n >= frames) {
    clearInterval(timer);
    let clear = '';
    for (let r = 4; r < Math.min(h - 5, 21); r++) clear += `\x1b[${r};1H\x1b[K`;
    out(`${clear}\x1b[4;1H\x1b[${GRAY}mflood done\x1b[m`);
  }
}, 5);

process.stdin.resume();
process.stdin.on('data', (d) => {
  if (d.includes(3)) process.exit(0);
});
