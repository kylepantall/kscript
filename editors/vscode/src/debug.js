// The step debugger: F5 (or Debug above a script) runs `kscript debug`, which speaks the Debug Adapter Protocol, and
// VS Code shows its breakpoints, call stack and variables. The helpers at the top don't use the vscode API, so they
// can be unit tested.
'use strict';

const cp = require('child_process');
const fs = require('fs');
const path = require('path');
const { isTestFile } = require('./run');

const DEBUG_TYPE = 'kscript';
const KSCRIPT_LANGUAGES = ['kscript', 'kscript-code'];

/** The command line that starts the debug adapter: `kscript debug`, or `dotnet KScript.dll debug` for a source build. */
function adapterCommand(found) {
  return { command: found.command, args: [...found.args, 'debug'] };
}

/**
 * Fills in a launch configuration. F5 with no launch.json gives an empty one, which debugs the script that is open;
 * a configuration without a program debugs the open script too. Returns { config } or { error } when there is
 * nothing to debug.
 */
function completeConfiguration(config, activeFile, activeLanguage) {
  const filled = { ...config };
  if (!filled.type && !filled.request && !filled.name) {
    if (!activeFile || !KSCRIPT_LANGUAGES.includes(activeLanguage)) {
      return { error: 'Open a KScript script (.kscript or .ks.xml) to debug it.' };
    }
    filled.type = DEBUG_TYPE;
    filled.request = 'launch';
    filled.name = 'Debug ' + path.basename(activeFile);
    filled.program = activeFile;
  }
  if (!filled.program) {
    if (!activeFile) return { error: 'launch.json needs a "program": the script to debug, such as "${file}".' };
    filled.program = activeFile;
  }
  if (isTestFile(filled.program)) {
    return { error: `${path.basename(filled.program)} is a test file. Run it with Run Tests; the debugger runs scripts.` };
  }
  filled.cwd = filled.cwd || path.dirname(filled.program);
  return { config: filled };
}

const probed = new Map();

/**
 * True when this kscript has `kscript debug`. An older one would take "debug" for a script's name, so it is asked
 * with `kscript help debug` once per executable (and again when the file changes, as `kscript update` does).
 */
function supportsDebugging(found, run = cp.spawnSync, stat = fs.statSync) {
  let key = found.command + ' ' + found.args.join(' ');
  try {
    const file = found.command === 'dotnet' && found.args[0] ? found.args[0] : found.command;
    key += ' ' + stat(file).mtimeMs;
  } catch {
    // Not a file we can see (a bare name on PATH): ask every time.
  }
  if (probed.has(key)) return probed.get(key);
  const result = run(found.command, [...found.args, 'help', 'debug'], { encoding: 'utf8', timeout: 15000, windowsHide: true });
  const supported = result.status === 0 && /kscript debug/.test(result.stdout || '');
  probed.set(key, supported);
  return supported;
}

/** Registers the debugger with VS Code. <paramref name="server"/> finds the kscript executable, as for Run. */
function registerDebugger(vscode, context, server) {
  function activeScript() {
    const editor = vscode.window.activeTextEditor;
    if (!editor || editor.document.uri.scheme !== 'file') return {};
    return { file: editor.document.uri.fsPath, language: editor.document.languageId };
  }

  context.subscriptions.push(
    vscode.debug.registerDebugConfigurationProvider(DEBUG_TYPE, {
      provideDebugConfigurations() {
        return [{ type: DEBUG_TYPE, request: 'launch', name: 'Debug script', program: '${file}' }];
      },
      async resolveDebugConfiguration(folder, config) {
        const active = activeScript();
        const { config: filled, error } = completeConfiguration(config, active.file, active.language);
        if (error) {
          vscode.window.showInformationMessage(error);
          return undefined;
        }
        // Debug what is on screen: unsaved changes would put the breakpoints on the wrong lines.
        const open = vscode.workspace.textDocuments.find((d) => d.uri.scheme === 'file' && d.uri.fsPath === filled.program);
        if (open && open.isDirty && !(await open.save())) return undefined;
        return filled;
      },
    }),
    vscode.debug.registerDebugAdapterDescriptorFactory(DEBUG_TYPE, {
      createDebugAdapterDescriptor() {
        const found = server();
        if (found.error) throw new Error(`${found.error} Install KScript to debug scripts.`);
        if (!supportsDebugging(found)) throw new Error('This kscript has no debugger yet. Run "kscript update" to get the latest release.');
        const { command, args } = adapterCommand(found);
        return new vscode.DebugAdapterExecutable(command, args);
      },
    }),
    vscode.commands.registerCommand('kscript.debug', async (target) => {
      const uri = typeof target === 'string' ? vscode.Uri.parse(target) : target && target.scheme ? target : vscode.window.activeTextEditor && vscode.window.activeTextEditor.document.uri;
      if (!uri || uri.scheme !== 'file') {
        vscode.window.showInformationMessage('Open a saved KScript script (.kscript or .ks.xml) to debug it.');
        return false;
      }
      const document = await vscode.workspace.openTextDocument(uri);
      if (!KSCRIPT_LANGUAGES.includes(document.languageId)) {
        vscode.window.showInformationMessage('Open a KScript script (.kscript or .ks.xml) to debug it.');
        return false;
      }
      return vscode.debug.startDebugging(vscode.workspace.getWorkspaceFolder(uri), {
        type: DEBUG_TYPE,
        request: 'launch',
        name: 'Debug ' + path.basename(uri.fsPath),
        program: uri.fsPath,
      });
    }),
  );
}

module.exports = { DEBUG_TYPE, adapterCommand, completeConfiguration, supportsDebugging, registerDebugger };
