'use strict';

const test = require('node:test');
const assert = require('node:assert');
const path = require('path');
const { adapterCommand, completeConfiguration, supportsDebugging } = require('../../src/debug');

const script = path.join(path.sep, 'work', 'shop', 'checkout.kscript');

test('the debug adapter is kscript debug, or dotnet KScript.dll debug for a source build', () => {
  assert.deepStrictEqual(adapterCommand({ command: '/home/ada/.kscript/bin/kscript', args: [] }), { command: '/home/ada/.kscript/bin/kscript', args: ['debug'] });
  assert.deepStrictEqual(adapterCommand({ command: 'dotnet', args: ['/src/KScript.dll'] }), { command: 'dotnet', args: ['/src/KScript.dll', 'debug'] });
});

test('F5 without a launch.json debugs the open script, in its own folder', () => {
  const { config } = completeConfiguration({}, script, 'kscript-code');
  assert.deepStrictEqual(config, {
    type: 'kscript', request: 'launch', name: 'Debug checkout.kscript', program: script, cwd: path.dirname(script),
  });
});

test('a launch.json entry keeps what it says and fills in what it leaves out', () => {
  const { config } = completeConfiguration({ type: 'kscript', request: 'launch', name: 'Orders', args: ['--dry-run'], cwd: '/work' }, script, 'kscript-code');
  assert.strictEqual(config.program, script, 'no program: the open script');
  assert.deepStrictEqual(config.args, ['--dry-run']);
  assert.strictEqual(config.cwd, '/work');
});

test('there is nothing to debug without a KScript script', () => {
  assert.match(completeConfiguration({}, undefined, undefined).error, /Open a KScript script/);
  assert.match(completeConfiguration({}, '/work/notes.md', 'markdown').error, /Open a KScript script/);
  assert.match(completeConfiguration({ type: 'kscript', request: 'launch', name: 'x' }, undefined, undefined).error, /needs a "program"/);
});

test('a test file is sent to Run Tests instead', () => {
  assert.match(completeConfiguration({}, '/work/cart.test.kscript', 'kscript-code').error, /cart\.test\.kscript is a test file/);
});

test('an older kscript without kscript debug is found out once, by asking for its help', () => {
  const calls = [];
  const run = (command, args) => {
    calls.push([command, ...args].join(' '));
    return command.includes('old') ? { status: 2, stdout: '' } : { status: 0, stdout: 'Usage:\n  kscript debug\n' };
  };
  const stat = () => ({ mtimeMs: 1 });
  assert.strictEqual(supportsDebugging({ command: '/bin/kscript-new', args: [] }, run, stat), true);
  assert.strictEqual(supportsDebugging({ command: '/bin/kscript-new', args: [] }, run, stat), true);
  assert.strictEqual(supportsDebugging({ command: '/bin/kscript-old', args: [] }, run, stat), false);
  assert.deepStrictEqual(calls, ['/bin/kscript-new help debug', '/bin/kscript-old help debug'], 'each kscript is asked once');
});
