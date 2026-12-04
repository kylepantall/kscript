'use strict';

// Tokenizes .kscript (the brace-and-newline format) with its TextMate grammar and checks the scopes themes colour.
const test = require('node:test');
const assert = require('node:assert');
const fs = require('fs');
const path = require('path');
const textmate = require('vscode-textmate');
const oniguruma = require('vscode-oniguruma');

const grammarPath = path.resolve(__dirname, '../../syntaxes/kscript-code.tmLanguage.json');

let loaded;
function load() {
  loaded ??= (async () => {
    const wasm = fs.readFileSync(require.resolve('vscode-oniguruma/release/onig.wasm')).buffer;
    await oniguruma.loadWASM(wasm);
    const registry = new textmate.Registry({
      onigLib: Promise.resolve({ createOnigScanner: (p) => new oniguruma.OnigScanner(p), createOnigString: (s) => new oniguruma.OnigString(s) }),
      // Languages embedded in ``` blocks (source.sql, text.tex.latex, ...) come from VS Code itself: stand-ins here.
      loadGrammar: async (scope) => (scope === 'source.kscript-code'
        ? textmate.parseRawGrammar(fs.readFileSync(grammarPath, 'utf8'), grammarPath)
        : textmate.parseRawGrammar(JSON.stringify({ scopeName: scope, patterns: [] }), scope + '.json')),
    });
    return registry.loadGrammar('source.kscript-code');
  })();
  return loaded;
}

/** Every token as { text, scopes }. */
function tokenize(grammar, source) {
  const out = [];
  let stack = textmate.INITIAL;
  for (const line of source.split('\n')) {
    const r = grammar.tokenizeLine(line, stack);
    for (const t of r.tokens) out.push({ text: line.substring(t.startIndex, t.endIndex).trim(), scopes: t.scopes.join(' ') });
    stack = r.ruleStack;
  }
  return out;
}

const scopeOf = (tokens, text, nth = 0) => (tokens.filter((t) => t.text === text)[nth] || { scopes: '' }).scopes;

test('match arms: values, _ and when', async () => {
  const tokens = tokenize(await load(), [
    'match $n {',
    '  1, 2 => echo "low"',
    '  _ when $n > 9 and $ok => { echo "high" }',
    '  _ => echo "other"',
    '}',
    'if $n lt 3 { }',
  ].join('\n'));
  assert.match(scopeOf(tokens, 'match'), /keyword\.control\.flow\.kscript/);
  assert.match(scopeOf(tokens, '_'), /keyword\.control\.flow\.kscript/);
  assert.match(scopeOf(tokens, '_', 1), /keyword\.control\.flow\.kscript/);
  assert.match(scopeOf(tokens, 'when'), /keyword\.control\.flow\.kscript/);
  assert.match(scopeOf(tokens, '=>'), /storage\.type\.function\.arrow\.kscript/);
  assert.match(scopeOf(tokens, 'and'), /keyword\.operator\.word\.kscript/);
  // Comparisons are symbols in a .kscript file: the XML words aren't operators here.
  assert.doesNotMatch(tokens.filter((t) => t.text.includes('lt')).map((t) => t.scopes).join(' '), /keyword\.operator\.word/);
});

test('keywords, functions and calls', async () => {
  const tokens = tokenize(await load(), [
    'import KScript.IO',
    'fn double(x: int) => $x * 2',
    'for item at i in $list {',
    '  if $item > 2 { break } else { @double($item) }',
    '}',
    'throw Validation "Bad"',
  ].join('\n'));
  assert.match(scopeOf(tokens, 'import'), /keyword\.control\.import\.kscript/);
  assert.match(scopeOf(tokens, 'fn'), /storage\.type\.function\.kscript/);
  assert.match(scopeOf(tokens, 'double'), /entity\.name\.function\.kscript/);
  assert.match(scopeOf(tokens, '=>'), /storage\.type\.function\.arrow\.kscript/);
  for (const kw of ['for', 'at', 'in', 'if', 'break', 'else', 'throw']) {
    assert.match(scopeOf(tokens, kw), /keyword\.control\.flow\.kscript/, kw);
  }
  assert.match(scopeOf(tokens, '@double'), /entity\.name\.function\.kscript/);
  assert.match(scopeOf(tokens, '$item'), /variable\.other\.kscript/);
  assert.match(scopeOf(tokens, 'Validation'), /entity\.name\.type\.kscript/);
});

test('a length of time is one token', async () => {
  const tokens = tokenize(await load(), "wait(duration: 500ms)\nttl = 1h30m\nn = 30");
  assert.match(scopeOf(tokens, '500ms'), /constant\.numeric\.duration\.kscript/);
  assert.match(scopeOf(tokens, '1h30m'), /constant\.numeric\.duration\.kscript/);
  assert.doesNotMatch(scopeOf(tokens, '30'), /duration/);
});

test('assignment targets and constants', async () => {
  const tokens = tokenize(await load(), "$total = 0\n$count: int = $raw\n$total += 1\nconst $tax = 0.2\n$ok = $a == true");
  assert.match(scopeOf(tokens, '$total'), /variable\.other\.assignment\.kscript/);
  assert.match(scopeOf(tokens, '$total', 1), /variable\.other\.assignment\.kscript/);
  assert.match(scopeOf(tokens, '$count'), /variable\.other\.assignment\.kscript/);
  assert.match(scopeOf(tokens, '$tax'), /variable\.other\.constant\.kscript/);
  assert.match(scopeOf(tokens, '0.2'), /constant\.numeric\.kscript/);
  assert.match(scopeOf(tokens, 'true'), /constant\.language\.kscript/);
  assert.match(scopeOf(tokens, '=='), /keyword\.operator\.kscript/);
});

test('double quotes highlight expressions inside braces', async () => {
  const tokens = tokenize(await load(), "echo \"Hi $name, { $other } { @upper('x') } \\\" done\"\nx = $s->replace('a', 'b')");
  assert.match(scopeOf(tokens, 'echo'), /support\.function\.builtin\.kscript/);
  const bare = tokens.find(t => t.text.includes('$name'));
  assert.match(bare.scopes, /string\.quoted\.double\.kscript/);
  assert.doesNotMatch(bare.scopes, /variable\.other\.kscript/);
  assert.match(scopeOf(tokens, '$other'), /meta\.interpolation\.kscript .*variable\.other\.kscript/);
  assert.match(scopeOf(tokens, '@upper'), /meta\.interpolation\.kscript .*entity\.name\.function\.kscript/);
  assert.match(scopeOf(tokens, 'x'), /string\.quoted\.single\.kscript/);
  assert.match(scopeOf(tokens, '\\"'), /constant\.character\.escape\.kscript/);
  assert.match(scopeOf(tokens, 'replace'), /support\.function\.kscript/);
  assert.match(scopeOf(tokens, 'a'), /string\.quoted\.single\.kscript/);
});

test('negation and a negated method are highlighted inside interpolation', async () => {
  const tokens = tokenize(await load(), 'echo "{ ! null->!is_null() }"');
  assert.match(scopeOf(tokens, '!'), /keyword\.operator\.kscript/);
  assert.match(scopeOf(tokens, 'is_null'), /support\.function\.kscript/);
});

test('a quoted URL distinguishes code, properties, escaped braces and path text', async () => {
  const tokens = tokenize(await load(), [
    '$result = @join("{$config.passkeys.url}/{$kind}/finish")',
    '$nested = "before { @pick({ part: $kind }, \'a}b\')->trim() } after"',
    '$escaped = "{{literal}} {$kind}"',
    '$bare = "Contact user@example.com or see $config.passkeys.url and @format($kind)"',
    '$single = \'{$config.passkeys.url}/{$kind}/finish\'',
  ].join('\n'));
  for (const field of ['passkeys', 'url']) {
    assert.match(scopeOf(tokens, field), /meta\.embedded\.expression\.kscript .*variable\.other\.property/);
  }
  assert.match(scopeOf(tokens, '$config'), /meta\.embedded\.expression\.kscript .*variable\.other/);
  assert.match(scopeOf(tokens, '/finish'), /string\.quoted\.double\.kscript$/);
  assert.match(scopeOf(tokens, '@pick'), /meta\.embedded\.expression\.kscript .*entity\.name\.function/);
  assert.match(scopeOf(tokens, 'a}b'), /string\.quoted\.single/);
  assert.match(scopeOf(tokens, 'trim'), /meta\.embedded\.expression\.kscript .*support\.function/);
  assert.match(scopeOf(tokens, 'after'), /string\.quoted\.double\.kscript$/);
  for (const escaped of ['{{', '}}']) assert.match(scopeOf(tokens, escaped), /constant\.character\.escape/);
  assert.match(scopeOf(tokens, 'literal'), /string\.quoted\.double\.kscript$/);
  assert.ok(!tokens.some(t => t.text === '@format'));
  assert.ok(!tokens.some(t => t.text === '@example'));
  assert.match(scopeOf(tokens, '{$config.passkeys.url}/{$kind}/finish'), /string\.quoted\.single\.kscript$/);
});

test('elements and their attributes', async () => {
  const tokens = tokenize(await load(), 'Row(gap: 8, wrap) {\n  Button(variant: primary, on_click: "go()") "Play"\n  div {\n  }\n}');
  assert.match(scopeOf(tokens, 'Row'), /entity\.name\.tag\.kscript/);
  assert.match(scopeOf(tokens, 'gap'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'Button'), /entity\.name\.tag\.kscript/);
  assert.match(scopeOf(tokens, 'on_click'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'div'), /entity\.name\.tag\.kscript/);
  assert.match(scopeOf(tokens, 'Play'), /string\.quoted\.double\.kscript/);
});

test('comments and doc comments', async () => {
  const tokens = tokenize(await load(), '/// Greets someone.\n/// @param who The person.\n/// @returns Text.\n// plain\n/* block */\nfn greet(who) => $who');
  assert.match(scopeOf(tokens, '@param'), /comment\.line\.documentation\.kscript storage\.type\.class\.doc\.kscript/);
  assert.match(scopeOf(tokens, 'who'), /comment\.line\.documentation\.kscript variable\.parameter\.kscript/);
  assert.match(scopeOf(tokens, '@returns'), /storage\.type\.class\.doc\.kscript/);
  assert.match(scopeOf(tokens, 'plain'), /comment\.line\.double-slash\.kscript/);
  assert.match(scopeOf(tokens, 'block'), /comment\.block\.kscript/);

  const tags = tokenize(await load(), '/// Calls @greet for you.\n/// @arg $who The person.\n/// @argument times How often.\n/// @example\n///   @greet(\'a\')\n/// @pitfall Not for groups.\n/// @agent hide\nfn f(who, times) => $who');
  assert.match(scopeOf(tags, '@arg'), /storage\.type\.class\.doc\.kscript/);
  assert.match(scopeOf(tags, '$who'), /comment\.line\.documentation\.kscript variable\.parameter\.kscript/);
  assert.match(scopeOf(tags, '@argument'), /storage\.type\.class\.doc\.kscript/);
  assert.match(scopeOf(tags, 'times'), /variable\.parameter\.kscript/);
  assert.match(scopeOf(tags, '@pitfall'), /storage\.type\.class\.doc\.kscript/);
  assert.match(scopeOf(tags, '@agent'), /storage\.type\.class\.doc\.kscript/);
  assert.doesNotMatch(tags.filter((t) => t.text.includes('@greet')).map((t) => t.scopes).join(), /storage\.type/, 'a tag only counts at the start of a line');

  const more = tokenize(await load(), 'x = 1 /* inline */\ny = [\n  1, /* first */\n  2 // second\n]\n/*\n  multi\n  line\n*/\necho "after"');
  assert.match(scopeOf(more, 'inline'), /comment\.block\.kscript/);
  assert.match(scopeOf(more, 'first'), /comment\.block\.kscript/);
  assert.match(scopeOf(more, 'second'), /comment\.line\.double-slash\.kscript/);
  assert.match(scopeOf(more, 'line'), /comment\.block\.kscript/);
  assert.match(scopeOf(more, 'after'), /string\.quoted\.double\.kscript/);
});

test('types: with lists, annotations, rules and typed literals', async () => {
  const tokens = tokenize(await load(), [
    'type Username with [handle, Auditable] {',
    '  max: 16',
    '  pattern: /^@[a-z_]+$/i',
    '  validate: not $value.name->starts_with(\'_\'), "No leading _"',
    '  level: int',
    '}',
    'id: uuid(v: 4) = 3f2a8c1e-9b7d-4c2a-8e1f-0a9b8c7d6e5f',
    'e: email = joan@example.com',
    '$half = 10 / 2 / 5',
  ].join('\n'));
  assert.match(scopeOf(tokens, 'type'), /storage\.type\.kscript/);
  assert.match(scopeOf(tokens, 'Username'), /entity\.name\.type\.kscript/);
  assert.match(scopeOf(tokens, 'with'), /storage\.modifier\.kscript/);
  assert.match(scopeOf(tokens, 'handle'), /support\.type\.builtin\.kscript/);
  assert.match(scopeOf(tokens, 'Auditable'), /entity\.name\.type\.kscript/);
  assert.match(scopeOf(tokens, 'max'), /keyword\.other\.rule\.kscript/);
  assert.match(scopeOf(tokens, 'validate'), /keyword\.other\.rule\.kscript/);
  assert.match(scopeOf(tokens, '/^@[a-z_]+$/i'), /string\.regexp\.kscript/);
  assert.match(scopeOf(tokens, 'int'), /support\.type\.builtin\.kscript/);
  assert.doesNotMatch(scopeOf(tokens, 'level'), /keyword\.other\.rule/);
  assert.match(scopeOf(tokens, 'id'), /variable\.other\.assignment\.kscript/);
  assert.match(scopeOf(tokens, 'uuid'), /support\.type\.builtin\.kscript/);
  assert.match(scopeOf(tokens, '3f2a8c1e-9b7d-4c2a-8e1f-0a9b8c7d6e5f'), /constant\.other\.uuid\.kscript/);
  assert.match(scopeOf(tokens, 'email'), /support\.type\.builtin\.kscript/);
  assert.match(scopeOf(tokens, 'joan@example.com'), /string\.unquoted\.email\.kscript/);
  assert.ok(!tokens.some((t) => /string\.regexp/.test(t.scopes) && t.text.includes('2')), 'division is not a regex');
});

test('a file path is one value, and dots that start members or ranges are not paths', async () => {
  const grammar = await load();
  const tokens = tokenize(grammar, [
    '$lines = @read_lines(./data/input.txt)',
    '$rates = @read_json( ../shared/rates.json )',
    '$notes = @read_text(~/notes.md)',
    '$day = @read_text(./days/day{ $n }.txt)',
    '$here = ./',
    'for i in 0..2 {',
    '  echo .size',
    '}',
  ].join('\n'));
  for (const path of ['./data/input.txt', '../shared/rates.json', '~/notes.md', './']) {
    assert.match(scopeOf(tokens, path), /string\.unquoted\.path\.kscript/, path);
  }
  assert.ok(tokens.some((t) => /string\.unquoted\.path/.test(t.scopes) && t.text.startsWith('./days/day')), 'a filled-in path');
  assert.ok(!tokens.some((t) => /string\.unquoted\.path/.test(t.scopes) && (t.text.includes('size') || t.text.includes('0..2'))), 'members and ranges stay as they are');
});

test('every sample tokenizes without leaving a string or block open', async () => {
  const grammar = await load();
  const root = path.resolve(__dirname, '../../../../samples');
  const files = [...fs.readdirSync(path.join(root, 'scripts'), { recursive: true })]
    .filter((f) => f.endsWith('.kscript'))
    // The sad-path scripts are wrong on purpose: an unclosed string or block is the point.
    .filter((f) => !f.replace(/\\/g, '/').includes('tests/mistakes/sad-path/'))
    .map((f) => path.join(root, 'scripts', f));
  files.push(path.join(root, 'life-lab', 'desktop.kscript'));
  assert.ok(files.length > 3);
  for (const file of files) {
    let stack = textmate.INITIAL;
    for (const line of fs.readFileSync(file, 'utf8').split(/\r?\n/)) stack = grammar.tokenizeLine(line, stack).ruleStack;
    assert.strictEqual(stack.depth, 1, `${path.basename(file)} ends inside a rule`);
  }
});

test('a backslash at the end of a line joins a string to the next line', async () => {
  const tokens = tokenize(await load(), "echo \"Hello, \\\n    { $name }\"\n$x = 'abc \\\n  def'\n$y = 1");
  assert.match(scopeOf(tokens, '\\'), /string\.quoted\.double\.kscript constant\.character\.escape\.line-continuation\.kscript/);
  assert.match(scopeOf(tokens, '$name'), /meta\.embedded\.expression\.kscript .*variable\.other\.kscript/);
  assert.match(scopeOf(tokens, '\\', 1), /string\.quoted\.single\.kscript constant\.character\.escape\.line-continuation\.kscript/);
  assert.match(scopeOf(tokens, 'def'), /string\.quoted\.single\.kscript/);
  assert.match(scopeOf(tokens, '$y'), /variable\.other\.assignment\.kscript/);
});

test('``` blocks: text, a language or a <Type>, closed by a fence of their own', async () => {
  const tokens = tokenize(await load(), [
    'echo ```text',
    '  Hi $name',
    '  ```',
    '$query = ```sql',
    '  SELECT 1',
    '  ```',
    '$repo = ```<Repo>',
    '  { "a": 1 }',
    '  ```',
    'Math(id: x) ````latex',
    '  ```',
    '  \\frac{1}{2}',
    '  ````',
    '$z = 2',
  ].join('\n'));
  assert.match(scopeOf(tokens, '$name'), /string\.unquoted\.block\.kscript variable\.other\.kscript/);
  assert.match(scopeOf(tokens, 'sql'), /meta\.block\.fenced\.kscript entity\.name\.tag\.language\.kscript/);
  assert.match(scopeOf(tokens, 'SELECT 1'), /meta\.embedded\.block\.sql/);
  assert.match(scopeOf(tokens, '<Repo>'), /entity\.name\.type\.kscript/);
  assert.match(scopeOf(tokens, '\\frac{1}{2}'), /meta\.embedded\.block\.latex/);
  // Three backticks don't close a block opened with four.
  assert.match(scopeOf(tokens, '```', 6), /meta\.embedded\.block\.latex/);
  assert.match(scopeOf(tokens, '$z'), /variable\.other\.assignment\.kscript/);
});

test('fenced source uses the grammar of each tagged language', async () => {
  const tokens = tokenize(await load(), [
    '$guide = ```',
    '  # Title',
    '  ```',
    '$shell = ```ps1',
    '  Write-Output $name',
    '  ```',
    '$sample = ```kscript',
    '  $count = 1',
    '  ```',
    '$theme = ```ks.css',
    '  .card { color: red; }',
    '  ```',
    '$sass = ```scss',
    '  $accent: red;',
    '  ```',
    '$script = ```typescript',
    '  const amount = 1;',
    '  ```',
  ].join('\n'));
  assert.match(scopeOf(tokens, '# Title'), /meta\.embedded\.block\.markdown/);
  assert.match(scopeOf(tokens, 'Write-Output $name'), /meta\.embedded\.block\.powershell/);
  assert.match(scopeOf(tokens, '$count'), /meta\.embedded\.block\.kscript.*variable\.other\.assignment\.kscript/);
  assert.match(scopeOf(tokens, '.card { color: red; }'), /meta\.embedded\.block\.kscript-css/);
  assert.match(scopeOf(tokens, '$accent: red;'), /meta\.embedded\.block\.scss/);
  assert.match(scopeOf(tokens, 'const amount = 1;'), /meta\.embedded\.block\.typescript/);
});

test('only the operators the language has are coloured as operators', async () => {
  const tokens = tokenize(await load(), [
    '$count += 1',
    '$total = $total % 3',
    'if $a === $b and $c ?? $d { }',
    '$x = $list?.first',
    '$y = 2 ** 8',
    'if $a is $b { }',
    'count++',
    'total %= 3',
    '$done = yes',
  ].join('\n'));
  for (const op of ['+=', '%', '===', '??', '?.', '**', '%=']) assert.match(scopeOf(tokens, op), /keyword\.operator\.kscript/, op);
  assert.match(scopeOf(tokens, 'and'), /keyword\.operator\.word\.kscript/);
  // Not in the language (the parser reports them): never an operator, a word operator or a constant.
  // 'is' is the word of a match arm (case is ...), so it is coloured as a word, never as a symbol operator.
  assert.doesNotMatch(scopeOf(tokens, 'is'), /keyword\.operator\.kscript/);
  assert.ok(!tokens.some((t) => (t.text === '++' || t.text === '--') && /keyword\.operator/.test(t.scopes)));
  assert.doesNotMatch(scopeOf(tokens, 'yes'), /constant\.language/);
});

test('single quotes have no escapes; double quotes have only \\" and \\\\', async () => {
  const tokens = tokenize(await load(), "a = 'C:\\new\\table'\nb = \"tab\\t \\\\ \\\" end\"");
  assert.ok(!tokens.some((t) => /string\.quoted\.single\.kscript/.test(t.scopes) && /constant\.character\.escape/.test(t.scopes)), 'an escape in single quotes');
  const escapes = tokens.filter((t) => /string\.quoted\.double\.kscript/.test(t.scopes) && /constant\.character\.escape\.kscript/.test(t.scopes)).map((t) => t.text);
  assert.deepStrictEqual(escapes, ['\\\\', '\\"']);
});

test('casts highlight the type and preserve import aliases and named arguments', async () => {
  const tokens = tokenize(await load(), [
    'import "lib.kscript" as lib',
    '$items = $raw as Product[]',
    '$items = @json($raw, as: Product)',
  ].join('\n'));
  assert.match(scopeOf(tokens, 'as'), /keyword\.control\.import\.kscript/);
  assert.match(scopeOf(tokens, 'as', 1), /keyword\.operator\.word\.kscript/);
  assert.match(scopeOf(tokens, 'Product'), /entity\.name\.type\.kscript/);
  assert.doesNotMatch(scopeOf(tokens, 'as', 2), /keyword\.operator\.word\.kscript/);
});

test('a root path before a later quoted / is not a regex, so quotes and brackets stay paired', async () => {
  const lines = [
    "test(name: \"a cookie that isn't a guest id\") {",
    "  reply = @api(/, options: { headers: { Cookie: 'sb_guest=../../etc' } })",
    '  expect($reply.cookies.sb_guest->is_a(uuid), equals: true)',
    "  expect($reply->header('x-content-type-options'), equals: 'nosniff')",
    '}',
    "found = $text->find_all(/name=\"_token\" value=\"[^\"]+\"/)",
    "parts = $csv->split(/,/)",
  ];
  const tokens = tokenize(await load(), lines.join('\n'));
  assert.match(scopeOf(tokens, '/'), /string\.unquoted\.path\.kscript/);
  assert.match(scopeOf(tokens, 'headers'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'sb_guest=../../etc'), /string\.quoted\.single\.kscript/);
  // Every -> is the same operator, and no bracket after line 2 is swallowed by a string or regex.
  const arrows = tokens.filter((t) => t.text === '->');
  assert.strictEqual(arrows.length, 4);
  for (const a of arrows) assert.match(a.scopes, /keyword\.operator\.kscript$/);
  for (const t of tokens.filter((t) => /[(){}]/.test(t.text) && !/['"]/.test(t.text))) {
    assert.doesNotMatch(t.scopes, /string|regexp/, `bracket token ${JSON.stringify(t.text)} is inside ${t.scopes}`);
  }
  // Regexes that only look like paths still are regexes.
  assert.match(scopeOf(tokens, '/name="_token" value="[^"]+"/'), /string\.regexp\.kscript/);
  assert.match(scopeOf(tokens, '/,/'), /string\.regexp\.kscript/);
});

test('a call inside a statement call does not end the statement early', async () => {
  const tokens = tokenize(await load(), "expect($reply->header('content-type'), matches: '^image/png')");
  assert.match(scopeOf(tokens, ')', 1), /punctuation\.definition\.attributes\.end\.kscript/);
  assert.doesNotMatch(scopeOf(tokens, ')'), /punctuation\.definition\.attributes\.end/);
});

test('keys on their own line in a multi-line map and bare flag arguments are coloured like named arguments', async () => {
  const tokens = tokenize(await load(), [
    'Run {',
    "  @db('users')->insert({",
    '    id: $account.id,',
    '    created_at: "{ $account.created_at }"->to_date(),',
    '  })',
    '}',
    'AddField(',
    "  table: 'board_notes',",
    '  optional,',
    '  on_delete: cascade',
    ')',
  ].join('\n'));
  assert.match(scopeOf(tokens, 'id'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'created_at'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'optional'), /entity\.other\.attribute-name\.flag\.kscript/);
  assert.match(scopeOf(tokens, '$account'), /variable\.other\.kscript/);
  assert.match(scopeOf(tokens, '$account', 1), /meta\.interpolation\.kscript.*variable\.other\.kscript/);
  assert.doesNotMatch(scopeOf(tokens, 'cascade'), /attribute-name/);
});

test('variables have their own colour in every theme, a darker one in light themes', () => {
  const defaults = require('../../package.json').contributes.configurationDefaults;
  const semantic = defaults['editor.semanticTokenColorCustomizations'];
  for (const lang of ['kscript', 'kscript-code']) {
    assert.match(semantic.rules[`variable:${lang}`], /^#[0-9A-F]{6}$/i);
    assert.match(semantic['[*Light*]'].rules[`variable:${lang}`], /^#[0-9A-F]{6}$/i);
  }
  const textMate = defaults['editor.tokenColorCustomizations'];
  assert.ok(textMate.textMateRules.some((r) => r.scope.includes('variable.other.kscript')));
  assert.ok(textMate['[*Light*]'].textMateRules.some((r) => r.scope.includes('variable.other.kscript')));
});

test('named arguments, column types, flags, text and natives each get their own scope', async () => {
  const tokens = tokenize(await load(), [
    'test(name: "GET /api/health says the API is up") {',
    '  expect(@api(/api/health)->convert(from: json).ok, equals: true)',
    '}',
    'Field(name: \'id\', type: int, key, auto)',
    'Field(name: \'type\', type: string, default: \'application/octet-stream\')',
    'let $links = { docs: \'/docs\', v: "1.4.2", word: \'hello\', who: "ada@example.com" }',
  ].join('\n'));
  assert.match(scopeOf(tokens, 'name'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'equals'), /entity\.other\.attribute-name\.kscript/);
  assert.match(scopeOf(tokens, 'GET /api/health says the API is up'), /^source\.kscript-code string\.quoted\.double\.kscript$/);
  assert.match(scopeOf(tokens, '/api/health'), /string\.unquoted\.path\.kscript/);
  assert.match(scopeOf(tokens, 'int'), /support\.type\.builtin\.kscript/);
  assert.match(scopeOf(tokens, 'string'), /support\.type\.builtin\.kscript/);
  assert.match(scopeOf(tokens, 'key'), /entity\.other\.attribute-name\.flag\.kscript/);
  assert.match(scopeOf(tokens, 'auto'), /entity\.other\.attribute-name\.flag\.kscript/);
  for (const native of ['application/octet-stream', '/docs', '1.4.2', 'ada@example.com']) {
    assert.match(scopeOf(tokens, native), /string\.quoted\.(single|double)\.kscript constant\.other\.native\.kscript/, native);
  }
  assert.doesNotMatch(scopeOf(tokens, 'hello'), /native/);
  assert.doesNotMatch(scopeOf(tokens, 'type'), /support\.type/);
});

test('words in a list argument are values, not flags, and type: enum is a column type', async () => {
  const tokens = tokenize(await load(), [
    'Field(',
    "  name: 'color',",
    '  type: enum,',
    '  values: [yellow, pink, blue,',
    '    green, orange],',
    "  default: 'yellow'",
    ')',
    'Field(name: \'id\', type: int, key, auto)',
    'Index(columns: [owner, title])',
    'enum NoteColor { yellow, pink }',
  ].join('\n'));
  for (const word of ['yellow', 'pink', 'blue', 'green', 'orange', 'owner', 'title']) {
    assert.doesNotMatch(scopeOf(tokens, word), /flag/, word);
  }
  assert.match(scopeOf(tokens, 'enum'), /support\.type\.builtin\.kscript/);
  assert.doesNotMatch(scopeOf(tokens, 'enum', 1), /support\.type/);
  assert.match(scopeOf(tokens, 'key'), /entity\.other\.attribute-name\.flag\.kscript/);
  assert.match(scopeOf(tokens, 'auto'), /entity\.other\.attribute-name\.flag\.kscript/);
});
