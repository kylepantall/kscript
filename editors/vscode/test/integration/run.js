// Runs the extension inside a real VS Code (downloaded by @vscode/test-electron) against the built server.
// Usage: node test/integration/run.js <path to kscript executable or KScript.dll>
'use strict';

const path = require('path');
const fs = require('fs');
const os = require('os');
const { runTests } = require('@vscode/test-electron');

(async () => {
  const server = path.resolve(process.argv[2] || path.join(__dirname, '../../../../KScriptApp/bin/Release/net8.0/KScript.dll'));
  const workspace = fs.mkdtempSync(path.join(os.tmpdir(), 'kscript-vscode-'));
  fs.mkdirSync(path.join(workspace, '.vscode'));
  fs.writeFileSync(path.join(workspace, '.vscode', 'settings.json'), JSON.stringify({ 'kscript.server.path': server }));
  fs.writeFileSync(path.join(workspace, 'hello.ks.xml'), '<kscript>\n  <let name="total" value="1" />\n  <echo>{ $totl }</echo>\n</kscript>\n');
  fs.writeFileSync(path.join(workspace, 'snippets.ks.xml'), '<kscript>\n\n</kscript>\n');
  fs.writeFileSync(path.join(workspace, 'snippets.kscript'), '\n');
  fs.writeFileSync(path.join(workspace, 'license.kscript'),
    "import KScript.Data\nmodel License(key: 'key_hash', hidden: [key_hash,]) {\n  key_hash: string\n  owner_id: string\n}\n");
  fs.writeFileSync(path.join(workspace, 'snippets.txt'), '\n');
  // Scripts for the Run command: one that works, one that stops on its second line, and a test file.
  fs.writeFileSync(path.join(workspace, 'writes.kscript'), "import KScript.IO\n@write_text('ran.txt', 'it ran')\n");
  fs.writeFileSync(path.join(workspace, 'stops here.kscript'), "import KScript.IO\n@files('missing folder')\n");
  fs.writeFileSync(path.join(workspace, 'cart.test.kscript'),
    "test(name: \"starts empty\") {\n  expect(0, equals: 0)\n}\ntest(name: \"fails\") {\n  expect(1, equals: 2)\n}\n");
  // A script for the debugger: a breakpoint goes on line 6, the call into describe().
  fs.writeFileSync(path.join(workspace, 'debugging.kscript'), [
    'fn describe(item: string) {',
    '  $size = $item->count()',
    "  return \"{$item}: {$size} letters\"",
    '}',
    "$items = ['tea', 'cake']",
    '$label = @describe($items[0])',
    'echo $label',
    '',
  ].join('\n'));
  // Built-ins with no source to go to: a Cmd-click on Shape or Validation shows their docs in a popup instead.
  fs.writeFileSync(path.join(workspace, 'docs.kscript'), [
    'fn rename(name: string) {',
    '  if $name->count() < 3 {',
    "    throw Validation(message: 'Names need at least 3 letters')",
    '  }',
    '  return $name->title()',
    '}',
    '',
    'try {',
    "  echo @rename('al')",
    '} catch Shape {',
    "  echo 'never'",
    '} catch Validation as err {',
    '  echo $err.message',
    '}',
    '',
  ].join('\n'));
  for (const folder of ['tools', 'lib']) {
    fs.cpSync(path.join(__dirname, '../fixtures/diagnostics', folder), path.join(workspace, folder), { recursive: true });
  }
  const languageSamples = path.resolve(__dirname, '../../../../samples/scripts/tests/language');
  fs.mkdirSync(path.join(workspace, 'types'));
  for (const file of [
    'normalizers.test.kscript', 'types/login-name.kscript',
    'declaration-catches.test.kscript', 'types/status-reader.kscript',
    'dispatch-workflow.test.kscript', 'types/dispatch-policy.kscript', 'types/work-order.kscript',
    'types/dispatch-team.kscript', 'types/dispatch-ticket.kscript',
  ]) {
    fs.copyFileSync(path.join(languageSamples, file), path.join(workspace, file));
  }
  // A kscript serve page: VS Code's HTML grammar must still apply, with KScript { } highlighted on top.
  fs.writeFileSync(path.join(workspace, '_layout.html'), '<!doctype html>\n<html><body><main><slot /></main></body></html>\n');
  fs.writeFileSync(path.join(workspace, 'page.html'), '<layout path="_layout.html" title="Home">\n  <p class="lead">Hi {$title->upper()}</p>\n</layout>\n');

  try {
    await runTests({
      // The second extension contributes a snippet to every language, like 1Password's op:// one.
      extensionDevelopmentPath: [path.resolve(__dirname, '../..'), path.resolve(__dirname, '../fixtures/global-snippet')],
      extensionTestsPath: path.resolve(__dirname, 'suite.js'),
      launchArgs: [workspace, '--disable-extensions', '--disable-workspace-trust'],
    });
  } catch (err) {
    console.error('Integration tests failed:', err);
    process.exit(1);
  } finally {
    fs.rmSync(workspace, { recursive: true, force: true });
  }
})();
