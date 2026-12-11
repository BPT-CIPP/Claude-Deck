'use strict';
// The terminal pane's page: Claude Code's own interface, drawn by xterm.js from the screen Claude
// Deck relays (TerminalPane.cs). Keystrokes go to Claude Deck as they're typed; the screen comes
// back as messages: size, reset, data, live, exit.
(() => {
  const deck = window.chrome.webview;
  const post = (message) => deck.postMessage(message);
  const box = document.getElementById('box');

  const xterm = new Terminal({
    theme: { background: '#1a1f1d', foreground: '#ebe6d6', cursor: '#ebe6d6', cursorAccent: '#1a1f1d', selectionBackground: 'rgba(128, 128, 128, 0.35)' },
    fontFamily: '"Cascadia Code", "Cascadia Mono", Consolas, monospace',
    fontSize: 13,
    cursorBlink: true,
    scrollback: 5000,
    windowsPty: { backend: 'conpty' },
  });
  const fit = new FitAddon.FitAddon();
  xterm.loadAddon(fit);
  xterm.open(box);

  let cols = 0;
  let rows = 0;
  let live = false; // false while the kept screen is replayed
  let fitTimer = null;
  let ended = false; // the session has ended: nothing can be typed, so nothing is dropped

  // Claude Code asks for its mouse modes again with every focus report, lowest first (?1000h
  // ?1002h ?1003h). xterm.js keeps a single mouse mode, so ?1000h drops it to clicks only for a
  // moment, and that ends a drag in progress: the first drag after clicking into the terminal
  // reached Claude Code as a click and a release, so it selected and copied nothing. Real
  // terminals treat the modes as separate switches, the highest one on winning; so here too a
  // lower mode asked for while a higher one is on changes nothing (docs/CLAUDE-CODE-INTERNALS.md).
  const MOUSE_MODES = { 1000: 1, 1002: 2, 1003: 3 };
  const MOUSE_NOW = { none: 0, x10: 0, vt200: 1, drag: 2, any: 3 };
  xterm.parser.registerCsiHandler({ prefix: '?', final: 'h' }, (params) =>
    params.length > 0 && params.every((p) => MOUSE_MODES[p] && MOUSE_MODES[p] < MOUSE_NOW[xterm.modes.mouseTrackingMode]));

  // Claude Code copies a selection two ways: PowerShell's Set-Clipboard (which it gives 2 seconds
  // to start) and OSC 52, asking the terminal to do it, as Windows Terminal does. This does it
  // too, so a copy lands even when PowerShell is slow. Only writes: a request to read the
  // clipboard ("?") gets no answer. Only when live, or showing a terminal again would copy an
  // old selection again.
  xterm.parser.registerOscHandler(52, (data) => {
    const i = data.indexOf(';'); // "c;<base64>": which clipboard, then the text
    const payload = i === -1 ? '' : data.slice(i + 1);
    if (!live || !payload || payload === '?') return true;
    let text = '';
    try { text = new TextDecoder().decode(Uint8Array.from(atob(payload), (c) => c.charCodeAt(0))); } catch { return true; }
    if (text) post({ t: 'copy', text });
    return true;
  });

  xterm.onData((d) => post({ t: 'input', d }));
  xterm.onBinary((d) => post({ t: 'input', d, binary: true }));

  // The keys the window keeps for itself, so there is always a way out of the terminal by
  // keyboard: between sessions and views, the palette, a new session, rename, and pane cycling.
  function deckKey(e) {
    const key = e.key.toLowerCase();
    const mods = `${e.ctrlKey ? 'ctrl+' : ''}${e.altKey ? 'alt+' : ''}${e.shiftKey ? 'shift+' : ''}`;
    if (e.metaKey) return null;
    const name = mods + key;
    return ['ctrl+tab', 'ctrl+shift+tab', 'ctrl+k', 'ctrl+shift+n', 'alt+1', 'alt+2', 'alt+3', 'alt+4', 'f2', 'f6', 'shift+f6'].includes(name) ? name : null;
  }

  // Ctrl+V and Ctrl+Shift+V paste, and Ctrl+Shift+C copies, as terminals have them (Ctrl+C is Claude
  // Code's: it interrupts); Shift+Enter is a line break; the window's own keys pass Claude Code by;
  // everything else is Claude Code's.
  xterm.attachCustomKeyEventHandler((e) => {
    // The window's own keys are taken by the listener on the window, before they get here.
    if (deckKey(e)) return false;
    if (e.type !== 'keydown') return true;
    const key = e.key.toLowerCase();
    // xterm.js would turn Ctrl+V into the byte 0x16 and cancel the browser's paste, and Claude Code
    // 2.1.341 on Windows attaches and pastes nothing for 0x16 (its image paste there is Alt+V).
    // Skipped here, the key is left to the browser, whose paste event xterm.js sends as a bracketed
    // paste (an image: below).
    if (e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey && key === 'v') return false;
    // Shift+Enter would be a plain Enter, which sends the message. Claude Code takes a line feed
    // (the byte Ctrl+J makes) as a line break in every terminal, with no setup.
    if (e.shiftKey && !e.ctrlKey && !e.altKey && !e.metaKey && key === 'enter') {
      e.preventDefault();
      post({ t: 'input', d: '\n' });
      return false;
    }
    if (e.ctrlKey && e.shiftKey && !e.altKey && !e.metaKey && key === 'c') {
      e.preventDefault();
      const text = xterm.getSelection();
      if (text) post({ t: 'copy', text });
      return false;
    }
    if (e.ctrlKey && e.shiftKey && !e.altKey && !e.metaKey && key === 'v') {
      e.preventDefault();
      post({ t: 'paste' });
      return false;
    }
    return true;
  });

  // The same keys when xterm.js isn't the one being typed into (a session that has ended takes no
  // input, or the click landed beside the terminal): the window's keys always reach the window.
  window.addEventListener('keydown', (e) => {
    const mine = deckKey(e);
    if (!mine || e.defaultPrevented) return;
    e.preventDefault();
    e.stopPropagation();
    post({ t: 'shortcut', key: mine });
  }, true);

  // An image on the clipboard: the paste has no text, so Alt+V goes to Claude Code, which reads
  // the image from the clipboard itself (Alt+V is its image paste on Windows).
  box.addEventListener('paste', (e) => {
    const cd = e.clipboardData;
    if (!cd || cd.getData('text')) return;
    if ([...cd.items].some((i) => i.kind === 'file')) {
      e.preventDefault();
      e.stopPropagation();
      post({ t: 'input', d: '\x1bv' });
    }
  }, true);

  // Files dragged over the pane. WebView2 takes drops for itself (the window around it never sees
  // them), so this page shows the overlay and hands the dropped files to the host, which copies them
  // and types their paths. The overlay's text is set with textContent; nothing here builds HTML.
  const dropBox = document.getElementById('drop');
  const dropText = document.getElementById('dropText');
  let dragTimer = null;
  const hasFiles = (e) => !!e.dataTransfer && [...e.dataTransfer.types].includes('Files');
  function hideDrop() {
    clearTimeout(dragTimer);
    dropBox.hidden = true;
  }
  function showDrop() {
    dropText.textContent = ended ? 'Resume this session to drop files' : 'Drop to attach files to this session';
    dropBox.classList.toggle('refused', ended);
    dropBox.hidden = false;
    // dragover repeats while the pointer is over the pane; a quiet moment means it left.
    clearTimeout(dragTimer);
    dragTimer = setTimeout(hideDrop, 700);
  }
  window.addEventListener('dragenter', (e) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    showDrop();
  }, true);
  window.addEventListener('dragover', (e) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    // Stays "copy" while ended too: the drop still fires and the host answers with its notice.
    e.dataTransfer.dropEffect = 'copy';
    showDrop();
  }, true);
  window.addEventListener('dragleave', (e) => {
    if (e.relatedTarget === null) hideDrop();
  }, true);
  window.addEventListener('drop', (e) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    hideDrop();
    const files = [...e.dataTransfer.files];
    if (!files.length) return;
    const names = files.map((f) => f.name);
    try {
      deck.postMessageWithAdditionalObjects({ t: 'drop', names }, files);
    } catch (err) {
      // A file that can't be handed over: the host lists each name as unreadable.
      post({ t: 'drop', names });
    }
  }, true);

  function fitNow() {
    if (box.clientHeight < 40) return;
    fit.fit();
    if (!xterm.cols || !xterm.rows || (xterm.cols === cols && xterm.rows === rows)) return;
    cols = xterm.cols;
    rows = xterm.rows;
    post({ t: 'resize', cols, rows });
  }

  new ResizeObserver(() => {
    clearTimeout(fitTimer);
    fitTimer = setTimeout(fitNow, 80);
  }).observe(box);

  deck.addEventListener('message', (e) => {
    const m = e.data;
    if (m.t === 'size') {
      cols = m.cols;
      rows = m.rows;
      xterm.resize(m.cols, m.rows);
    } else if (m.t === 'reset') {
      live = false;
      ended = false;
      xterm.options.disableStdin = false;
      xterm.reset();
    } else if (m.t === 'data') {
      xterm.write(Uint8Array.from(atob(m.d), (c) => c.charCodeAt(0)));
    } else if (m.t === 'live') {
      // Everything kept has been sent: live once xterm.js has worked through it (writes are
      // queued). Then fit the terminal to its box; the console draws it again at that size.
      xterm.write('', () => {
        live = true;
        fitNow();
      });
    } else if (m.t === 'exit') {
      ended = true;
      xterm.options.disableStdin = true;
    } else if (m.t === 'paste') {
      xterm.paste(m.text);
    } else if (m.t === 'focus') {
      xterm.focus();
    } else if (m.t === 'look') {
      // The window's theme: its colors, the code font and whether the cursor blinks.
      document.body.style.background = m.background;
      const root = document.documentElement.style;
      if (m.accent) root.setProperty('--accent', m.accent);
      if (m.accentText) root.setProperty('--accent-text', m.accentText);
      root.setProperty('--muted', m.foreground);
      root.setProperty('--bg', m.background);
      xterm.options.theme = { background: m.background, foreground: m.foreground, cursor: m.cursor, cursorAccent: m.background, selectionBackground: m.selection };
      xterm.options.fontFamily = m.font;
      xterm.options.cursorBlink = m.cursorBlink;
      fitNow();
    }
  });

  post({ t: 'ready' });
})();
