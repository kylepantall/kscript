'use strict';

// The KScript docs in the editor. A Cmd/Ctrl-click on a built-in (Shape, echo, @now, ->count) shows its docs in a popup
// at the word, so nothing moves. "Open full page" opens the page as a tab with every example runnable, and the KScript
// Docs pane in the activity bar searches the docs and opens a result the same way. The language server holds the docs
// (the same ones `kscript docs` and `kscript mcp` serve), so this works offline and matches the installed kscript.

const POPUP_COMMAND = 'kscript.docs.popup';
const OPEN_COMMAND = 'kscript.docs.open';
const PANE_VIEW = 'kscript.docsPane';
const WORD = /(?:@|->)?[A-Za-z_][A-Za-z0-9_]*/;

/** A command link for Markdown: [text](command:id?args). */
function commandLink(text, command, args) {
  return `[${text}](command:${command}?${encodeURIComponent(JSON.stringify(args))})`;
}

/** The popup's Markdown: the name and what it is, its signature as KScript, the docs, and a link to the full page. */
function popupMarkdown(entry) {
  const lines = [`**${entry.title}** · ${entry.kind}  ${commandLink('Open full page', OPEN_COMMAND, [entry.name])}`, ''];
  if (entry.signature) lines.push('```kscript-code', entry.signature, '```', '');
  lines.push(entry.markdown.trim(), '', '---', '', `${commandLink('Open full page', OPEN_COMMAND, [entry.name])} to run the examples · Esc closes`);
  return lines.join('\n');
}

function escapeHtml(text) {
  return String(text ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

/** A random value for the page's Content-Security-Policy, so only the page's own scripts run. */
function makeNonce() {
  const chars = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789';
  let nonce = '';
  for (let i = 0; i < 32; i++) nonce += chars[Math.floor(Math.random() * chars.length)];
  return nonce;
}

// The docs site's colours follow the editor's theme, so the page looks like part of VS Code.
const THEME_CSS = `
:root, :root[data-theme="dark"], :root[data-theme="light"] {
  --bg: var(--vscode-editor-background);
  --bg-soft: var(--vscode-sideBar-background, var(--vscode-editor-background));
  --bg-code: var(--vscode-textCodeBlock-background, var(--vscode-editorWidget-background));
  --fg: var(--vscode-editor-foreground);
  --fg-soft: var(--vscode-descriptionForeground);
  --fg-faint: var(--vscode-disabledForeground, var(--vscode-descriptionForeground));
  --border: var(--vscode-panel-border, var(--vscode-widget-border, rgba(128,128,128,.35)));
  --accent: var(--vscode-textLink-foreground);
  --accent-soft: var(--vscode-editor-selectionHighlightBackground, transparent);
  --accent-fg: var(--vscode-button-foreground);
  --sans: var(--vscode-font-family);
  --mono: var(--vscode-editor-font-family);
}
body { background: var(--bg); font-size: 14px; }
main.doc { max-width: 860px; margin: 0 auto; padding: 20px 32px 48px; }
.entry-kind { display: inline-block; font-size: 12px; padding: 1px 8px; border-radius: 10px; background: var(--vscode-badge-background); color: var(--vscode-badge-foreground); }
.entry-title { font-family: var(--mono); margin: 8px 0 12px; }
.signature code { font-style: italic; }
.try .run { background: var(--vscode-button-background); color: var(--vscode-button-foreground); }
.try .run:hover { background: var(--vscode-button-hoverBackground); }
`;

// In the page, the docs script's calls to /api/run and /api/convert go to the language server through the extension,
// and links open docs pages in the same tab (or the browser, for other sites).
const BRIDGE_JS = `
(function () {
  const vscode = acquireVsCodeApi();
  const waiting = new Map();
  let next = 0;
  window.fetch = function (path, options) {
    return new Promise(function (resolve) {
      const id = ++next;
      waiting.set(id, resolve);
      vscode.postMessage({ type: 'api', id: id, path: String(path), body: JSON.parse((options && options.body) || '{}') });
    });
  };
  window.addEventListener('message', function (event) {
    const message = event.data;
    if (!message || message.type !== 'api' || !waiting.has(message.id)) return;
    const resolve = waiting.get(message.id);
    waiting.delete(message.id);
    resolve({ status: message.status, json: function () { return Promise.resolve(message.body); } });
  });
  document.addEventListener('click', function (event) {
    const link = event.target.closest('a[href]');
    if (!link) return;
    const href = link.getAttribute('href');
    if (href.startsWith('#')) return;
    event.preventDefault();
    vscode.postMessage({ type: 'open', href: href });
  });
})();
`;

/** The full page: the docs site's stylesheet and script, the entry, and every example a playground. */
function pageHtml(entry, assets, { nonce, cspSource, dark, format }) {
  const signature = entry.signature
    ? `<div class="code signature" data-lang="kscript"><pre><code>${escapeHtml(entry.signature)}</code></pre></div>`
    : '';
  return `<!DOCTYPE html>
<html lang="en" data-theme="${dark ? 'dark' : 'light'}" data-format="${format === 'xml' ? 'xml' : 'kscript'}">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src ${cspSource} 'unsafe-inline'; img-src ${cspSource} data:; script-src 'nonce-${nonce}';">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${escapeHtml(entry.title)}</title>
<style>${assets.css || ''}</style>
<style>${THEME_CSS}</style>
</head>
<body>
<main class="doc">
<span class="entry-kind">${escapeHtml(entry.kind)}</span>
<h1 class="entry-title">${escapeHtml(entry.title)}</h1>
${signature}
${entry.html}
</main>
<script nonce="${nonce}">${BRIDGE_JS}</script>
<script nonce="${nonce}">${assets.js || ''}</script>
</body>
</html>`;
}

/** The KScript Docs pane: a search box and the results, each opening its page as a tab. */
function paneHtml({ nonce, cspSource }) {
  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src ${cspSource} 'unsafe-inline'; script-src 'nonce-${nonce}';">
<style>
body { padding: 0 8px 12px; color: var(--vscode-foreground); font-family: var(--vscode-font-family); font-size: var(--vscode-font-size); }
label { position: absolute; left: -9999px; }
input { width: 100%; box-sizing: border-box; margin: 8px 0; padding: 4px 6px; color: var(--vscode-input-foreground); background: var(--vscode-input-background); border: 1px solid var(--vscode-input-border, transparent); outline-color: var(--vscode-focusBorder); }
.group { margin: 10px 0 2px; font-size: 11px; font-weight: 700; text-transform: uppercase; color: var(--vscode-descriptionForeground); }
button.result { display: block; width: 100%; text-align: left; padding: 4px 6px; border: 0; background: none; color: inherit; font: inherit; cursor: pointer; border-radius: 3px; }
button.result:hover, button.result:focus { background: var(--vscode-list-hoverBackground); outline: none; }
button.result:focus-visible { outline: 1px solid var(--vscode-focusBorder); }
.name { font-family: var(--vscode-editor-font-family); color: var(--vscode-symbolIcon-classForeground, var(--vscode-foreground)); }
.kind { margin-left: 6px; font-size: 11px; color: var(--vscode-descriptionForeground); }
.summary { display: block; font-size: 12px; color: var(--vscode-descriptionForeground); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.empty { color: var(--vscode-descriptionForeground); margin: 8px 2px; }
</style>
</head>
<body>
<label for="query">Search the KScript docs</label>
<input id="query" type="search" placeholder="Search docs: Shape, echo, ->convert" autofocus>
<div id="results"><p class="empty">Search for a type, statement, function or method, or a guide topic. Click a result to open its page.</p></div>
<script nonce="${nonce}">
(function () {
  const vscode = acquireVsCodeApi();
  const input = document.getElementById('query');
  const results = document.getElementById('results');
  const state = vscode.getState() || {};
  let timer;
  function esc(s) { return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }
  input.value = state.query || '';
  input.addEventListener('input', function () {
    clearTimeout(timer);
    timer = setTimeout(function () { vscode.setState({ query: input.value }); vscode.postMessage({ type: 'search', query: input.value }); }, 120);
  });
  input.addEventListener('keydown', function (e) {
    if (e.key === 'ArrowDown') { const first = results.querySelector('button'); if (first) { first.focus(); e.preventDefault(); } }
    if (e.key === 'Enter') { const first = results.querySelector('button'); if (first) first.click(); }
  });
  results.addEventListener('keydown', function (e) {
    const b = e.target.closest('button');
    if (!b) return;
    const all = Array.from(results.querySelectorAll('button'));
    const i = all.indexOf(b);
    if (e.key === 'ArrowDown' && all[i + 1]) { all[i + 1].focus(); e.preventDefault(); }
    if (e.key === 'ArrowUp') { (all[i - 1] || input).focus(); e.preventDefault(); }
  });
  results.addEventListener('click', function (e) {
    const b = e.target.closest('button.result');
    if (b) vscode.postMessage({ type: 'open', name: b.dataset.name });
  });
  window.addEventListener('message', function (event) {
    const m = event.data;
    if (!m || m.type !== 'results' || m.query !== input.value) return;
    if (!m.query.trim()) { results.innerHTML = '<p class="empty">Search for a type, statement, function or method, or a guide topic. Click a result to open its page.</p>'; return; }
    if (!m.results.length) { results.innerHTML = '<p class="empty">Nothing in the docs matches. Try a type, statement or method name.</p>'; return; }
    let html = '';
    m.groups.forEach(function (group) {
      html += '<div class="group">' + esc(group.title) + '</div>';
      group.items.forEach(function (r) {
        html += '<button class="result" data-name="' + esc(r.name) + '" title="' + esc(r.summary) + '"><span class="name">' + esc(r.title) + '</span><span class="kind">' + esc(r.kind) + '</span><span class="summary">' + esc(r.summary) + '</span></button>';
      });
    });
    results.innerHTML = html;
  });
  if (input.value) vscode.postMessage({ type: 'search', query: input.value });
})();
</script>
</body>
</html>`;
}

/** Search results grouped as the pane lists them: names first, then guides. */
function groupResults(results) {
  const names = results.filter((r) => !String(r.name).startsWith('/'));
  const guides = results.filter((r) => String(r.name).startsWith('/'));
  const groups = [];
  if (names.length) groups.push({ title: 'Reference', items: names });
  if (guides.length) groups.push({ title: 'Guides', items: guides });
  return groups;
}

/**
 * Registers the popup, the full page and the pane. Returns the hover middleware the language client uses, so the
 * popup shows in place of the usual hover for the word that was clicked.
 * @param vscode the vscode API
 * @param context the extension context
 * @param getClient () => the running language client, or undefined
 */
function registerDocs(vscode, context, getClient) {
  let popup; // { uri, range, entry }: the word whose docs the next hover there shows
  let panel;
  let assets;

  const request = async (method, params) => {
    const client = getClient();
    if (!client) throw new Error('The KScript language server is not running.');
    return client.sendRequest(method, params);
  };

  async function showPopup(name, uri, line, character) {
    const editor = vscode.window.visibleTextEditors.find((e) => e.document.uri.toString() === uri) || vscode.window.activeTextEditor;
    if (!editor) return;
    const entry = await request('kscript/docs', { name });
    if (!entry) {
      vscode.window.setStatusBarMessage(`The KScript docs have nothing on ${name}.`, 4000);
      return;
    }
    const position = new vscode.Position(line, character);
    const range = editor.document.getWordRangeAtPosition(position, WORD) || new vscode.Range(position, position);
    popup = { uri: editor.document.uri.toString(), range, entry };
    // The hover shows where the caret is: put it on the word that was clicked, where the click put it anyway.
    editor.selection = new vscode.Selection(range.start, range.start);
    await vscode.commands.executeCommand('editor.action.showHover', { focus: 'noAutoFocus' });
  }

  /** Hover middleware: the popup for the clicked word, else the usual hover. */
  function provideHover(document, position, token, next) {
    if (popup && popup.uri === document.uri.toString() && popup.range.contains(position)) {
      const markdown = new vscode.MarkdownString(popupMarkdown(popup.entry));
      markdown.isTrusted = { enabledCommands: [OPEN_COMMAND] };
      return new vscode.Hover(markdown, popup.range);
    }
    popup = undefined;
    return next(document, position, token);
  }

  async function openPage(name) {
    if (!name) return;
    const entry = await request('kscript/docs', { name });
    if (!entry) {
      vscode.window.showInformationMessage(`The KScript docs have nothing on ${name}.`);
      return;
    }
    assets = assets || (await request('kscript/docsAssets', {})) || {};
    if (!panel) {
      panel = vscode.window.createWebviewPanel('kscript.docsPage', entry.title, vscode.ViewColumn.Active, { enableScripts: true, retainContextWhenHidden: true });
      panel.iconPath = { light: vscode.Uri.joinPath(context.extensionUri, 'icons', 'docs-light.svg'), dark: vscode.Uri.joinPath(context.extensionUri, 'icons', 'docs-dark.svg') };
      panel.onDidDispose(() => { panel = undefined; }, null, context.subscriptions);
      panel.webview.onDidReceiveMessage((message) => pageMessage(message), null, context.subscriptions);
    }
    panel.title = `${entry.title} · KScript Docs`;
    const dark = vscode.window.activeColorTheme.kind !== vscode.ColorThemeKind.Light && vscode.window.activeColorTheme.kind !== vscode.ColorThemeKind.HighContrastLight;
    panel.webview.html = pageHtml(entry, assets, { nonce: makeNonce(), cspSource: panel.webview.cspSource, dark });
    panel.reveal(undefined, false);
  }

  async function pageMessage(message) {
    if (!message || !panel) return;
    if (message.type === 'open') {
      const href = String(message.href || '');
      if (/^https?:/i.test(href)) vscode.env.openExternal(vscode.Uri.parse(href));
      else if (href.startsWith('/')) openPage(href);
      return;
    }
    if (message.type !== 'api') return;
    let body;
    try {
      if (message.path === '/api/run') body = await request('kscript/runExample', { code: message.body.code, format: message.body.format, input: message.body.input });
      else if (message.path === '/api/convert') body = await request('kscript/convertExample', { code: message.body.code, to: message.body.to });
      else body = { error: 'There is no such API.' };
    } catch (err) {
      body = { error: err && err.message ? err.message : String(err) };
    }
    const status = body && body.error && body.output === undefined && body.code === undefined ? 422 : 200;
    if (panel) panel.webview.postMessage({ type: 'api', id: message.id, status, body });
  }

  const pane = {
    resolveWebviewView(view) {
      view.webview.options = { enableScripts: true };
      view.webview.html = paneHtml({ nonce: makeNonce(), cspSource: view.webview.cspSource });
      view.webview.onDidReceiveMessage(async (message) => {
        if (message && message.type === 'open') openPage(message.name);
        if (message && message.type === 'search') {
          let results = [];
          try {
            results = message.query.trim() ? (await request('kscript/searchDocs', { query: message.query, limit: 30 })) || [] : [];
          } catch {
            results = [];
          }
          view.webview.postMessage({ type: 'results', query: message.query, results, groups: groupResults(results) });
        }
      });
    },
  };

  context.subscriptions.push(
    vscode.commands.registerCommand(POPUP_COMMAND, showPopup),
    vscode.commands.registerCommand(OPEN_COMMAND, openPage),
    vscode.commands.registerCommand('kscript.docs.search', () => vscode.commands.executeCommand(`${PANE_VIEW}.focus`)),
    vscode.window.registerWebviewViewProvider(PANE_VIEW, pane, { webviewOptions: { retainContextWhenHidden: true } }),
    vscode.window.onDidChangeTextEditorSelection((event) => {
      if (popup && event.textEditor.document.uri.toString() === popup.uri && !event.selections.some((s) => popup.range.contains(s.active))) popup = undefined;
    }),
    vscode.workspace.onDidChangeTextDocument((event) => {
      if (popup && event.document.uri.toString() === popup.uri && event.contentChanges.length) popup = undefined;
    }),
  );

  return { provideHover, showPopup, openPage, pageMessage };
}

module.exports = { registerDocs, popupMarkdown, pageHtml, paneHtml, groupResults, commandLink, escapeHtml, POPUP_COMMAND, OPEN_COMMAND, PANE_VIEW };
