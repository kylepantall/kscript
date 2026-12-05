# KScript

[![CI](https://github.com/kylepantall/kscript/actions/workflows/ci.yml/badge.svg)](https://github.com/kylepantall/kscript/actions/workflows/ci.yml)

**One readable language for your scripts, your websites and your desktop apps.** [kscript.orimovo.co.uk](https://kscript.orimovo.co.uk)

KScript is an open source language for scripts, web pages and desktop apps. You write it in the short `.kscript` format, or as XML that looks like the HTML you already know; both run the same. The same statements, expressions and functions run a terminal script, render a web page, update that page live as people click and type, and draw native desktop windows, all from one small binary on Windows, macOS and Linux. There is no JavaScript to write, no build step, no `node_modules` and no virtual environment.

```kscript
import KScript.Terminal

input(into: name) "What's your name? "
echo "Hello, { $name->trim()->title() }!"
```

```sh
kscript hello.kscript
```

## Why KScript

- **Learn it once, use it everywhere.** Scripts and web pages run on the same interpreter, so a function you write for a script works in a page unchanged. Import it with `import "lib/text.kscript"` and call it.
- **Interactive pages with no JavaScript.** Put a `<live>` block in a page and its buttons, inputs and forms run KScript handlers like `on-click="$count += 1"` on the server. Only that block is redrawn. You write no JavaScript and no API, and there is no build step.
- **Mistakes show up before anything runs.** Unknown elements, bad attributes, missing imports and syntax errors are reported before the first line runs, so a typo near the end can't leave a job half done. The errors say what to write instead.
- **An editor that understands your code.** The VS Code extension knows the type of every value, so `$person.` offers that person's fields and `$name->` offers string methods, including what your own functions return.
- **Batteries included, loaded only when used.** Files, HTTP, maths, Markdown, terminal prompts and web pages come as packages. A script imports the ones it needs, and a terminal script never loads the web server.
- **One binary, every OS.** Install a native program that needs no .NET and starts in milliseconds. The same script behaves the same on all three platforms, down to how numbers are printed.
- **Everything else you need is built in.** `kscript make` scaffolds projects and files, `kscript test` runs your tests, `kscript check` lints for CI, `kscript fmt` tidies your files, and `kscript serve` runs your site.

## Scripts that read like what they do

Find everything over 1 MB in a folder, list it largest first, and offer to move it into an archive:

```kscript
import KScript.IO
import KScript.Terminal

$folder = $args[0] ?? @known_folder(downloads)
$big = @files($folder, pattern: '*', recursive)
  |> filter(fn(f) => $f.size > 1000000)
  |> sort(by: fn(f) => -$f.size)

for f in $big {
  echo "{ @bold($f.name) }  { ($f.size / 1000000)->round(digits: 1) } MB"
} else {
  echo "Nothing over 1 MB in {$folder}."
}

if $big->count() > 0 {
  confirm(into: ok) "Move them to an archive folder?"
  if $ok {
    for f in $big {
      @move($f, @join_path(base: $folder, ['archive', $f.name]))
    }
  }
}
```

You get real values (strings, numbers, lists, maps, dates, files), methods on all of them with `->`, pipes with `|>`, lambdas with `fn(x) => …`, `try`/`catch`, and functions you call like commands. Calling an API takes one line too:

```kscript
import KScript.Net
$repo = @api('https://api.github.com/repos/kylepantall/kscript')->check()->convert(from: json)
echo "{$repo.full_name} has {$repo.stargazers_count} stars"
```

Declare the shape of the data once and the response is checked and turned into records your editor knows the fields of. Every mismatch is reported at once, with its JSON path:

```kscript
type Repo {
  name: string
  stars: int from stargazers_count
  owner: string from owner.login
}
$repo = @api($url)->check()->convert(from: json, as: Repo)
echo "{$repo.name} by {$repo.owner} has {$repo.stars} stars"
```

## Web pages that react without JavaScript

`kscript serve` turns a folder of `.html` and `.md` files into a website. KScript elements go straight into the HTML and `{ }` works in text and attributes. Add `<live>` and the page becomes interactive:

```html
<live id="todos">
  <state name="todos" value="[]" />
  <state name="draft" value="''" />

  <form on-submit="add: $draft, to: $todos, set: $draft, to: ''">
    <input @bind($draft) placeholder="What needs doing?">
    <button>Add</button>
  </form>

  <ul>
    <for each="t" in="$todos"><li>{$t}</li></for>
    <else><li>Nothing yet.</li></else>
  </ul>
  <p>{ $todos->count() } to do</p>
</live>
```

That's a working to-do list. The state travels with the page and is signed so the browser can't change it, so the server keeps nothing between requests. `kscript serve` adds its own small runtime to the page. Layouts, component classes, Markdown pages with front matter, dynamic routes like `people/[id].html` and JSON endpoints are all built in. Values are HTML-escaped by default.

Use `kscript make component NoteCard --model Note --fields title` to give an existing model a component, or `kscript make model Note --component` to create both files. The page passes a row with `<note-card note="{$note}" />`. The class takes it with `construct({ note: Note })` and reads it as `$note` inside its `render()`. Add `--inject` to take the record from the route, or `--live` to generate an interactive block.

```sh
kscript serve "Example Sites/team"    # then open http://localhost:8080/demo
```

## Packages: import what you use

```kscript
import KScript.Math as math // then @math.sqrt(2)
import "lib/strings.kscript" // your own functions
```

| Package | What it gives you |
| --- | --- |
| `KScript.Core` | The language itself, always there: variables, loops, `match`, functions, errors, strings, lists, maps, JSON and dates |
| `KScript.Terminal` | Prompts, menus, confirmations, file pickers, colours |
| `KScript.IO` | Files, folders and paths |
| `KScript.Net` | Sends HTTP requests and downloads files |
| `KScript.Http` | Handles incoming requests with routes, controllers and middleware |
| `KScript.Math` | Maths, random numbers and statistics |
| `KScript.Markdown` | Markdown to HTML |
| `KScript.Web` | Renders pages with layouts, components and `<live>` blocks for `kscript serve` |
| `KScript.Test` | Tests for `kscript test` |
| `KScript.UI` | Native desktop windows, which `kscript compile` turns into Mac, Windows and Linux apps |
| `KScript.AI` | Language models: `@llm`, `@chat` and `llm`, with Claude |
| `KScript.Style` | Stylesheets written in KScript: themes from JSON, breakpoints, fluid sizes and colours |
| `KScript.Storage` | Settings, data, caches and logs in the right folders on macOS, Windows and Linux |
| `KScript.Cache` | A memory and file cache with time limits, and ETags and `Cache-Control` for routes |
| `KScript.Data` | Models with relations, a query builder whose conditions are lambdas, transactions, safe raw SQL, and migrations written from the models by `kscript db diff`, on SQLite, Postgres, MySQL and MariaDB |
| `KScript.Auth` | Accounts, passwords, passkeys, sessions, CSRF protection and API tokens. See [passkey sign-in](docs/auth.md#passkeys) and [model forms](docs/web.md#model-forms). |
| `KScript.Queue` | Background jobs: `job`, `->dispatch()`, retries with backoff, failed jobs, chains, and `kscript worker` to run them |
| `KScript.Mail` | Email with `@send_mail` over SMTP, to the log or to a fake, now or queued, and `@fake_mail()` for tests |
| `KScript.Document` | Papers, reports, letters and invoices with LaTeX maths, tables, figures and citations, saved as PDF, Word, LaTeX, Markdown or HTML |

If you use something without importing its package, the error and the editor both tell you which import to add. The editor can add it for you.

These native packages ship with KScript. Core operations such as `$text->trim()` work in every script. To share functions written in KScript itself, install a source library into your project.

```sh
kscript lib add isolink-connect
```

A bare name searches the `kylepantall/kscript` catalog, public repositories owned by `orimovo` and `waggr-gb`, and any repositories registered in your project. If several packages match, the CLI lists their qualified names so you can choose one. To select the Isolink SDK directly, run `kscript lib add waggr-gb/isolink-connect@isolink-connect`.

The installer prints the import path and records the publisher and exact commit in your project's `kscript.json`. Commit that file and run `kscript lib restore` on a fresh checkout. See the [installation guide for custom publishers and libraries](docs/projects.md#installing-source-libraries).

## Desktop apps, still just KScript

After `import KScript.UI`, a `Window { }` block opens a native window on macOS, Windows or Linux. It works like `<live>`: the variables hold the state, the rest is the layout, and the window is redrawn after every handler.

```kscript
import KScript.UI

Window(title: 'Counter', width: 320, height: 200) {
  $count = 0
  Text(size: 32) "{$count}"
  Button(variant: primary, on_click: $count += 1) "Add one"
}
```

```sh
kscript counter.kscript          # opens the window
kscript compile counter.kscript --target all   # Counter.app for Macs, Counter.exe for Windows, a Linux program
```

There is no Swift, C#, XAML or shell script to write, and the programs `kscript compile` builds run on computers without kscript. It works for terminal scripts and sites too, and keeps only the packages the script imports. [`samples/life-lab`](samples/life-lab) is Conway's Game of Life with one rules script shared by a terminal version, a web page and a desktop app.

## Tooling that comes with it

```sh
kscript make project my-app    # a web app and desktop app with a layout, a live page, scripts, tests and editor settings
kscript make project my-tool --bare   # just kscript.json, a script and a test
kscript make project shop --template api        # a JSON API: routes, a model, sign-in with tokens, caching and tests
kscript make project notes --template fullstack # pages that call their own API with @api(/api/notes)
kscript make project            # or answer a few questions
kscript serve                  # run it (--with-docs also serves the docs, with a page about your project)
kscript test                   # run the tests in tests/
kscript check                  # report problems in every script and page, for CI
kscript fmt                    # tidy every script and page (--check for CI)
kscript agents                 # AGENTS.md and compact docs for coding agents, made from your code
kscript watch                  # keep the agent docs (and other generated files) up to date as you code
kscript ide install            # add the extension to VS Code, Cursor, VSCodium or Windsurf
kscript compile --target all   # build programs for macOS, Windows and Linux that run without kscript
kscript update                 # get the latest release
kscript docs                   # open the docs in your browser, with examples you can run
```

The editor extension shows errors as you type and gives completion, hover docs, go to definition, rename, inlay hints for the types you didn't write, and notebook-style dividers between blocks. It reads the same package definitions as the interpreter, so the editor never disagrees with what runs. Neovim, Helix, Sublime Text and Emacs work through `kscript lsp`.

Tests are KScript too:

```kscript
test(name: 'greets by name') {
  expect(@greeting('Joan'), equals: 'Hello, Joan!')
}
```

## How it compares

| If you'd normally use | KScript gives you |
| --- | --- |
| Bash or PowerShell | One syntax on every OS, real lists and maps instead of string juggling, and errors caught before the script starts |
| Python or Node for small tools | Nothing to set up: no interpreter version, no `pip`, `venv` or `npm install`. One binary runs the script |
| PHP, Jinja or Liquid templates | The same language in templates and scripts, typed values, components, and live updates without writing JavaScript |
| React or Vue for a small interactive page | No bundler, no build, no client state to sync and no API to write. The handler runs where the data is |

**When KScript isn't the right fit (yet):** large applications that need a big library ecosystem, heavy number crunching, or rich client-side interactions that need to work offline. KScript is young, and it is aimed at the scripts, internal tools and small sites that usually end up spread across three languages.

## Get started

macOS and Linux:

```sh
curl -fsSL https://raw.githubusercontent.com/kylepantall/kscript/master/install.sh | sh
```

Windows (PowerShell):

```powershell
irm https://raw.githubusercontent.com/kylepantall/kscript/master/install.ps1 | iex
```

Then save the first example above as `hello.kscript`, run `kscript hello.kscript`, and run `kscript ide install` to set up your editor. [`samples/scripts/`](samples/scripts) and [`Example Sites/team`](Example%20Sites/team) have more to read and run, and [`samples/xml/`](samples/xml) has the same scripts in the XML form.

## Documentation

Run `kscript docs` to open the full documentation in your browser. It is built into kscript, so it works offline and always matches your version: the guides below, a reference for every package, element, command and method, search, light and dark themes, and an editable **Run** box on each example. While you work on a site, `kscript serve --with-docs` serves them next to it, with a page about your own project: its conventions, routes, and the functions and types its scripts declare. Every release's docs are also online at [kscript.orimovo.co.uk/docs](https://kscript.orimovo.co.uk/docs/).

- [Getting started](docs/getting-started.md): a ten-minute tour, with examples to run
- [Installing KScript](docs/install.md): installers, updating, manual downloads and editor setup
- [The language](docs/language.md): values, expressions, control flow, functions, errors, settings, logging, translations, language models and every package
- [Web pages and `<live>`](docs/web.md): `kscript serve`, layouts, components, routing and reactive blocks
- [Components](docs/components.md): reusable component classes, live actions, forms, streaming, navigation and client extensions
- [Stylesheets](docs/stylesheets.md): `.ks.css`, `.ks.scss` and `.ks.sass`, and `kscript css`
- [Routes, controllers and middleware](docs/http.md): KScript.Http route files, JSON APIs, views and middleware
- [Projects and generators](docs/projects.md): `kscript make project`, `kscript.json` and `kscript make`
- [Desktop apps](docs/desktop.md): `Window { }` and its elements, from `KScript.UI`
- [Programs](docs/compile.md): `kscript compile`, targets, icons and what a program holds
- [Testing](docs/testing.md): `kscript test` and every check
- [Debugging](docs/debugging.md): breakpoints, stepping and the Variables view in VS Code, with `kscript debug`
- [Timings](docs/timings.md): `kscript --timings` shows where a run's time goes, and saves traces for Perfetto and speedscope
- [Formatting](docs/formatting.md): `kscript fmt`, Format Document and the `format` settings
- [Coding agents](docs/agents.md): `kscript agents`, AGENTS.md, agent doc tags and `kscript check --output json`
- [Standards](docs/standards.md): shareable lint and format standards, `kscript:recommended` and `kscript check --print-config`
- [Error codes](docs/errors.md): what each `KS` code means and how to fix it
- [Language server](docs/language-server.md): how the editor features work, and the diagnostic codes
- [What changed](docs/upgrading.md): every spelling that was renamed or removed, with what to write now
- [Working on KScript](docs/contributing.md): building from source, the repository layout and CI
- [Roadmap](docs/roadmap.md): what's planned next, such as compiling KScript to TypeScript

KScript is open source and contributions are welcome. Start with [Working on KScript](docs/contributing.md).
