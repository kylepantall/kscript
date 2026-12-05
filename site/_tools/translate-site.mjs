#!/usr/bin/env node
// Writes a folder of static HTML pages in other languages, from translations kept in a file.
//
//   node translate-site.mjs --in docs-out/0.57.0 --langs fr,de --cache locales
//
// Every language gets a full copy of the folder in <in>/<lang>/ (or <out>/<lang>/), with the
// words translated and everything else (code, links, ids, scripts) left as it was. Text is
// translated a block at a time (a paragraph, a heading, a table cell), and each block is kept in
// the cache by its English text, so a new version of the site only needs what changed.
//
// Nothing here calls a model. Whoever changes the English (an agent writing the pull request, as
// a rule) translates the new pieces and commits them with the change; CI runs --check, which
// fails while any piece has no translation:
//
//   --missing <file>   write the pieces with no translation yet, by language, to <file>, and stop
//   (fill in each piece's "t" with its translation)
//   --import <file>    check those translations and add them to the cache, and stop
//   --check            exit 1 if any piece has no translation, and say how to add them
//
// A translation is only taken if it keeps every placeholder (<1>…</1>, <2/>, <c3/>) of its piece
// exactly once, so links, ids and code can't change.
//
// Options:
//   --in <dir>            the English site
//   --out <dir>           where the <lang>/ copies go (default: --in)
//   --langs <a,b>         language codes, as the site writes them in its addresses (pt-BR, zh-CN)
//   --cache <dir|file>    the translations. A folder is laid out as a KScript site's locales are:
//                         <dir>/<lang>/<group>.json, where a group is the page's first two path parts
//                         (guide/errors.html and guide/errors/*.html share guide-errors.json), text
//                         on pages of more than one group is in shared.json and the search index's
//                         own text in search.json. A file holds every language in one map. Either
//                         way, one entry a line, sorted, so a change to it is a small diff.
//   --cache-from <file>   with a folder --cache: read this single-file cache too (to move to a folder)
//   --resave              write the cache back (into its groups) and stop
//   --cache-only          accepted for older callers; the cache is the only source anyway
//   --prune               with --import: drop translations the site no longer uses
//   --product <name>      the product, for the translator's notes in --missing (KScript, Isolink)
//   --keep <a,b>          words never to translate, besides the product name
//   --json-script <spec>  a script holding `window.X = [...]`, and the keys to translate in each
//                         entry: assets/search.js:t,s,d
//   --skip <a,b>          paths (from --in) to copy without translating
//   --lang-menu           put a language menu in each page's header (see LANG_MENU below)

import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { parse, TextNode, HTMLElement } from 'node-html-parser';

const args = (() => {
  const a = {};
  const argv = process.argv.slice(2);
  for (let i = 0; i < argv.length; i++) {
    const k = argv[i];
    if (!k.startsWith('--')) continue;
    const name = k.slice(2);
    const next = argv[i + 1];
    if (next === undefined || next.startsWith('--')) a[name] = true;
    else { a[name] = next; i++; }
  }
  return a;
})();

const list = (v) => (typeof v === 'string' ? v.split(',').map((s) => s.trim()).filter(Boolean) : []);
const IN = args.in;
const OUT = args.out ?? IN;
const LANGS = list(args.langs);
const CACHE = args.cache;
const PRODUCT = args.product ?? 'the product';
const KEEP = [PRODUCT, 'Orimovo', ...list(args.keep)];
const SKIP = new Set(list(args.skip));

const MISSING = typeof args.missing === 'string' ? args.missing : null;
const IMPORT = typeof args.import === 'string' ? args.import : null;
const CHECK = Boolean(args.check);
if (!IN || LANGS.length === 0) {
  console.error('usage: translate-site.mjs --in <dir> --langs <a,b> [--cache <file>] [--out <dir>]');
  process.exit(2);
}
// How each language is named to the translator, and how it addresses the reader.
const LANGUAGE = {
  es: 'Spanish (Spain), addressing the reader as tú',
  fr: 'French (France), addressing the reader as vous',
  de: 'German, addressing the reader as du',
  'pt-BR': 'Brazilian Portuguese, addressing the reader as você',
  pt: 'Brazilian Portuguese, addressing the reader as você',
  it: 'Italian, addressing the reader as tu',
  ru: 'Russian, addressing the reader as вы',
  ja: 'Japanese, in polite です/ます form',
  'zh-CN': 'Simplified Chinese',
  zh: 'Simplified Chinese',
  ko: 'Korean, in polite 해요체',
};
for (const l of LANGS) if (!LANGUAGE[l]) { console.error(`No description for language ${l}`); process.exit(2); }

// ---- Finding the words -------------------------------------------------------------------------

// Never translated, and never looked into.
const OPAQUE = new Set(['script', 'style', 'pre', 'code', 'kbd', 'samp', 'var', 'svg', 'math', 'template', 'textarea', 'noscript']);
// May sit inside a block of words that is translated as one piece.
const INLINE = new Set(['a', 'abbr', 'b', 'bdi', 'bdo', 'br', 'cite', 'code', 'data', 'del', 'dfn', 'em', 'i', 'img', 'ins', 'kbd', 'mark', 'q', 's', 'samp', 'small', 'span', 'strong', 'sub', 'sup', 'time', 'u', 'var', 'wbr']);
const ATTRS = ['title', 'alt', 'aria-label', 'placeholder'];
const META = new Set(['description', 'og:title', 'og:description', 'twitter:title', 'twitter:description']);

const tag = (n) => (n instanceof HTMLElement ? (n.rawTagName ?? '').toLowerCase() : '');
const isInline = (n) => n instanceof TextNode || (n instanceof HTMLElement && INLINE.has(tag(n)) && [...n.childNodes].every(isInline));
// Words a reader would read: letters outside code.
const wordsOf = (html) => html.replace(/<(code|kbd|samp|var)\b[^>]*>[\s\S]*?<\/\1>/gi, ' ').replace(/<[^>]+>/g, ' ').replace(/&[a-z]+;|&#\d+;/gi, ' ');
const hasWords = (html) => /\p{L}{2,}/u.test(wordsOf(html));

/** Each place in a page that holds words, with a setter to put the translation back. */
function units(root) {
  const found = [];
  const visit = (el) => {
    const name = tag(el);
    if (OPAQUE.has(name) || (el instanceof HTMLElement && el.classList?.contains('lang-menu'))) return;
    if (el instanceof HTMLElement) {
      for (const attr of ATTRS) {
        const v = el.getAttribute(attr);
        if (v && hasWords(v)) found.push({ kind: 'text', source: v, set: (t) => el.setAttribute(attr, t) });
      }
      if (name === 'meta') {
        const key = el.getAttribute('name') ?? el.getAttribute('property');
        const v = el.getAttribute('content');
        if (key && META.has(key) && v && hasWords(v)) found.push({ kind: 'text', source: v, set: (t) => el.setAttribute('content', t) });
      }
      if (name === 'title') {
        const v = el.text;
        if (hasWords(v)) found.push({ kind: 'text', source: v, set: (t) => el.set_content(escapeText(t)) });
        return;
      }
    }
    const kids = [...el.childNodes];
    // Runs of text and inline elements are translated as one piece; anything else is visited.
    let run = [];
    const flush = () => {
      if (run.length) {
        const nodes = run;
        const html = nodes.map((n) => n.toString()).join('');
        const lead = html.match(/^\s*/)[0];
        const tail = html.match(/\s*$/)[0];
        const core = html.slice(lead.length, html.length - tail.length);
        if (core && hasWords(core)) {
          found.push({
            kind: 'html',
            source: core,
            set: (t) => {
              const replacement = parse(lead + t + tail).childNodes;
              const parent = nodes[0].parentNode;
              const at = parent.childNodes.indexOf(nodes[0]);
              parent.childNodes.splice(at, nodes.length, ...replacement);
              for (const r of replacement) r.parentNode = parent;
            },
          });
        }
      }
      run = [];
    };
    for (const k of kids) {
      if (isInline(k)) run.push(k);
      else { flush(); if (k instanceof HTMLElement) visit(k); }
    }
    flush();
  };
  visit(root);
  return found;
}

const escapeText = (t) => t.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

// ---- Masking ---------------------------------------------------------------------------------
// The translator never sees markup or code: each tag becomes a numbered placeholder (<1>…</1>,
// <2/>), and code, with its tag, becomes <c3/>. A translation is put back only if it has every
// placeholder exactly once, so links, ids and code can't change.

const VOID = new Set(['br', 'wbr', 'img', 'hr', 'input', 'meta', 'link', 'source']);
function mask(html) {
  const saved = [];
  let out = html.replace(/<(code|kbd|samp|var)\b[^>]*>[\s\S]*?<\/\1>/gi, (m) => { saved.push(m); return `<c${saved.length}/>`; });
  const stack = [];
  out = out.replace(/<(\/?)([a-z][a-z0-9-]*)\b[^>]*?(\/?)>/gi, (m, close, name, self) => {
    if (/^c\d+$/.test(name)) return m;
    if (close) { const n = stack.pop(); return n === undefined ? m : `</${n}>`; }
    saved.push(m);
    const n = saved.length;
    if (self || VOID.has(name.toLowerCase())) return `<${n}/>`;
    stack.push(n);
    return `<${n}>`;
  });
  return { masked: out, saved };
}
function unmask(translation, source) {
  const { masked, saved } = mask(source);
  const want = (masked.match(/<\/?c?\d+\/?>/g) ?? []).sort().join();
  const got = (translation.match(/<\/?c?\d+\/?>/g) ?? []).sort().join();
  if (want !== got || /<(?!\/?c?\d+\/?>)/.test(translation.replace(/<[^>]*$/, ''))) return null;
  // Each numbered tag closes with the tag it opened.
  const names = saved.map((t) => (t.match(/^<([a-z][a-z0-9-]*)/i) ?? [])[1]);
  return translation
    .replace(/<c(\d+)\/>/g, (_, i) => saved[i - 1])
    .replace(/<(\d+)\/>/g, (_, i) => saved[i - 1])
    .replace(/<(\d+)>/g, (_, i) => saved[i - 1])
    .replace(/<\/(\d+)>/g, (_, i) => `</${names[i - 1]}>`);
}
const accept = (p, t) => {
  if (typeof t !== 'string' || t.trim() === '') return null;
  if (p.kind === 'text') return /[<>]/.test(t) && !/[<>]/.test(p.source) ? null : t;
  return unmask(t, p.source);
};

// ---- The cache ---------------------------------------------------------------------------------

// Keys hold the language, so one map holds every language whichever way the cache is stored.
const key = (lang, kind, source) => createHash('sha256').update(`${lang}\0${kind}\0${source}`).digest('base64url').slice(0, 22);
const FOLDER = Boolean(CACHE) && !CACHE.endsWith('.json');
const cache = {};
// Folder mode: the file each key was read from (<lang>/<group>), so text the docs no longer show
// stays where it was.
const from = new Map();
const readMap = (file) => JSON.parse(fs.readFileSync(file, 'utf8'));
if (FOLDER) {
  if (fs.existsSync(CACHE)) for (const lang of fs.readdirSync(CACHE).sort()) {
    const dir = path.join(CACHE, lang);
    if (!fs.statSync(dir).isDirectory()) continue;
    const walkJson = (rel) => fs.readdirSync(path.join(dir, rel), { withFileTypes: true }).flatMap((e) => {
      const r = path.posix.join(rel, e.name);
      return e.isDirectory() ? walkJson(r) : e.name.endsWith('.json') ? [r] : [];
    });
    for (const rel of walkJson('').sort()) for (const [k, v] of Object.entries(readMap(path.join(dir, rel)))) {
      cache[k] = v;
      from.set(k, `${lang}/${rel.slice(0, -5)}`);
    }
  }
  if (typeof args['cache-from'] === 'string') Object.assign(cache, readMap(args['cache-from']));
} else if (CACHE && fs.existsSync(CACHE)) Object.assign(cache, readMap(CACHE));
const writeMap = (file, entries) => {
  const lines = Object.keys(entries).sort().map((k) => `${JSON.stringify(k)}:${JSON.stringify(entries[k])}`);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, `{\n${lines.join(',\n')}\n}\n`);
};
// owner: key -> <lang>/<group>, for the pieces these docs show (set once they're found below).
const owner = new Map();
const saveCache = (entries) => {
  if (!FOLDER) { writeMap(CACHE, entries); return Object.keys(entries).length; }
  const files = new Map();
  const lost = [];
  for (const [k, v] of Object.entries(entries)) {
    const where = owner.get(k) ?? from.get(k);
    if (!where) { lost.push(k); continue; }
    if (!files.has(where)) files.set(where, {});
    files.get(where)[k] = v;
  }
  if (lost.length) console.log(`::warning::${lost.length} translations aren't on any page of these docs and had no file yet, so they were left out`);
  // Files that are left empty go, so a group a page no longer has doesn't linger.
  for (const old of new Set(from.values())) if (!files.has(old)) fs.rmSync(path.join(CACHE, `${old}.json`), { force: true });
  for (const [where, map] of files) writeMap(path.join(CACHE, `${where}.json`), map);
  return Object.keys(entries).length - lost.length;
};

// ---- For the translator ----------------------------------------------------------------------

const notes = (lang) => `Translate KScript's docs (${PRODUCT}, by Orimovo) from British English into ${LANGUAGE[lang]}. Fill in "t" for every piece.
- "html" pieces: keep every placeholder (<1>…</1>, <2/>, <c3/>) exactly once; move one only where the grammar needs the words in another order. Translate only the words.
- Never translate code, file names, paths, URLs, command line flags, settings names or keyboard keys. Keep these names in English: ${KEEP.join(', ')}.
- "text" pieces are plain text: answer in plain text.
- Write as a native technical writer would: short, plain sentences, the same tone as the English, the words a developer in that language actually uses. Don't add or leave out anything.
- A piece with nothing to translate (a name, a number, code) stays as it is.`;

const missingFor = (lang, all) => all.filter((p) => !(key(lang, p.kind, p.source) in cache));
const shown = (p) => (p.kind === 'html' ? mask(p.source).masked : p.source);

// ---- The pages ---------------------------------------------------------------------------------

const walk = (dir, rel = '') => fs.readdirSync(path.join(dir, rel), { withFileTypes: true }).flatMap((e) => {
  const r = path.posix.join(rel, e.name);
  if (rel === '' && LANGS.includes(e.name) && e.isDirectory()) return [];
  return e.isDirectory() ? walk(dir, r) : [r];
});
const files = walk(IN);
const pages = files.filter((f) => f.endsWith('.html') && !SKIP.has(f));

const [jsonFile, jsonKeys] = typeof args['json-script'] === 'string' ? args['json-script'].split(':') : [];
const readJsonScript = () => {
  const src = fs.readFileSync(path.join(IN, jsonFile), 'utf8');
  const m = src.match(/^([\s\S]*?=\s*)(\[[\s\S]*\])(\s*;?\s*)$/);
  return { head: m[1], data: JSON.parse(m[2]), tail: m[3] };
};

// LANG_MENU: the header's language switcher, as Orimovo's sites draw it (a <details class="lang-menu">
// whose .lang-panel lists this page in every language), added to the end of each page's <header>.
const NAMES = { en: 'English', es: 'Español', fr: 'Français', de: 'Deutsch', 'pt-BR': 'Português (Brasil)', pt: 'Português', it: 'Italiano', ru: 'Русский', ja: '日本語', 'zh-CN': '简体中文', zh: '中文', ko: '한국어' };
const LANG_LABEL = { en: 'Language', es: 'Idioma', fr: 'Langue', de: 'Sprache', 'pt-BR': 'Idioma', pt: 'Idioma', it: 'Lingua', ru: 'Язык', ja: '言語', 'zh-CN': '语言', zh: '语言', ko: '언어' };
const MACHINE = {
  en: 'Other languages are translated automatically from English.',
  es: 'Traducido automáticamente del inglés, que es la versión original.',
  fr: 'Traduit automatiquement de l’anglais, qui fait foi.',
  de: 'Automatisch aus dem Englischen übersetzt; das englische Original ist maßgeblich.',
  'pt-BR': 'Traduzido automaticamente do inglês, que é a versão original.',
  pt: 'Traduzido automaticamente do inglês, que é a versão original.',
  it: 'Tradotto automaticamente dall’inglese, che è la versione originale.',
  ru: 'Переведено автоматически с английского; оригинал на английском.',
  ja: '英語から自動翻訳されています。原文は英語です。',
  'zh-CN': '由英文自动翻译，以英文原文为准。',
  zh: '由英文自动翻译，以英文原文为准。',
  ko: '영어에서 자동 번역되었습니다. 원문은 영어입니다.',
};
function langMenu(file, current) {
  const depth = file.split('/').length - 1;
  const up = '../'.repeat(depth + (current === 'en' ? 0 : 1));
  const items = ['en', ...LANGS].map((l) => {
    const href = up + (l === 'en' ? '' : `${l}/`) + file;
    const cur = l === current ? ' aria-current="true"' : '';
    return `<li><a href="${href}" hreflang="${l}" lang="${l}" data-lang="${l}"${cur}>${NAMES[l] ?? l}</a></li>`;
  }).join('');
  const label = LANG_LABEL[current] ?? 'Language';
  return `<details class="lang-menu"><summary aria-label="${label}: ${NAMES[current] ?? current}">`
    + '<svg class="lang-globe" viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3Z"/></svg>'
    + `<span class="lang-code">${current.split('-')[0].toUpperCase()}</span>`
    + '<svg class="lang-chevron" viewBox="0 0 16 16" aria-hidden="true"><path d="m4 6 4 4 4-4"/></svg></summary>'
    + `<div class="lang-panel"><p class="lang-head">${label}</p><ul>${items}</ul><p class="lang-note">${MACHINE[current] ?? MACHINE.en}</p></div></details>`;
}
// On an English page: a visitor who chose another language on an Orimovo site (the orimovo_lang
// cookie, or ?lang= in the address) is taken to this page in that language. Picking English from
// the menu remembers English, so they can stay.
function langScript(file) {
  const depth = file.split('/').length - 1;
  const codes = JSON.stringify(Object.fromEntries(LANGS.map((l) => [l.split('-')[0].toLowerCase(), l])));
  return `<script>(function(){var c=${codes},q=new URLSearchParams(location.search).get('lang'),m=document.cookie.match(/(?:^|; )orimovo_lang=([^;]*)/),w=(q||(m&&decodeURIComponent(m[1]))||'').split('-')[0].toLowerCase(),l=c[w];if(l)location.replace('${'../'.repeat(depth)}'+l+'/${file}'+location.hash);})();</script>`;
}
const REMEMBER = `<script>document.addEventListener('click',function(e){var m=document.querySelector('.lang-menu');if(m&&m.open&&!m.contains(e.target))m.open=false;var a=e.target.closest&&e.target.closest('.lang-menu a[data-lang]');if(!a)return;var s=/(^|\\.)orimovo\\.co\\.uk$/.test(location.hostname)?'; domain=orimovo.co.uk':'';document.cookie='orimovo_lang='+a.dataset.lang.split('-')[0].toLowerCase()+'; path=/; max-age=31536000; SameSite=Lax'+s+(location.protocol==='https:'?'; Secure':'');});</script>`;

function addMenu(root, file, lang) {
  if (!args['lang-menu'] || root.querySelector('.lang-menu')) return;
  const header = root.querySelector('header');
  if (header) header.insertAdjacentHTML('beforeend', langMenu(file, lang));
  const head = root.querySelector('head');
  if (head && lang === 'en') head.insertAdjacentHTML('afterbegin', langScript(file));
  const body = root.querySelector('body');
  if (body) body.insertAdjacentHTML('beforeend', REMEMBER);
}

const read = (f) => parse(fs.readFileSync(path.join(IN, f), 'utf8'), { comment: true, blockTextElements: { script: true, style: true, pre: true, noscript: true, textarea: true } });

// Every language has the same English pieces, so they're found once and translated together.
// Each piece also notes the groups of pages it is on, for the folder cache's files.
const pieces = new Map();
const group = (f) => f.replace(/\.html$/, '').split('/').slice(0, 2).join('-');
const note = (kind, source, g) => {
  const id = `${kind}\0${source}`;
  const p = pieces.get(id) ?? { kind, source, groups: new Set() };
  if (g) p.groups.add(g);
  pieces.set(id, p);
};
for (const f of pages) for (const u of units(read(f))) note(u.kind, u.source, group(f));
if (jsonFile) {
  for (const entry of readJsonScript().data) for (const k of jsonKeys.split(',')) {
    const v = entry[k];
    if (typeof v === 'string' && hasWords(v)) note('text', v, null);
  }
}
const all = [...pieces.values()];
const groupOf = (p) => (p.groups.size === 0 ? 'search' : p.groups.size > 1 ? 'shared' : [...p.groups][0]);
for (const lang of LANGS) for (const p of all) owner.set(key(lang, p.kind, p.source), `${lang}/${groupOf(p)}`);

if (args.resave) {
  if (!CACHE) { console.error('--resave needs --cache'); process.exit(2); }
  console.log(`Wrote ${saveCache(cache)} translations to ${CACHE}.`);
  process.exit(0);
}
const gaps = Object.fromEntries(LANGS.map((lang) => [lang, missingFor(lang, all)]));
const total = Object.values(gaps).reduce((n, g) => n + g.length, 0);

if (MISSING) {
  const out = {};
  for (const lang of LANGS) if (gaps[lang].length) {
    out[lang] = { notes: notes(lang), pieces: gaps[lang].map((p) => ({ id: key(lang, p.kind, p.source), [p.kind]: shown(p), t: '' })) };
  }
  fs.writeFileSync(MISSING, JSON.stringify(out, null, 1) + '\n');
  for (const lang of LANGS) console.log(`${lang}: ${gaps[lang].length} of ${all.length} pieces to translate`);
  console.log(total ? `Wrote ${total} pieces to ${MISSING}: fill in each "t", then run --import ${MISSING}.` : 'Every piece is translated.');
  process.exit(0);
}

if (IMPORT) {
  if (!CACHE) { console.error('--import needs --cache'); process.exit(2); }
  const byId = new Map();
  for (const lang of LANGS) for (const p of all) byId.set(key(lang, p.kind, p.source), p);
  const given = JSON.parse(fs.readFileSync(IMPORT, 'utf8'));
  let added = 0;
  const rejected = [];
  for (const [lang, { pieces: list = [] } = {}] of Object.entries(given)) for (const entry of list) {
    if (!entry?.t) continue;
    const p = byId.get(entry.id);
    if (!p) { rejected.push(`${lang} ${entry.id}: no such piece in these docs (were they exported again since --missing?)`); continue; }
    const t = accept(p, entry.t);
    if (t === null) { rejected.push(`${lang} ${entry.id}: the placeholders don't match the English: ${shown(p).slice(0, 80)}`); continue; }
    cache[entry.id] = t;
    added++;
  }
  let kept = cache;
  if (args.prune) {
    const live = new Set(LANGS.flatMap((lang) => all.map((p) => key(lang, p.kind, p.source))));
    kept = Object.fromEntries(Object.entries(cache).filter(([k]) => live.has(k)));
  }
  saveCache(kept);
  for (const r of rejected) console.log(`::warning::${r}`);
  const left = LANGS.reduce((n, lang) => n + missingFor(lang, all).length, 0);
  console.log(`Added ${added} translations to ${CACHE}; ${rejected.length} rejected; ${left} pieces still to translate.`);
  process.exit(rejected.length ? 1 : 0);
}

if (CHECK) {
  for (const lang of LANGS) console.log(`${lang}: ${gaps[lang].length ? `${gaps[lang].length} of ${all.length} pieces have no translation` : 'every piece is translated'}`);
  if (!total) process.exit(0);
  const sample = LANGS.flatMap((lang) => gaps[lang].slice(0, 3).map((p) => `${lang}: ${shown(p).slice(0, 100)}`)).slice(0, 15);
  for (const line of sample) console.log(`  ${line}`);
  console.log(`::error::${total} pieces of the docs have no translation. Translate them in this pull request (site/_docs/README.md, "Translating the docs"): site/_tools/docs-translations.sh missing, fill in each "t", then site/_tools/docs-translations.sh import.`);
  process.exit(1);
}

for (const lang of LANGS) if (gaps[lang].length) console.log(`::warning::${lang}: ${gaps[lang].length} pieces have no translation, so they stay in English`);

for (const lang of LANGS) {
  const base = path.join(OUT, lang);
  for (const f of files) {
    const to = path.join(base, f);
    fs.mkdirSync(path.dirname(to), { recursive: true });
    if (!pages.includes(f)) fs.copyFileSync(path.join(IN, f), to);
  }
  for (const f of pages) {
    const root = read(f);
    for (const u of units(root)) {
      const k = key(lang, u.kind, u.source);
      if (k in cache) u.set(cache[k]);
    }
    root.querySelector('html')?.setAttribute('lang', lang);
    addMenu(root, f, lang);
    fs.writeFileSync(path.join(base, f), root.toString());
  }
  if (jsonFile) {
    const json = readJsonScript();
    for (const entry of json.data) for (const k of jsonKeys.split(',')) {
      const v = entry[k];
      const c = typeof v === 'string' ? cache[key(lang, 'text', v)] : undefined;
      if (c !== undefined) entry[k] = c;
    }
    fs.writeFileSync(path.join(base, jsonFile), json.head + JSON.stringify(json.data) + json.tail);
  }
}

// The English pages get the menu too.
if (args['lang-menu']) for (const f of pages) {
  const root = read(f);
  addMenu(root, f, 'en');
  fs.writeFileSync(path.join(IN, f), root.toString());
}
