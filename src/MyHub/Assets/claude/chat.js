// MyHub chat terminal: xterm.js wired to the Claude Code session MyHub runs in a pseudo console.
// Messages from MyHub: {t:"o", d} output, {t:"theme", ...} colours/font, {t:"clear"}, {t:"focus"}.
// Messages to MyHub:   {t:"ready"}, {t:"i", d} keyboard input, {t:"r", cols, rows} size, {t:"link", url}.
(function () {
  const host = window.chrome && window.chrome.webview;
  const send = m => host && host.postMessage(m);

  const term = new Terminal({
    fontFamily: '"Cascadia Mono", "Cascadia Code", Consolas, monospace',
    fontSize: 13.5,
    lineHeight: 1.25,
    cursorBlink: true,
    cursorStyle: 'bar',
    allowProposedApi: true,
    scrollback: 10000,
    macOptionIsMeta: true,
    rightClickSelectsWord: false,
  });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  // Links open in the system browser (MyHub checks the scheme).
  term.loadAddon(new WebLinksAddon.WebLinksAddon((e, url) => send({ t: 'link', url })));
  term.open(document.getElementById('term'));

  term.onData(d => send({ t: 'i', d }));

  // Ctrl+C copies when text is selected (otherwise it's an interrupt); Ctrl+V pastes.
  term.attachCustomKeyEventHandler(e => {
    if (e.type !== 'keydown') return true;
    if (e.ctrlKey && !e.shiftKey && e.key === 'c' && term.hasSelection()) {
      navigator.clipboard.writeText(term.getSelection()); term.clearSelection(); return false;
    }
    if (e.ctrlKey && e.key === 'v') {
      navigator.clipboard.readText().then(t => t && term.paste(t)); return false;
    }
    return true;
  });

  let last = '';
  function resize() {
    try { fit.fit(); } catch { return; }
    const k = term.cols + 'x' + term.rows;
    if (k !== last) { last = k; send({ t: 'r', cols: term.cols, rows: term.rows }); }
  }
  new ResizeObserver(() => resize()).observe(document.getElementById('term'));

  host && host.addEventListener('message', ev => {
    const m = ev.data;
    switch (m.t) {
      case 'o': term.write(m.d); break;
      case 'clear': term.reset(); break;
      case 'focus': term.focus(); break;
      case 'theme':
        document.documentElement.style.setProperty('--bg', m.theme.background);
        document.documentElement.style.setProperty('--thumb', m.thumb);
        term.options.theme = m.theme;
        if (m.fontSize) term.options.fontSize = m.fontSize;
        resize();
        break;
    }
  });

  resize();
  send({ t: 'ready' });
  term.focus();
})();
