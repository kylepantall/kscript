// The home page's examples, taken from the README so they stay true to the
// language. Each one runs as shown.
export const hello = `import KScript.Terminal

input(into: name) "What's your name? "
echo "Hello, { $name->trim()->title() }!"`;

export const bigFiles = `import KScript.IO
import KScript.Terminal

$folder = $args[0] ?? @known_folder(downloads)
$big = @files($folder, pattern: '*', recursive)
  |> filter(fn(f) => $f.size > 1000000)
  |> sort(by: fn(f) => -$f.size)

for f in $big {
  echo "{ @bold($f.name) }  { ($f.size / 1000000)->round(digits: 1) } MB"
} else {
  echo "Nothing over 1 MB in {$folder}."
}`;

export const api = `import KScript.Net

type Repo {
  name: string
  stars: int from stargazers_count
  owner: string from owner.login
}

$url = 'https://api.github.com/repos/kylepantall/kscript'
$repo = @api($url)->check()->convert(from: json, as: Repo)
echo "{$repo.name} by {$repo.owner} has {$repo.stars} stars"`;

export const todos = `<live id="todos">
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
</live>`;

export const counter = `import KScript.UI

Window(title: 'Counter', width: 320, height: 200) {
  $count = 0
  Text(size: 32) "{$count}"
  Button(variant: primary, on_click: $count += 1) "Add one"
}`;

export const test = `test(name: 'greets by name') {
  expect(@greeting('Joan'), equals: 'Hello, Joan!')
}`;

export const tooling = [
  ['kscript make project my-app', 'A web and desktop app with a layout, a live page, scripts and tests'],
  ['kscript serve', 'Run your site on your computer'],
  ['kscript test', 'Run the tests in tests/'],
  ['kscript check', 'Report problems in every script and page, for CI'],
  ['kscript fmt', 'Tidy every script and page'],
  ['kscript compile --target all', 'Programs for macOS, Windows and Linux that run without kscript'],
  ['kscript ide install', 'Add the extension to VS Code, Cursor, VSCodium or Windsurf'],
  ['kscript docs', 'These docs, offline, with examples you can run'],
];

export const packages = [
  ['KScript.Terminal', 'Prompts, menus, confirmations, file pickers and colours'],
  ['KScript.IO', 'Files, folders and paths'],
  ['KScript.Net', 'HTTP requests and downloads'],
  ['KScript.Http', 'Routes, controllers and middleware'],
  ['KScript.Web', 'Pages, layouts, components and live blocks'],
  ['KScript.Data', 'Models, queries and migrations on SQLite, Postgres and MySQL'],
  ['KScript.Auth', 'Accounts, passwords, passkeys and sessions'],
  ['KScript.UI', 'Native desktop windows'],
  ['KScript.Document', 'PDF, Word and LaTeX papers, reports and invoices'],
  ['KScript.AI', 'Language models, with Claude'],
  ['KScript.Queue', 'Background jobs with retries'],
  ['KScript.Mail', 'Email over SMTP, queued or now'],
  ['KScript.Math', 'Maths, random numbers and statistics'],
  ['KScript.Markdown', 'Markdown to HTML'],
  ['KScript.Cache', 'Memory and file caches, and ETags'],
  ['KScript.Test', 'Tests for kscript test'],
];
