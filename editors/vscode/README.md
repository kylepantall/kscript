# KScript for VS Code

Language support for [KScript](https://github.com/kylepantall/kscript): scripts (`.kscript`, and `.ks.xml` for the XML form) and the HTML and Markdown pages that `kscript serve` runs.

- Errors and warnings as you type, with quick fixes
- Completion for statements, arguments, `$variables`, `@commands` and `->methods`
- Hover documentation and signature help
- Go to definition, find references and rename
- Outline, semantic highlighting and syntax highlighting, including `{ expressions }` in pages
- Run a script with the **Run** button, `Ctrl+F5` or the **▶ Run** line above its first statement, with runtime errors reported in the terminal
- Tests in the Testing view and a **▶ Run test** line above each one
- A step debugger: press `F5` or click **Debug** above a script to stop at breakpoints, step into, over and out of functions, and see every variable in the Variables view. Conditional breakpoints, hit counts and log points work too, and the script pauses where an error is thrown
- Suggestions with the everyday statements and methods first, parameter names shown beside plain values, and hovers with an example and an **Open docs** link
- Docs for the built-ins that have no source to go to: **Cmd+click** (**Ctrl+click** on Windows and Linux) on `Shape`, `Validation`, `echo`, `@now` or `->count` shows what the docs say about it in a popup right there, with its signature and an example. **Open full page** opens it as a tab where every example runs, and the **KScript Docs** pane in the activity bar searches all of the docs
- How many times each function is used, shown above it, and **Go to Symbol in Workspace** (`Ctrl+T`) across every script
- Format Document and format on save, using the same formatter as `kscript fmt` (scripts in both forms, and pages)

New to KScript? Open **Help > Welcome**, or run **Welcome: Open Walkthrough…** and pick **Get Started with KScript**: it goes from installing to your first script, running it, fixing a mistake and starting a project.

## Requirements

The extension uses the language server built into the `kscript` command, version 0.1.0 or later. Install KScript first.

Linux and macOS:

```sh
curl -fsSL https://raw.githubusercontent.com/kylepantall/kscript/master/install.sh | sh
```

Windows (PowerShell):

```powershell
irm https://raw.githubusercontent.com/kylepantall/kscript/master/install.ps1 | iex
```

The extension finds `kscript` where the installers put it (`~/.kscript/bin`, or `%LOCALAPPDATA%\Programs\kscript` on Windows), then on your `PATH`. Keep it up to date with `kscript update`, which updates this extension too. When the `kscript` binary changes, the extension restarts the language server on its own, so you never keep getting errors from the old version. **KScript: Restart Language Server** does the same by hand.

The **KScript: Open Install Guide** command is available in an empty window. If you use a custom CLI build, set `kscript.server.path` to its full path or its executable name on `PATH`, such as `kscript-dev`.

You can also install this extension from the command line with `kscript ide install`.

## Settings

| Setting | Default | Description |
| --- | --- | --- |
| `kscript.server.path` | empty | The `kscript` executable to use, if it isn't installed in the usual place. `~` and `${env:NAME}` are expanded. |
| `kscript.server.args` | `["lsp"]` | Arguments that start the language server. |
| `kscript.pages.enabled` | `auto` | Check `.html` and `.md` pages: `auto` in folders that look like a `kscript serve` site (`_components/`, `_layout.html`, `_layouts/` or `kscript.json`), `always`, or `never`. |
| `kscript.problems.workspace` | `true` | List problems for every KScript file in the project, as `kscript check` reports them, not only for open files. |
| `kscript.codeLens.enabled` | `true` | Show **Run** above a script, **Run test** above each test and how many times each function is used. |
| `kscript.trace.server` | `off` | Log the messages between VS Code and the language server (`messages` or `verbose`). |
| `kscript.autoCloseTags` | `true` | Add the end tag when you finish typing a start tag in a `.ks.xml` script: `<echo>` becomes `<echo></echo>`. |
| `kscript.blocks.dividers` | `true` | Draw a thin line between the top-level blocks of a script (functions, loops and comment-headed sections), like cells in a notebook. |

In component HTML fences, completion, hover, and diagnostics use the fields declared on the component class. Use `$record.title` or `$.record.title`, and type `$.` to list the values in scope.

## Problems for the whole project

In a project (a folder with a `kscript.json`), the Problems panel lists every file `kscript check` covers, open or not, including migrations, components and pages. The editor and `kscript check` share one checker, so they always list the same problems, and an unsaved edit shows up straight away in the files that use it. Files are checked in the background, and only those affected by a change are analysed again. Set `kscript.problems.workspace` to `false` to list problems for open files only.

## Project settings

A `kscript.json` at the top of a project (created by `kscript make project`) sets the lint rules the editor uses: `lint.rules` changes or turns off a diagnostic by code (`"KS3003": "off"`), and `lint.exclude` silences files and folders such as `_templates`. The extension validates `kscript.json` and completes its settings. See [Project settings](https://github.com/kylepantall/kscript/blob/master/docs/projects.md#project-settings-kscriptjson) for every setting.

The `format` section of `kscript.json` sets the formatting style (`"indent": 4`, `"indent": "tab"`, `"print_width": 100` and more); without it, Format Document follows your editor's tab settings. The extension is the default formatter for KScript scripts. For `.html` pages, choose **KScript** when VS Code asks which formatter to use. See [Formatting](https://github.com/kylepantall/kscript/blob/master/docs/formatting.md).

## Commands

- **KScript: Restart Language Server**: after updating `kscript` or changing settings.
- **KScript: Show Language Server Output**: the server's log, also opened by clicking **KScript** in the status bar.
- **KScript: New Script** (also in **File > New File…**): opens a short script that runs as it is, as a place to start.
- **KScript: Run Script** (`Ctrl+F5`, or the run button in the editor title bar): saves and runs the open script in the terminal. Runtime errors appear in the terminal with a link to the file and line. Use **Check This File** or **Check Project** for diagnostics in Problems. A new file that hasn't been saved yet runs too.
- **KScript: Run Tests**: runs `kscript test` for the workspace folder in a task.
- **KScript: Run Tests in This File**: runs the open test file. Test files (`*.test.kscript`, `*.test.ks.xml`) also get a run button in the editor title bar, and every test is listed in the Testing view, where it can be run on its own.
- **KScript: Serve Site**: runs `kscript serve` in the project's folder.
- **KScript: Check This File** saves the current script, runs `kscript check <file>` and lists its diagnostics in Problems. It also works on a standalone file. Find it in the Command Palette or the editor context menu.
- **KScript: Check Project**: runs `kscript check` and lists what it finds in Problems.
- **KScript: Format Project**: runs `kscript fmt` on the whole project.
- **KScript: New Project…**: asks for a name and a folder, runs `kscript make project`, and offers to open it.
- **KScript: Open Docs**: runs `kscript docs`, which opens the docs in your browser.
- **KScript: Search Docs**: opens the **KScript Docs** pane, which searches the docs as you type. Click a result to open its page as a tab next to your code, with a **Run** button on every example. The docs come from the `kscript` the extension runs, so they match it and work offline.

In a multi-root workspace, **Run Tests**, **Check Project**, **Format Project** and **Serve Site** use the folder containing the active file. If no open editor identifies a folder, pick one from the list. These commands save dirty files in the chosen folder first. A standalone script or test file runs from its own directory.

**Go to Symbol in Workspace** picks up folders you add or remove while the language server is running.

## Troubleshooting

If the status bar shows a warning, the extension couldn't find `kscript`. Install it as above, or set `kscript.server.path`. Run `kscript --version` in a terminal to check which version you have.
