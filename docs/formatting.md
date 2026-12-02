# Formatting: kscript fmt

## Introduction

Code is easier to read when everyone lays it out the same way, and nobody should spend a review on spaces. `kscript fmt` tidies scripts (`.kscript` and `.ks.xml` files) and the `.html` pages that `kscript serve` runs. The editor uses the same formatter for **Format Document** and format on save, so the command line and every editor agree.

To get started, format the project you're in:

```sh
kscript fmt   # format every script and page in the current project
```

You may also name files and folders, or check without changing anything, which suits CI:

```sh
kscript fmt scripts/ index.html   # format these files and folders
kscript fmt --check               # change nothing; list unformatted files and exit 1 if there are any
```

A folder covers the same files as `kscript check`: scripts everywhere, and `.html` pages in folders that look like a site (`_layout.html`, `_components/`, `_layouts/` or `kscript.json`). Inside a project, `format.include` and `format.exclude` in `kscript.json` decide instead. Markdown pages are never reformatted, because their whitespace is part of the Markdown.

## What it changes

The formatter changes layout and separators, and keeps what the file does.

### .kscript files

- Blocks are indented by nesting, and so are the lines inside a `( )`, `[ ]` or `{ }` that spans several lines. A statement continued on the next line (after `+`, `,` or `=`, or before `|>` or `->`) goes one level further in.
- Each statement goes on its own line: a one-line block such as `for i in 1..3 { echo $i }` is opened up, and statements joined with `;` are split.
- `else`, `elif`, `catch` and `finally` go on the line of the `}` before them: `} else {`.
- Spacing inside a line: a space is added where one is missing after a comma or a colon (`add(1, 2)`, `{ a: 1 }`), around a statement's `=` and a `=>`, before a block's `{` and before a `//` comment at the end of a line. Spaces you wrote are kept, so `$total   = 1` and a comment lined up with the ones around it stay as they are, and so does the inside of a parameter list or an expression (`$b: int=2`, `$a+$b`).
- In a type, `|` is written without spaces: `int|uuid`, `status: draft|live`, `id|slug: int`. In a parameter list, the `|` that starts the next member of a one-of group (a `|` followed by `name:`) has a space on each side: `(as: draft|live | template: Template)`.
- A line that runs past `print_width` (80 columns unless you [set it](#settings)) is wrapped, as described in [Long lines](#long-lines).
- An enum's values go on one line, with commas, when they fit in `print_width`: `enum Size { small, medium, large }`. A longer enum gets one value per line, with no commas, the way a type holds one field per line. Values with a comment among them are left as written.
- Model options go one per line when the header is long or already split. Each option gets a comma, including the last one, so adding an option changes one line. A trailing comma before `)` on the same line is an error: it only goes after the last item of a list written one per line.
- Trailing spaces are removed, runs of blank lines shrink to `max_blank_lines` (and go entirely at the start and end of a block), and the file ends with exactly one newline.

```kscript
$x=[3 ,1,2]
for i in $x { echo $i }
if $x->count() > 2{
echo 'big'
}
else {
echo 'small'
}
```

becomes

```kscript
$x = [3, 1, 2]
for i in $x {
  echo $i
}
if $x->count() > 2 {
  echo 'big'
} else {
  echo 'small'
}
```

### Long lines

A line longer than `print_width` is broken where the code joins most loosely, one step at a time, until it fits, the way Prettier and dart format do. Each step is tried in this order:

1. **A one-line function's body** moves to the next line, after the `=>`.
2. **A chain** of `->` calls, or a pipe of `|>` steps, puts each call on its own line, one level in from where the chain starts. One call on a plain name (`$user->save(...)`) is left for its arguments to wrap, and a name no wider than an indent keeps its first call (`$s->trim()`).
3. **A call, array or map** puts one item per line.
4. **A lambda** that is a call's only argument breaks after its `=>`.
5. **A string** is broken between words, with a `\` at the end of the line so the break isn't part of it (the [`wrap_strings`](#turning-rules-off) rule).

A `//` or `///` comment that runs past `print_width` is broken between words, and the words that move down join the next comment line when it carries on the same paragraph. In a doc comment, the rest of a tag (`@param`) or a list item hangs under its text. `@example` code, ``` fences, tables, headings and words too long to fit (like links) are left alone, and a line is never broken just before a word that would start something new on its own line: a tag such as `@deprecated`, a list item or a heading.

```kscript
import KScript.IO
import KScript.Cache

/// The value kept under the key, or else what compute gives, kept for cache.ttl, which says how long.
fn cached(key: string, compute: fn) => @cache('memory', name: 'app')->remember($key, $compute, ttl: $config.cache.ttl ?? '5m')

fn adults(people: list) => $people->filter(fn(p) => $p.age >= 18)->sort(by: .name)->map(.name)->take(20)

$people = @read_json(./people.json)
$names = $people |> filter(fn(p) => $p.age > 18) |> map(.name->upper()) |> sort()
```

becomes

```kscript
import KScript.IO
import KScript.Cache

/// The value kept under the key, or else what compute gives, kept for
/// cache.ttl, which says how long.
fn cached(key: string, compute: fn) =>
  @cache('memory', name: 'app')
    ->remember($key, $compute, ttl: $config.cache.ttl ?? '5m')

fn adults(people: list) =>
  $people
    ->filter(fn(p) => $p.age >= 18)
    ->sort(by: .name)
    ->map(.name)
    ->take(20)

$people = @read_json(./people.json)
$names = $people
  |> filter(fn(p) => $p.age > 18)
  |> map(.name->upper())
  |> sort()
```

Lines are only broken, never joined, so a short line you split on purpose stays split. Set `print_width` in `kscript.json` (or your [standard](standards.md)) to choose the width, and turn any step off with the rules below.

Text in quotes, `/* */` comments and the arms of a match used as a value (`$label = match $n { 1 => 'one', _ => 'many' }`) are kept as they are, apart from the long-line wrapping above. The arms of a match statement are laid out as statements: each arm keeps its line (`1, 2 => echo "low"`), and an arm's `{ }` block is opened up like any other block. After formatting, `kscript fmt` reads the file again and checks that it is the same program, statement for statement; if it isn't, only the line layout (indentation) is tidied and `kscript fmt` prints a warning saying what the full rules would have changed, or, if even that would change the program, the file is left alone with an error. Either way, please report it.

HTML fences returned from a function declared as `Component` use the page formatter. This indents nested markup and wraps long tags, with the same whitespace rules as an HTML page. Fences used as string values keep their contents.

### XML scripts and pages

In XML scripts and pages:

- Elements are indented by how deeply they're nested, and each statement in a script goes on its own line.
- Start tags are tidied: one space between attributes, and `<let name="x"/>` becomes `<let name="x" />`. A tag with several attributes that would run past `print_width` gets one attribute per line, and so does a tag you already wrote that way.
- Trailing spaces are removed, runs of blank lines shrink to `max_blank_lines`, and the file ends with exactly one newline.

```xml
<kscript>
<let name="n" value="3"/>
    <for each="i" in="1..$n"><echo>$i</echo></for>
</kscript>
```

becomes

```xml
<kscript>
  <let name="n" value="3" />
  <for each="i" in="1..$n">
    <echo>$i</echo>
  </for>
</kscript>
```

## What it keeps

- **Text is never rewrapped.** Multi-line element text keeps its own layout and moves to the new indent as a block. That is safe because KScript removes the indentation that the lines of element text share, so `<echo>` prints the same thing.
- **Attribute values** are kept exactly as written, including values that span several lines.
- **Comments** are kept; a multi-line comment moves as a block.
- **Raw content** is kept exactly, trailing spaces included: CDATA sections, and in pages the content of `<pre>`, `<textarea>`, `<script>` and `<style>`. `<markdown>` keeps its trailing spaces (two spaces at the end of a line are a line break in Markdown). Add your own elements to `format.preserve`, or use the [ignore comments](#leaving-part-of-a-file-alone).
- **Pages render the same.** Inline elements written side by side (`<b>a</b><i>b</i>`) stay together. An inline tag can spread its attributes across lines while preserving the text and spaces around it, including in a row of links or in a sentence. Between elements, a line break only goes where there was already whitespace or next to a block-level element such as `<div>` or `<li>`. In script elements whose content is text, such as `<echo>`, no whitespace is added between child elements either.
- `<!doctype>`, `<?xml ?>`, a byte order mark and the file's line endings (unless `end_of_line` says otherwise) are kept.

A file with markup errors (an unclosed element, a stray `<`) is left alone: `kscript fmt` reports the first error and exits 1, and the editor makes no change. Fix the error, which `kscript check` and the editor also show, and format again.

## Settings

Put style settings under `"format"` in `kscript.json`. Every setting is optional:

```jsonc
{
  "format": {
    "indent": 2,              // spaces per level, or "tab"
    "tab_width": 2,            // with "indent": "tab", the columns a tab counts as
    "print_width": 80,         // the longest a line should be; longer lines are wrapped
    "max_blank_lines": 1,       // blank lines kept in a row
    "end_of_line": "auto",      // auto (keep each file's), lf or crlf
    "preserve": ["pre-like"], // elements whose content is kept exactly
    "rules": {},              // turn rules off, e.g. { "statement_per_line": false }; see below
    "enabled": true,          // false: no formatting anywhere in this project
    "include": ["**/*.kscript", "**/*.ks.xml", "**/*.html"],
    "exclude": ["_templates", "node_modules", ".git"]
  }
}
```

These settings can also come from a [standard](standards.md), so several projects can share one style: put them under `"format"` in a standard file and name it with `"standard"` in `kscript.json`. The default standard, `kscript:recommended`, writes out the values above. Anything `kscript.json` sets itself wins over its standard.

In the editor, the editor's own tab settings (`editor.tabSize`, `editor.insertSpaces`) are used for the indent when neither `kscript.json` nor its standard sets it. When a project or its standard sets `format.indent`, that wins, so everyone on the project gets the same result.

## Turning rules off

Each thing the formatter does is a rule you can turn off under `format.rules` (`true`/`false`, or `"on"`/`"off"`). Every rule is on unless you list it:

| Rule | What it does | When it's off |
| --- | --- | --- |
| `indent` | Indents elements by nesting. | Lines keep the indentation they have. |
| `statement_per_line` | Puts each statement (and block-level element) on its own line. | Line breaks only change where there already was whitespace, so one-liners like `<for ...><echo>$i</echo></for>` stay. |
| `tidy_tags` | One space between attributes, `<x />` for self-closing tags. | Start tags are kept exactly as written. |
| `wrap_attributes` | One attribute per line for long start tags, and for tags already written that way. | Tags are never wrapped or joined. |
| `trim_trailing_whitespace` | Removes spaces at the ends of lines of text. | They're kept. |
| `collapse_blank_lines` | Shrinks runs of blank lines to `max_blank_lines`. | Blank lines are kept. |
| `final_newline` | Ends the file with exactly one newline. | The file ends as it did. |
| `spacing` | `.kscript` files: adds a missing space after commas and colons, around `=` and `=>`, and before a block's `{`. | Spacing inside lines is kept. |
| `brace_style` | `.kscript` files: `} else {`, `} catch {` on one line. | `else` and `catch` stay on the line they're on. |
| `wrap_chains` | `.kscript` files: puts each call of a `->` chain or `\|>` pipe that runs past `print_width` on its own line. | Chains stay on one line. |
| `wrap_bodies` | `.kscript` files: moves a long one-line function's body (and a long lambda's, when it is a call's only argument) to the line after its `=>`. | Bodies stay on the `=>` line. |
| `wrap_comments` | `.kscript` files: breaks a `//` or `///` comment line that runs past `print_width` between words. | Comments stay as written. |
| `wrap_strings` | `.kscript` files: breaks a string that runs past `print_width` at a space, ending the line with `\` so the break isn't part of the string. | Long strings stay on one line. |

In `.kscript` files, `tidy_tags` does nothing, `wrap_attributes` lays out long calls, arrays, maps and model options, and `statement_per_line` opens up one-line blocks and splits `;`.

```jsonc
{
  "format": {
    "rules": { "statement_per_line": false, "wrap_attributes": false }
  }
}
```

`"enabled": false` turns formatting off for the whole project: `kscript fmt` skips its files and Format Document makes no changes. `format.exclude` leaves particular files and folders alone.

## Leaving part of a file alone

Comments switch the formatter off for part of a file:

```xml
<kscript>
  <!-- kscript-fmt: off -->
  <let name="grid" value="[
      [1, 0, 0],
      [0, 1, 0],
      [0, 0, 1] ]" />
  <!-- kscript-fmt: on -->

  <!-- kscript-fmt-ignore: kept on one line on purpose -->
  <for each="i" in="1..3"><echo>$i</echo></for>
</kscript>
```

- Everything from `<!-- kscript-fmt: off -->` to `<!-- kscript-fmt: on -->` is kept exactly. Without an `on`, it runs to the end of the element the comment is in (or the end of the file).
- `<!-- kscript-fmt-ignore -->` keeps the element (or comment) right after it exactly. Anything after `kscript-fmt-ignore` in the comment is yours, for saying why.
- Only the comment's own line is re-indented, so the region moves with the code around it.

In `.kscript` files the same comments are written with `//`. `// kscript-fmt: off` runs to `// kscript-fmt: on` or the end of the block it is in, and `// kscript-fmt-ignore` keeps the next statement, with any block it opens:

```kscript
// kscript-fmt-ignore: a grid reads better this way
$grid = [1, 0, 0,
        0, 1, 0,
        0, 0, 1]
```

## In the editor

The VS Code extension is the default formatter for KScript files, so **Format Document** (Shift+Alt+F, or Shift+Option+F on macOS) works straight away. To format on save, add these entries to your VS Code settings:

```json
{
  "[kscript]": { "editor.formatOnSave": true },
  "[kscript-code]": { "editor.formatOnSave": true }
}
```

VS Code has its own HTML formatter, which doesn't know about KScript elements or `{ }`. To use KScript's for pages, pick **KScript** when VS Code asks which formatter to use, or set it for a site's workspace:

```json
{
  "[html]": { "editor.defaultFormatter": "kylepantall.kscript" }
}
```

Other editors get formatting from `kscript lsp` (the LSP `textDocument/formatting` request). In CI, run `kscript fmt --check`.

## Project rules

The [built-in KScript style](../KScript.Language/Formatting/Styles/base.kscript) sets the defaults for the CLI and editor. Put `kscript.rules.kscript` beside `kscript.json`. The command line and editor both read it when checking or formatting project files.

```kscript kscript.rules.kscript
Style(indent_size: 4, print_width: 100)

Lint(
  code: 'KS9001',
  element: 'img',
  missing_attribute: 'alt',
  message: 'Give this image alternative text.',
)

Format(element: 'img', attributes: 'one_per_line')
Format(model: 'Attachments', options: 'one_per_line')
```

- `Style` overrides document-wide formatting defaults. It accepts `indent_size`, `use_tabs`, `print_width`, `max_blank_lines`, `end_of_line` and the switches listed under [Turning rules off](#turning-rules-off). Formatting starts with the built-in style, then applies editor indentation, project `Style` settings and explicit `format` settings in `kscript.json`, in that order.
- `Lint` checks an element for either `missing_attribute` or `forbidden_attribute`. Codes must be unique and use `KS9xxx`. The default severity is `warning`. Set `severity:` to `error`, `warning`, `info` or `hint`, or override it in `kscript.json` with `"lint": { "rules": { "KS9001": "error" } }`.
- `Format` sets the attribute layout of an HTML or XML tag to `one_per_line` or `inline`. It can also split a script model's options one per line and add a trailing comma. Use `'*'` for all tags or models. A named layout takes precedence over `'*'`.
- Use numbers or booleans for literal layout settings such as `print_width` or `use_tabs`. Quote literal text settings.

### Function rules

Use `fn(value) => ...` when the rule depends on the document. This rule trims a literal `alt` attribute. Interpolated attributes and event or binding expressions keep their original text.

```kscript kscript.rules.kscript
Format(
  element: 'img',
  attribute: 'alt',
  value: fn(text) => $text->trim(),
)
```

A layout function returns `'one_per_line'`, `'inline'` or `null` to use the normal layout. For example, this rule condenses an empty block to `Something(val1, val2) {}` and expands the arguments with trailing commas when the block has content.

```kscript kscript.rules.kscript
Format(
  statement: 'Something',
  arguments: fn(node) => $node.has_body_content ? 'one_per_line' : 'inline',
)
```

Use `attributes:` with an HTML or XML `element:` to choose its layout the same way. A node passed to a function has `name`, `kind`, `attributes` and `has_body_content`. A lint `check:` function can return its own message, `true` for the declaration's message, or `false` or `null` to skip the diagnostic.

```kscript kscript.rules.kscript
Lint(
  code: 'KS9002',
  element: 'img',
  check: fn(node) => $node.attributes->has('alt') ? null : 'An image needs alternative text.',
)
```

Functions run in a restricted expression context with access to their argument, comparisons, conditionals and text operations such as `trim()`, `upper()` and `starts_with()`. Project rule files use declarations and cannot import packages or call commands.
