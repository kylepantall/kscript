// Runs inside VS Code: opens a script with a typo and checks the language server's diagnostic, completion and hover.
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vscode = require('vscode');

async function waitFor(check, what, timeoutMs = 60000) {
  const start = Date.now();
  for (;;) {
    const value = await check();
    if (value) return value;
    if (Date.now() - start > timeoutMs) throw new Error('Timed out waiting for ' + what);
    await new Promise((r) => setTimeout(r, 250));
  }
}

// Types "op" on the first empty line, opens the suggest widget and accepts the top suggestion.
// Returns the line afterwards, so op://vault/item/field means another extension's snippet was offered.
async function typeAndAccept(folder, file) {
  const doc = await vscode.workspace.openTextDocument(path.join(folder, file));
  const editor = await vscode.window.showTextDocument(doc);
  const line = doc.getText().split('\n').findIndex((l) => l.trim() === '');
  editor.selection = new vscode.Selection(line, 0, line, 0);
  await vscode.commands.executeCommand('type', { text: 'op' });
  await vscode.commands.executeCommand('editor.action.triggerSuggest');
  await new Promise((r) => setTimeout(r, 3000));
  await vscode.commands.executeCommand('acceptSelectedSuggestion');
  await new Promise((r) => setTimeout(r, 500));
  const text = doc.lineAt(line).text;
  await vscode.commands.executeCommand('workbench.action.files.revert');
  return { languageId: doc.languageId, text };
}

async function snippetsFromOtherExtensions(folder) {
  const effective = (languageId) => {
    const editor = vscode.workspace.getConfiguration('editor', { languageId });
    return { snippetSuggestions: editor.get('snippetSuggestions'), showSnippets: editor.get('suggest.showSnippets') };
  };
  console.log('effective settings', JSON.stringify({ kscript: effective('kscript'), 'kscript-code': effective('kscript-code') }));

  // Control: in a plain text file the fixture's snippet is offered.
  const plain = await typeAndAccept(folder, 'snippets.txt');
  console.log('plaintext', JSON.stringify(plain));
  assert.match(plain.text, /op:\/\//, 'the fixture snippet works in plain text: ' + JSON.stringify(plain));

  for (const file of ['snippets.ks.xml', 'snippets.kscript']) {
    const result = await typeAndAccept(folder, file);
    console.log(file, JSON.stringify(result));
    assert.doesNotMatch(result.text, /op:\/\//, `other extensions' snippets are not offered in ${file}: ` + JSON.stringify(result));
  }
}

// The Run lens uses the terminal. Check still reports editor diagnostics.
async function runsScripts(folder) {
  const commands = await vscode.commands.getCommands(true);
  for (const id of ['kscript.run', 'kscript.debug', 'kscript.runTest', 'kscript.runTestsInFile', 'kscript.serve', 'kscript.check', 'kscript.formatProject', 'kscript.newProject', 'kscript.newScript', 'kscript.openDocs', 'kscript.showReferences', 'kscript.docs.search', 'kscript.docs.open', 'kscript.docs.popup']) {
    assert.ok(commands.includes(id), `${id} is registered`);
  }

  const ok = await vscode.workspace.openTextDocument(path.join(folder, 'writes.kscript'));
  assert.strictEqual(ok.languageId, 'kscript-code', 'the .kscript file is KScript');
  await vscode.window.showTextDocument(ok);
  const lenses = await waitFor(async () => {
    const found = await vscode.commands.executeCommand('vscode.executeCodeLensProvider', ok.uri);
    return found && found.length > 0 ? found : null;
  }, 'the Run lens');
  assert.deepStrictEqual(lenses.map((l) => [l.command.title, l.command.command]), [['▶ Run', 'kscript.run'], ['Debug', 'kscript.debug']]);

  assert.strictEqual(await vscode.commands.executeCommand('kscript.run', ok.uri), 0, 'the script ran');
  assert.strictEqual(fs.readFileSync(path.join(folder, 'ran.txt'), 'utf8').trim(), 'it ran', 'the script wrote its file');

  const bad = await vscode.workspace.openTextDocument(path.join(folder, 'stops here.kscript'));
  await vscode.window.showTextDocument(bad, { selection: new vscode.Range(0, 0, 0, 0) });
  assert.strictEqual(await vscode.commands.executeCommand('kscript.run', bad.uri.toString()), 3, 'a script that stops with an error exits with 3');
  assert.deepStrictEqual(vscode.languages.getDiagnostics(bad.uri), [], 'Run did not add a runtime problem');
  await vscode.commands.executeCommand('workbench.action.terminal.selectAll');
  await vscode.commands.executeCommand('workbench.action.terminal.copySelection');
  const output = (await vscode.env.clipboard.readText()).replace(/\r?\n/g, '');
  assert.ok(output.includes(`${bad.uri.fsPath}:2:1: FileNotFound:`), 'the terminal reports the file, line, column and failure');
  await vscode.commands.executeCommand('workbench.action.terminal.clearSelection');

  // New Script opens a script that is ready to run, with the first thing to change selected.
  const fresh = await vscode.commands.executeCommand('kscript.newScript');
  assert.strictEqual(fresh.languageId, 'kscript-code', 'the new script is KScript');
  assert.ok(fresh.isUntitled && fresh.getText().includes('echo "Hello {$name}!"'), 'the new script has the starter text');
  assert.strictEqual(fresh.getText(vscode.window.activeTextEditor.selection), 'world', 'the first thing to change is selected');
  await vscode.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');

  // A test file gets a lens for each test, and running one test passes.
  const tests = await vscode.workspace.openTextDocument(path.join(folder, 'cart.test.kscript'));
  await vscode.window.showTextDocument(tests);
  const testLenses = await waitFor(async () => {
    const found = await vscode.commands.executeCommand('vscode.executeCodeLensProvider', tests.uri);
    return found && found.length > 0 ? found : null;
  }, 'the Run test lenses');
  assert.deepStrictEqual(testLenses.map((l) => l.command.command), ['kscript.runTestsInFile', 'kscript.runTest', 'kscript.runTest']);
  const one = testLenses[1].command;
  assert.strictEqual(await vscode.commands.executeCommand(one.command, ...one.arguments), 0, 'the passing test passes');
  assert.strictEqual(await vscode.commands.executeCommand('kscript.runTestsInFile', tests.uri), 1, 'the file has a failing test');
}

// Exercise the same refinement through the language client, the file checker, and the test runner.
async function normalizerEdits(folder) {
  const doc = await vscode.workspace.openTextDocument(path.join(folder, 'normalizers.test.kscript'));
  const editor = await vscode.window.showTextDocument(doc);
  const at = (text, offset = 0) => {
    const index = doc.getText().indexOf(text);
    assert.ok(index >= 0, 'fixture contains ' + text);
    return doc.positionAt(index + offset);
  };
  const rangeOf = (text) => new vscode.Range(at(text), at(text, text.length));
  const command = (name) => vscode.commands.executeCommand(name, doc.uri);
  const labelsAt = async (position) => {
    const list = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, position);
    return list.items.map((item) => item.label.label || item.label);
  };
  const checkAndRun = async () => {
    assert.strictEqual(await command('kscript.checkFile'), 0, 'Check This File accepts the current normalizer');
    assert.strictEqual(await command('kscript.run'), 0, 'Run executes the tests on the current normalizer');
  };

  const helperUse = at('@trim_key($value)', 3);
  assert.ok((await labelsAt(helperUse)).includes('trim_key'), 'the later local helper is offered in the normalizer');
  const moduleFunctions = await labelsAt(at('@key_size(', 1));
  assert.ok(moduleFunctions.includes('key_size'), 'the module function is offered outside the refinement');
  assert.ok(!moduleFunctions.includes('trim_key'), 'the member stays out of module completions');
  const definitions = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', doc.uri, helperUse);
  assert.strictEqual(definitions.length, 1);
  const definition = definitions[0].targetSelectionRange || definitions[0].range;
  assert.strictEqual(doc.getText(definition), 'trim_key');
  assert.ok(definition.start.isEqual(at('fn trim_key(', 3)), 'Go to Definition selects the member declaration');
  const hovers = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, helperUse);
  assert.match(hovers.flatMap((h) => h.contents.map((c) => c.value || c)).join('\n'), /trim_key\(key: string\)/);
  await checkAndRun();

  const rename = await vscode.commands.executeCommand('vscode.executeDocumentRenameProvider', doc.uri, helperUse, 'clean_key');
  const edits = rename.get(doc.uri);
  assert.deepStrictEqual(edits.map((e) => doc.getText(e.range)), ['trim_key', 'trim_key', 'trim_key']);
  assert.ok(await vscode.workspace.applyEdit(rename), 'Rename updates the declaration, normalizer call and receiver call');
  assert.ok(await editor.edit((edit) => edit.replace(rangeOf('@clean_key($value)'), '@clean_key')));
  await checkAndRun();

  // A real edit prompts diagnostics. Ask the provider for the fix, apply it, then run the restored document.
  assert.ok(await editor.edit((edit) => edit.replace(rangeOf('@clean_key'), '@clean_keey')));
  const unknown = (editorOnly = false) => vscode.languages.getDiagnostics(doc.uri).find((d) =>
    (!editorOnly || (d.code && d.code.target)) && String((d.code && d.code.value) || d.code) === 'KS5001' && d.message.includes('@clean_keey'));
  // Language-server diagnostics link their code to its documentation. The CLI task matcher uses a plain code.
  const diagnostic = await waitFor(() => unknown(true), 'live diagnostic for the unknown normalizer helper');
  assert.strictEqual(await command('kscript.checkFile'), 1, 'Check This File rejects the unknown helper');
  assert.ok((await command('kscript.run')) > 0, 'the test runner also rejects the unknown helper');
  const actions = await vscode.commands.executeCommand('vscode.executeCodeActionProvider', doc.uri, diagnostic.range, 'quickfix');
  const fix = actions.find((a) => a.edit && a.edit.get(doc.uri).some((e) => e.newText === 'clean_key'));
  assert.ok(fix, 'the quick fix offers the scoped helper');
  assert.ok(await vscode.workspace.applyEdit(fix.edit));
  assert.ok(doc.getText().includes('normalize: @clean_key\n'), 'the fix preserves the callback reference');
  await waitFor(() => !unknown(true), 'the live language-server diagnostic to clear after the edit');
  await checkAndRun();
  await waitFor(() => !unknown(), 'the fixed diagnostic to disappear from both the editor and file checker');
}

async function interpolatedLinks(folder) {
  const { writeFixture, tokensOnLine } = require('../interpolation');
  const { file, settings, lines } = writeFixture(fs.mkdtempSync(path.join(folder, 'interpolation-')));
  const doc = await vscode.workspace.openTextDocument(file);
  await vscode.window.showTextDocument(doc);
  const syntax = await vscode.commands.executeCommand('_workbench.captureSyntaxTokens', doc.uri);
  assert.ok(syntax.some(t => t.c === 'passkeys' && /meta\.embedded\.expression.*variable\.other\.property/.test(t.t)),
    'VS Code colors the setting as a property inside the URL expression');
  const legend = await vscode.commands.executeCommand('vscode.provideDocumentSemanticTokensLegend', doc.uri);
  const semantic = await vscode.commands.executeCommand('vscode.provideDocumentSemanticTokens', doc.uri);
  const tokens = tokensOnLine(semantic.data, legend.tokenTypes, 1, lines[1]);
  for (const [text, type] of [['$kind', 'parameter'], ['url', 'property'], ['/finish', 'string']]) {
    assert.ok(tokens.some(t => t.text === text && t.type === type), 'VS Code semantic highlighting for ' + text);
  }

  for (const [anchor, destination, line, column] of [
    ['$kind', file, 1, lines[1].indexOf('kind:')],
    ['.url', settings, 3, 7],
  ]) {
    const position = new vscode.Position(1, lines[1].indexOf(anchor) + 2);
    const found = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', doc.uri, position);
    assert.ok(found.some(loc => (loc.uri || loc.targetUri).fsPath === destination &&
      (loc.range || loc.targetSelectionRange).start.isEqual(new vscode.Position(line, column))), 'Go to Definition on ' + anchor);
  }
}

async function liveAttributeScopes(folder) {
  const markup = [
    '<live id="actions">',
    '  <span title="live-action" @live-action(\'move-note\') on-action="@skip_render()">on-action</span>',
    '  <button live-action="save" on-action="@skip_render()" live-disable>Save</button>',
    '  <input @bind($draft, on: blur)>',
    "  <button @on-click(count += (')'->count() + (1 + 2))) @live-disable()>Run</button>",
    '</live>',
  ];
  for (const [file, lines] of [
    ['live-attributes.html', markup],
    ['live-attributes.kscript', [
      'import KScript.Web', 'type Actions extends Component {', '  fn render(): Component {',
      '    return ```html', ...markup.map(line => '    ' + line), '    ```', '  }', '}',
    ]],
  ]) {
    const fixture = path.join(folder, file);
    fs.writeFileSync(fixture, lines.join('\n'));
    const doc = await vscode.workspace.openTextDocument(fixture);
    await vscode.window.showTextDocument(doc);
    const tokens = await vscode.commands.executeCommand('_workbench.captureSyntaxTokens', doc.uri);
    const directives = tokens.filter(token => /keyword\.control\.directive\.kscript/.test(token.t)).map(token => token.c);
    assert.deepStrictEqual(directives, ['@live-action', 'on-action', 'live-action', 'on-action', 'live-disable',
      '@bind', '@on-click', '@live-disable'], file + '\n' + tokens.filter(token => /@|\(/.test(token.c)).map(token => JSON.stringify(token.c) + ' ' + token.t).join('\n'));
    assert.ok(tokens.some(token => token.c === 'title' && /entity\.other\.attribute-name\.html/.test(token.t)), file);
    assert.ok(tokens.some(token => token.c === 'count' && /meta\.embedded\.expression\.kscript.*support\.function\.kscript/.test(token.t)), file);
  }
}

async function componentStateFields(folder) {
  const componentFolder = path.join(folder, '_components');
  fs.mkdirSync(componentFolder, { recursive: true });
  const file = path.join(componentFolder, 'note-editor.kscript');
  const lines = [
    'import KScript.Web',
    'type NoteEditor extends Component {',
    '  caption => $title',
    "  title: string = 'New note'",
    '  edits: int = 0',
    '  fn render(): Component {',
    '    return ```html',
    '    <input bind="">',
    "    <input @bind('')>",
    '    <button @on-click(edits += 1)>Save</button>',
    '    <output>{$title} | {$edits}</output>',
    '    ```',
    '  }',
    '}',
  ];
  fs.writeFileSync(file, lines.join('\n'));
  const doc = await vscode.workspace.openTextDocument(file);
  await vscode.window.showTextDocument(doc);
  for (const [source, trigger] of [['bind="', '"'], ["@bind('", "'"]]) {
    const position = doc.positionAt(doc.getText().indexOf(source) + source.length);
    const choices = await waitFor(async () => {
      const list = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, position, trigger);
      const labels = list.items.map(item => item.label.label || item.label);
      return labels.includes('title') && labels;
    }, 'writable component fields in ' + source);
    assert.deepStrictEqual(choices.sort(), ['edits', 'title'], 'computed properties cannot be bound');
  }
}

async function dispatchWorkflow(folder) {
  const doc = await vscode.workspace.openTextDocument(path.join(folder, 'dispatch-workflow.test.kscript'));
  await vscode.window.showTextDocument(doc);
  const call = doc.getText().indexOf('->dispatch(');
  assert.ok(call >= 0);
  const definitions = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', doc.uri, doc.positionAt(call + 4));
  assert.strictEqual(definitions.length, 1);
  const target = definitions[0];
  const policy = await vscode.workspace.openTextDocument(target.targetUri || target.uri);
  assert.strictEqual(policy.uri.fsPath, path.join(folder, 'types', 'dispatch-policy.kscript'));
  const range = target.targetSelectionRange || target.range;
  assert.strictEqual(policy.getText(range), 'dispatch');
  assert.strictEqual(await vscode.commands.executeCommand('kscript.runTestsInFile', doc.uri), 0);
}

async function licenseGuardWarnings(folder) {
  const doc = await vscode.workspace.openTextDocument(path.join(folder, 'tools', 'issue-license.kscript'));
  await vscode.window.showTextDocument(doc);
  const warnings = await waitFor(() => {
    const problems = vscode.languages.getDiagnostics(doc.uri);
    return problems.length === 3 && problems;
  }, 'three license guard warnings in Problems');
  assert.deepStrictEqual(warnings.map((d) => {
    assert.strictEqual(d.severity, vscode.DiagnosticSeverity.Warning);
    assert.strictEqual(doc.getText(d.range), 'if');
    assert.match(d.message, /Validation/);
    return [d.code.value, d.range.start.line + 1];
  }).sort((a, b) => a[1] - b[1]), [['KS5016', 3], ['KS5016', 6], ['KS5016', 9]]);
}

async function declarationHandlers(folder) {
  const doc = await vscode.workspace.openTextDocument(path.join(folder, 'declaration-catches.test.kscript'));
  await vscode.window.showTextDocument(doc);
  const call = doc.getText().indexOf('@fetch_name($mode)');
  assert.ok(call >= 0);
  const hovers = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, doc.positionAt(call + 3));
  const info = hovers.flatMap((h) => h.contents.map((c) => c.value || c)).join('\n');
  assert.match(info, /May throw/);
  assert.match(info, /Network/);
  assert.match(info, /NotFound/);
  assert.strictEqual(await vscode.commands.executeCommand('kscript.checkFile', doc.uri), 0);
  assert.strictEqual(await vscode.commands.executeCommand('kscript.runTestsInFile', doc.uri), 0);
}

async function manifestCompletions(folder) {
  const commit = '0123456789abcdef0123456789abcdef01234567';
  const source = 'https://github.com/example/client';
  const file = path.join(folder, 'kscript.json');
  const library = path.join(folder, 'lib', 'client');
  fs.mkdirSync(library, { recursive: true });
  fs.writeFileSync(path.join(library, '.kscript-lib.json'), JSON.stringify({ commit, source, packages: ['KScript.Net'] }));
  fs.writeFileSync(file, JSON.stringify({ libraries: { client: { commit, source } }, packages: [], types: { uuid: {} } }));
  const doc = await vscode.workspace.openTextDocument(file);
  await vscode.window.showTextDocument(doc);
  const text = doc.getText();
  async function suggests(needle, label, detail) {
    const position = doc.positionAt(text.indexOf(needle) + needle.length);
    return waitFor(async () => {
      const result = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, position);
      return result.items.some(item => item.label === label && item.detail === detail);
    }, detail, 10000);
  }
  await suggests('"packages":[', 'KScript.Net', 'Required by client');
  await suggests('"uuid":{', 'v', 'Option for uuid');
}

async function componentAndFieldCompletions(folder) {
  async function open(name, text) {
    const file = path.join(folder, name);
    fs.writeFileSync(file, text);
    const doc = await vscode.workspace.openTextDocument(file);
    const editor = await vscode.window.showTextDocument(doc);
    return { doc, editor };
  }
  const componentDir = path.join(folder, '_components');
  fs.mkdirSync(componentDir, { recursive: true });
  fs.writeFileSync(path.join(componentDir, 'view-mode.kscript'), [
    'import KScript.Web',
    'enum Mode { compact, expanded }',
    'type ViewMode extends Component {',
    '  mode: Mode',
    '  fn render(): Component {',
    '    return ```html',
    '    <p>{$mode}</p>',
    '    ```',
    '  }',
    '}',
  ].join('\n'));
  const board = await open('board-actions.kscript', [
    'import KScript.Web',
    'type BoardActions extends Component {',
    '  fn render(): Component {',
    '    return ```html',
    '    <live id="board"><state name="count" value="0" />',
    '      <span hidden @ on-action="count += 1"></span>',
    '      <view-mode mode="" />',
    '    </live>',
    '    ```',
    '  }',
    '}',
  ].join('\n'));
  const at = board.doc.positionAt(board.doc.getText().indexOf('hidden @') + 'hidden @'.length);
  const action = await waitFor(async () => {
    const list = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', board.doc.uri, at, '@');
    return list.items.find(i => (i.label.label || i.label) === '@live-action');
  }, 'live action completion after @ in a component');
  assert.ok(action.insertText instanceof vscode.SnippetString);
  await board.editor.insertSnippet(action.insertText, action.range.replacing || action.range);
  assert.ok(board.doc.getText().includes(`<span hidden @live-action('name') on-action="count += 1">`),
    'accepting the suggestion replaces the sigil and keeps the existing handler');
  const modeAt = board.doc.positionAt(board.doc.getText().indexOf('mode=""') + 'mode="'.length);
  const modes = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', board.doc.uri, modeAt, '"');
  assert.deepStrictEqual(modes.items.filter(i => i.kind === vscode.CompletionItemKind.Value)
    .map(i => i.label.label || i.label).sort(), ['compact', 'expanded']);

  const { doc } = await open('typed-board.kscript', [
    'enum Mode { quiet, loud }',
    'type Board { mode: Mode }',
    '$label = "some text"',
    '$count = 3',
    '$row = { count: 1 }',
    '$row.count = $count',
    'echo Board(mode: )',
  ].join('\n'));
  const inside = doc.positionAt(doc.getText().lastIndexOf('mode: ') + 'mode: '.length);
  const choices = await waitFor(async () => {
    const list = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, inside, ' ');
    const labels = list.items.filter(i => i.kind !== vscode.CompletionItemKind.Snippet).map(i => i.label.label || i.label);
    return labels.includes('quiet') && labels;
  }, 'enum field choices');
  assert.deepStrictEqual(choices.sort(), ['loud', 'quiet']);
  const countAt = doc.positionAt(doc.getText().indexOf('$row.count = $') + '$row.count = $'.length);
  const matching = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, countAt, '$');
  const variables = matching.items.map(i => i.label.label || i.label);
  assert.ok(variables.includes('count') && !variables.includes('label'), 'an inferred numeric field offers numeric variables');
}

async function highlightsFencedLanguages(folder) {
  const fence = "```";
  const cases = [
    ['', '# Untagged heading', [['Untagged heading', /heading.*markdown/]]],
    ['ps1', "Write-Output 'sample'", [['Write-Output', /support\.function\.powershell/]]],
    ['string', 'literal text', [['literal text', /string\.unquoted\.block\.kscript/]]],
    ['html', '<article>Card</article>', [['article', /entity\.name\.tag\.html/]]],
    ['xml', '<book isbn="42" />', [['book', /entity\.name\.tag\.localname\.xml/], ['isbn', /attribute-name.*xml/]]],
    ['latex', '\\section{Title}', [['section', /support\.function\.section\.latex/]]],
    ['kscript', '$count = 1', [['$count', /variable\.other\.assignment\.kscript/]]],
    ['css', '.card { color: red; }', [['color', /property-name\.css/]]],
    ['scss', '$accent: red;', [['$accent', /variable\.scss/]]],
    ['ks.css', '.card { padding: {@rem(24)}; }', [
      ['padding', /property-name\.css/], ['@rem', /entity\.name\.function\.kscript/],
    ]],
    ['ks.scss', '$space: 1rem; .card { margin: {$extra}; }', [
      ['$space', /variable\.scss/], ['$extra', /variable\.other\.kscript/],
    ]],
  ];
  const source = cases.map(([tag, body], i) =>
    ['$sample_' + i + ' = ' + fence + tag, '  ' + body, '  ' + fence].join('\n')).join('\n');
  const file = path.join(folder, 'highlight-fences.kscript');
  fs.writeFileSync(file, source + '\n');
  const doc = await vscode.workspace.openTextDocument(file);
  await vscode.window.showTextDocument(doc);
  const tokens = await vscode.commands.executeCommand('_workbench.captureSyntaxTokens', doc.uri);
  for (const [tag, , expectations] of cases) {
    for (const [text, scope] of expectations) {
      assert.ok(tokens.some(token => token.c.trim() === text && scope.test(token.t)),
        tag + ' fence should highlight ' + JSON.stringify(text) + ' with ' + scope + '\n' + JSON.stringify(tokens.filter(token => token.c.includes(text))));
    }
  }
  await vscode.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
}

async function formatsWholeFilesWithFences() {
  const fence = "```";
  const before = [
    'count=1',
    '// kscript-fmt: off',
    '$raw = ' + fence + 'css', '  .raw{color:blue;}', '  ' + fence,
    '// kscript-fmt: on',
    '$style = ' + fence + 'css', '  .card{color:red;}', '  ' + fence,
    '$guide = ' + fence + 'markdown', '  #  Title', '  ' + fence,
    '$example = ' + fence + 'kscript', '  value=1', '  ' + fence,
    '$plain = ' + fence + 'string', '  preserve   spaces', '  ' + fence,
    '$equation = ' + fence + 'latex', '  \\section{Math}', '  ' + fence,
    '',
  ].join('\n');
  const doc = await vscode.workspace.openTextDocument({ language: 'kscript-code', content: before });
  const editor = await vscode.window.showTextDocument(doc);
  editor.options = { tabSize: 2, insertSpaces: true };
  const formatter = vscode.languages.registerDocumentFormattingEditProvider(
    { language: 'markdown', scheme: 'kscript-fence' },
    {
      provideDocumentFormattingEdits(document) {
        if (!document.getText().startsWith('#  ')) return [];
        return [vscode.TextEdit.replace(new vscode.Range(0, 0, 0, 3), '# ')];
      },
    },
  );
  try {
    await vscode.commands.executeCommand('editor.action.formatDocument');
    const after = doc.getText();
    assert.match(after, /^count = 1\n/);
    assert.match(after, /\.card \{\n\s+color: red;\n\s*\}/);
    assert.match(after, /\.raw\{color:blue;\}/);
    assert.match(after, /# Title\n/);
    assert.match(after, /value = 1\n/);
    assert.match(after, /preserve   spaces\n/);
    assert.match(after, /\\section\{Math\}\n/);
    assert.strictEqual(vscode.window.activeTextEditor.document, doc);
    await vscode.commands.executeCommand('editor.action.formatDocument');
    assert.strictEqual(doc.getText(), after);
  } finally {
    formatter.dispose();
    await vscode.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
  }
}

async function run() {
  const folder = vscode.workspace.workspaceFolders[0].uri.fsPath;
  const doc = await vscode.workspace.openTextDocument(path.join(folder, 'hello.ks.xml'));
  assert.strictEqual(doc.languageId, 'kscript', 'the .ks.xml file is KScript');
  await vscode.window.showTextDocument(doc);
  await vscode.extensions.getExtension('kylepantall.kscript').activate();

  const diagnostics = await waitFor(() => {
    const d = vscode.languages.getDiagnostics(doc.uri);
    return d.length > 0 ? d : null;
  }, 'diagnostics');
  assert.ok(diagnostics.some((d) => /Did you mean \$total/.test(d.message)), JSON.stringify(diagnostics.map((d) => d.message)));
  // $total is only read through the typo, so it is unused: faded, with the Unnecessary tag.
  const unused = diagnostics.find((d) => String((d.code && d.code.value) || d.code) === 'KS6003');
  assert.ok(unused && (unused.tags || []).includes(vscode.DiagnosticTag.Unnecessary), JSON.stringify(diagnostics));

  const completions = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, new vscode.Position(2, 12));
  assert.ok(completions.items.some((i) => (i.label.label || i.label) === 'total'), 'variables are completed');

  const hovers = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, new vscode.Position(1, 4));
  assert.ok(hovers.length > 0, 'hover on <let>');

  // Type a space after the comma and accept the field without manually opening the suggest widget.
  const model = await vscode.workspace.openTextDocument(path.join(folder, 'license.kscript'));
  const editor = await vscode.window.showTextDocument(model);
  const nextField = model.lineAt(1).text.indexOf(']');
  editor.selection = new vscode.Selection(1, nextField, 1, nextField);
  await vscode.commands.executeCommand('type', { text: ' ' });
  await waitFor(async () => {
    await vscode.commands.executeCommand('acceptSelectedSuggestion');
    return model.lineAt(1).text.includes('[key_hash, owner_id]');
  }, 'automatic field suggestions after a comma and space');

  // An explicit file check works without a kscript.json and returns the CLI result.
  assert.strictEqual(await vscode.commands.executeCommand('kscript.checkFile', doc.uri), 1, 'the typo fails Check This File');
  const correct = await vscode.workspace.openTextDocument(path.join(folder, 'writes.kscript'));
  assert.strictEqual(await vscode.commands.executeCommand('kscript.checkFile', correct.uri), 0, 'a valid file passes');

  await highlightsFencedLanguages(folder);
  await formatsWholeFilesWithFences();

  // .html pages keep VS Code's HTML language and grammar; KScript only adds { } expressions on top.
  const page = await vscode.workspace.openTextDocument(path.join(folder, 'page.html'));
  assert.strictEqual(page.languageId, 'html', 'a page stays HTML');
  await vscode.window.showTextDocument(page);
  const tokens = await vscode.commands.executeCommand('_workbench.captureSyntaxTokens', page.uri);
  const scopeOf = (text) => (tokens.find((t) => t.c === text) || {}).t || '';
  assert.match(scopeOf('layout'), /keyword\.control\.page\.kscript/, 'KScript page commands have their own scope');
  assert.match(scopeOf('p'), /entity\.name\.tag\.html/, 'HTML tags are highlighted: ' + JSON.stringify(tokens));
  assert.match(scopeOf('class'), /entity\.other\.attribute-name\.html/, 'HTML attributes are highlighted');
  assert.match(scopeOf('$title'), /variable\.other\.kscript/, 'KScript expressions are highlighted in pages');
  const layout = await vscode.workspace.openTextDocument(path.join(folder, '_layout.html'));
  await vscode.window.showTextDocument(layout);
  const layoutTokens = await vscode.commands.executeCommand('_workbench.captureSyntaxTokens', layout.uri);
  assert.ok(!layoutTokens.some((t) => /invalid\.illegal/.test(t.t)), '<slot /> is not marked as an error: ' + JSON.stringify(layoutTokens));

  await snippetsFromOtherExtensions(folder);
  await runsScripts(folder);
  await normalizerEdits(folder);
  await declarationHandlers(folder);
  await licenseGuardWarnings(folder);
  await dispatchWorkflow(folder);
  await componentAndFieldCompletions(folder);
  await componentStateFields(folder);
  await liveAttributeScopes(folder);
  await interpolatedLinks(folder);
  await manifestCompletions(folder);
  await debugsScripts(folder);
  await showsBuiltInDocs(folder);

  console.log('VS Code integration test passed');
}

// Cmd-click on a built-in with no source: the link VS Code underlines, the popup it shows at the word (in place of the
// usual hover), the full page it opens as a tab, and the KScript Docs pane in the activity bar.
async function showsBuiltInDocs(folder) {
  const doc = await vscode.workspace.openTextDocument(path.join(folder, 'docs.kscript'));
  const editor = await vscode.window.showTextDocument(doc);
  const lineOf = (text) => doc.getText().split('\n').findIndex((l) => l.includes(text));
  const shapeLine = lineOf('catch Shape');
  const shape = new vscode.Position(shapeLine, doc.lineAt(shapeLine).text.indexOf('Shape') + 2);

  // What VS Code underlines while Cmd is held: Shape, Validation (in the throw and the catch) and echo, but not
  // rename, which is the script's own function and goes to its definition instead.
  const links = await waitFor(async () => {
    const found = await vscode.commands.executeCommand('vscode.executeLinkProvider', doc.uri);
    return found && found.some((l) => l.range.contains(shape)) ? found : null;
  }, 'a docs link on Shape');
  const linked = links.filter((l) => String(l.target).startsWith('command:kscript.docs.popup')).map((l) => doc.getText(l.range));
  for (const word of ['Shape', 'Validation', 'echo']) assert.ok(linked.includes(word), `${word} is a docs link: ${JSON.stringify(linked)}`);
  assert.ok(!linked.includes('rename'), 'the script\'s own function is not a docs link');
  assert.strictEqual(linked.filter((w) => w === 'Validation').length, 2, 'Validation is a link in the throw and the catch');

  // The click runs the link's command, which shows the popup where the word is: the hover there is now the docs.
  const link = links.find((l) => l.range.contains(shape));
  const args = JSON.parse(decodeURIComponent(String(link.target).split('?')[1]));
  assert.deepStrictEqual([args[0], args[2]], ['Shape', shapeLine], 'the link carries the name and where it is');
  await vscode.commands.executeCommand('kscript.docs.popup', ...args);
  assert.ok(editor.selection.active.isEqual(new vscode.Position(shapeLine, doc.lineAt(shapeLine).text.indexOf('Shape'))), 'the caret moved to the word');
  const hovers = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, shape);
  const text = hovers.flatMap((h) => h.contents.map((c) => c.value || String(c))).join('\n');
  assert.match(text, /\*\*Shape\*\* · error type/, 'the popup names Shape and what it is: ' + text);
  assert.match(text, /```kscript-code\nerror Shape extends Type\n```/, 'the signature is coloured as KScript');
  assert.match(text, /command:kscript\.docs\.open\?/, 'the popup links to the full page');

  // Moving away closes it: the next hover there is the usual one again.
  editor.selection = new vscode.Selection(0, 0, 0, 0);
  await waitFor(async () => {
    const again = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, shape);
    const plain = again.flatMap((h) => h.contents.map((c) => c.value || String(c))).join('\n');
    return plain && !plain.includes('Open full page') ? plain : null;
  }, 'the usual hover once the caret leaves the word');

  // "Open full page" opens the page as a tab next to the code; a second page reuses the same tab.
  await vscode.commands.executeCommand('kscript.docs.open', 'Shape');
  const tabs = () => vscode.window.tabGroups.all.flatMap((g) => g.tabs).filter((t) => / · KScript Docs$/.test(t.label));
  await waitFor(() => tabs().some((t) => t.label === 'Shape · KScript Docs'), 'the Shape docs tab');
  await vscode.commands.executeCommand('kscript.docs.open', '/guide/language/errors');
  await waitFor(() => tabs().length === 1 && tabs()[0].label !== 'Shape · KScript Docs', 'the guide page in the same tab');

  // The pane opens from Search Docs.
  await vscode.commands.executeCommand('kscript.docs.search');
  await vscode.commands.executeCommand('workbench.action.closeActiveEditor');
}

// The step debugger, driven as a person would: a breakpoint set in the editor, F5's command, then Step Into (F11),
// Step Over (F10), Step Out (Shift+F11) and Continue (F5). What VS Code shows is read back from the session it runs.
async function debugsScripts(folder) {
  const file = path.join(folder, 'debugging.kscript');
  const doc = await vscode.workspace.openTextDocument(file);
  await vscode.window.showTextDocument(doc);
  const messages = [];
  const tracker = vscode.debug.registerDebugAdapterTrackerFactory('kscript', {
    createDebugAdapterTracker: () => ({ onDidSendMessage: (m) => messages.push(m) }),
  });
  const stops = () => messages.filter((m) => m.type === 'event' && m.event === 'stopped');
  const output = () => messages.filter((m) => m.type === 'event' && m.event === 'output').map((m) => m.body.output).join('');
  let session;
  let stopped = 0;
  // Waits for the next stop, then says where VS Code is: the top frame's function and line, as the Call Stack shows it.
  const nextStop = async (what) => {
    await waitFor(() => stops().length > stopped, what, 30000);
    stopped = stops().length;
    const trace = await session.customRequest('stackTrace', { threadId: 1 });
    const top = trace.stackFrames[0];
    return { reason: stops()[stopped - 1].body.reason, at: `${top.name}:${top.line}`, frameId: top.id, frames: trace.stackFrames.map((f) => `${f.name}:${f.line}`) };
  };
  const variables = async (frameId, scopeName) => {
    const { scopes } = await session.customRequest('scopes', { frameId });
    const scope = scopes.find((s) => s.name === scopeName);
    assert.ok(scope, `the ${scopeName} scope is shown: ` + JSON.stringify(scopes));
    const { variables: rows } = await session.customRequest('variables', { variablesReference: scope.variablesReference });
    return rows.map((v) => `${v.name} = ${v.value}`);
  };

  const breakpoint = new vscode.SourceBreakpoint(new vscode.Location(doc.uri, new vscode.Position(5, 0)));
  vscode.debug.addBreakpoints([breakpoint]);
  const started = waitFor(() => vscode.debug.activeDebugSession, 'the debug session');
  const ended = new Promise((resolve) => {
    const done = vscode.debug.onDidTerminateDebugSession(() => {
      done.dispose();
      resolve();
    });
  });
  try {
    assert.ok(await vscode.commands.executeCommand('kscript.debug', doc.uri), 'the debugger started');
    session = await started;
    assert.strictEqual(session.type, 'kscript');

    let at = await nextStop('the breakpoint');
    assert.deepStrictEqual([at.reason, at.at], ['breakpoint', 'debugging.kscript:6'], 'stops at the breakpoint on line 6');
    assert.ok((await variables(at.frameId, 'Globals')).includes("$items = ['tea', 'cake']"), 'the Variables view shows the list');
    assert.strictEqual(vscode.window.activeTextEditor.document.uri.fsPath, doc.uri.fsPath, 'the script is on screen');

    await vscode.commands.executeCommand('workbench.action.debug.stepInto');
    at = await nextStop('step into');
    assert.deepStrictEqual([at.reason, at.at], ['step', 'describe():2'], 'Step Into enters the function');
    assert.deepStrictEqual(at.frames, ['describe():2', 'debugging.kscript:6'], 'the Call Stack shows the caller');
    assert.deepStrictEqual(await variables(at.frameId, 'Locals'), ["$item = 'tea'"], 'the function sees its argument');

    await vscode.commands.executeCommand('workbench.action.debug.stepOver');
    at = await nextStop('step over');
    assert.strictEqual(at.at, 'describe():3', 'Step Over goes to the next line');

    await vscode.commands.executeCommand('workbench.action.debug.stepOut');
    at = await nextStop('step out');
    assert.strictEqual(at.at, 'debugging.kscript:7', 'Step Out returns to the line after the call');

    const evaluated = await session.customRequest('evaluate', { expression: '$label', frameId: at.frameId, context: 'repl' });
    assert.strictEqual(evaluated.result, "'tea: 3 letters'", 'the Debug Console works out expressions');

    await vscode.commands.executeCommand('workbench.action.debug.continue');
    await ended;
    assert.match(output(), /tea: 3 letters/, 'the script\'s output is in the Debug Console');
  } finally {
    vscode.debug.removeBreakpoints([breakpoint]);
    tracker.dispose();
  }
}

module.exports = { run };
