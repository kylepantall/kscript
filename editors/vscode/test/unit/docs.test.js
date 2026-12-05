'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { popupMarkdown, pageHtml, paneHtml, groupResults, commandLink, escapeHtml, OPEN_COMMAND } = require('../../src/docs');

const shape = {
  name: 'Shape',
  title: 'Shape',
  kind: 'error type',
  signature: 'error Shape extends Type',
  markdown: 'Thrown when a value does not fit its type.\n\n```kscript-code\necho 1\n```\n',
  html: '<p>Thrown when a value does not fit its type.</p><pre class="try">echo 1</pre>',
};

test('a command link carries its arguments as encoded JSON', () => {
  const link = commandLink('Open full page', OPEN_COMMAND, ['list->count']);
  assert.equal(link, '[Open full page](command:kscript.docs.open?%5B%22list-%3Ecount%22%5D)');
  const args = JSON.parse(decodeURIComponent(link.match(/\?(.*)\)$/)[1]));
  assert.deepEqual(args, ['list->count']);
});

test('the popup shows the name, what it is, the signature as KScript, the docs and the full page link', () => {
  const markdown = popupMarkdown(shape);
  const lines = markdown.split('\n');
  assert.match(lines[0], /^\*\*Shape\*\* · error type {2}\[Open full page\]\(command:kscript\.docs\.open\?/);
  assert.ok(markdown.includes('```kscript-code\nerror Shape extends Type\n```'), 'the signature is coloured as KScript');
  assert.ok(markdown.includes('Thrown when a value does not fit its type.'));
  assert.match(lines.at(-1), /to run the examples · Esc closes$/);
});

test('a popup with no signature has no empty code block', () => {
  const markdown = popupMarkdown({ ...shape, signature: null, kind: 'statement', name: 'echo', title: 'echo' });
  assert.ok(!markdown.includes('```kscript-code\n\n'), markdown);
  assert.ok(!markdown.includes('null'), markdown);
});

test('the full page only runs its own scripts and the docs site script', () => {
  const html = pageHtml(shape, { css: 'body{}', js: 'window.docs=1;' }, { nonce: 'abc123', cspSource: 'vscode-resource:', dark: true });
  assert.match(html, /Content-Security-Policy" content="default-src 'none'; [^"]*script-src 'nonce-abc123'/);
  const scripts = html.match(/<script[^>]*>/g);
  assert.ok(scripts.length >= 2 && scripts.every((s) => s.includes('nonce="abc123"')), 'every script carries the nonce: ' + scripts);
  assert.ok(html.includes('window.docs=1;'), 'the docs site script makes the examples runnable');
  assert.ok(html.includes('<pre class="try">echo 1</pre>'), 'the entry HTML is on the page');
  assert.ok(html.includes('<title>Shape</title>'));
});

test('the full page escapes the title', () => {
  const html = pageHtml({ ...shape, title: '<b>x</b>' }, {}, { nonce: 'n', cspSource: 's', dark: false });
  assert.ok(html.includes('&lt;b&gt;x&lt;/b&gt;') && !html.includes('<h1 class="entry-title"><b>'));
});

test('the pane only runs its own script', () => {
  const html = paneHtml({ nonce: 'xyz', cspSource: 'vscode-resource:' });
  assert.match(html, /script-src 'nonce-xyz'/);
  assert.ok(html.match(/<script[^>]*>/g).every((s) => s.includes('nonce="xyz"')));
  assert.ok(html.includes('Search the KScript docs'));
});

test('search results list names first, then guides, leaving out empty groups', () => {
  const results = [
    { name: '/guide/language/errors', title: 'Errors' },
    { name: 'Shape', title: 'Shape' },
    { name: 'list->count', title: '->count()' },
  ];
  assert.deepEqual(groupResults(results).map((g) => [g.title, g.items.map((i) => i.name)]), [
    ['Reference', ['Shape', 'list->count']],
    ['Guides', ['/guide/language/errors']],
  ]);
  assert.deepEqual(groupResults([{ name: 'echo' }]).map((g) => g.title), ['Reference']);
  assert.deepEqual(groupResults([]), []);
});

test('HTML is escaped', () => {
  assert.equal(escapeHtml('<a href="x">&</a>'), '&lt;a href=&quot;x&quot;&gt;&amp;&lt;/a&gt;');
  assert.equal(escapeHtml(null), '');
});
