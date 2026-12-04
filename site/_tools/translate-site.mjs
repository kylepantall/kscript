#!/usr/bin/env node
// Translates a folder of static HTML pages into other languages with Claude.
//
//   node translate-site.mjs --in docs-out/0.57.0 --langs fr,de --cache translations.json
//
// Every language gets a full copy of the folder in <in>/<lang>/ (or <out>/<lang>/), with the
// words translated and everything else (code, links, ids, scripts) left as it was. Text is
// translated a block at a time (a paragraph, a heading, a table cell), and each block is kept in
// the cache by its English text, so a new version of the site only pays for what changed. A
// block that comes back with its markup changed is tried once more on its own, then left in
// English, so a translation can never break a page.
//
// Options:
//   --in <dir>            the English site
//   --out <dir>           where the <lang>/ copies go (default: --in)
//   --langs <a,b>         language codes, as the site writes them in its addresses (pt-BR, zh-CN)
//   --cache <file>        translations already made; read if it exists, written back with new ones
//                         (one entry a line, sorted, so a change to it is a small diff)
//   --cache-only          send nothing: use only the translations already in the cache
//   --product <name>      the product, for the translator's instructions (KScript, Isolink)
//   --keep <a,b>          words never to translate, besides the product name
//   --json-script <spec>  a script holding `window.X = [...]`, and the keys to translate in each
//                         entry: assets/search.js:t,s,d
//   --skip <a,b>          paths (from --in) to copy without translating
//   --lang-menu           put a language menu in each page's header (see LANG_MENU below)
//   --parallel <n>        requests at a time, across all languages (default 12)
//   --dry-run             count what would be sent; send nothing
//   --model <id>          default claude-haiku-5-5
//
// Needs ANTHROPIC_API_KEY unless --dry-run or --cache-only. Without a key it prints a notice and exits 0, so a
// site build without the secret still publishes its English pages.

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
const MODEL = args.model ?? 'claude-haiku-5-5';

// What the run cost, printed at the end. Per million tokens: input, output.
const PRICES = { 'claude-haiku-5-5': [0.1, 0.5] };
const usage = { in: 0, out: 0 };
function spent(u) {
  usage.in += (u.input_tokens ?? 0) + (u.cache_creation_input_tokens ?? 0) + (u.cache_read_input_tokens ?? 0);
  usage.out += u.output_tokens ?? 0;
}
process.on('exit', () => {
  if (!usage.in) return;
  const [i, o] = PRICES[MODEL] ?? [NaN, NaN];
  const cost = (usage.in * i + usage.out * o) / 1e6;
  console.log(`::notice::Claude (${MODEL}): ${usage.in} tokens in, ${usage.out} out${Number.isNaN(cost) ? '' : `, about $${cost.toFixed(2)}`}`);
});
const DRY = Boolean(args['dry-run']);
const CACHE_ONLY = Boolean(args['cache-only']);
if (!IN || LANGS.length === 0) {
  console.error('usage: translate-site.mjs --in <dir> --langs <a,b> [--cache <file>] [--out <dir>]');
  process.exit(2);
}
if (!DRY && !CACHE_ONLY && !process.env.ANTHROPIC_API_KEY && !process.env.TRANSLATE_FAKE) {
  console.log('::notice::No ANTHROPIC_API_KEY, so the pages are published in English only.');
  process.exit(0);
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

const key = (lang, kind, source) => createHash('sha256').update(`${lang}\0${kind}\0${source}`).digest('base64url').slice(0, 22);
const cache = CACHE && fs.existsSync(CACHE) ? JSON.parse(fs.readFileSync(CACHE, 'utf8')) : {};
const saveCache = (entries) => {
  const lines = Object.keys(entries).sort().map((k) => `${JSON.stringify(k)}:${JSON.stringify(entries[k])}`);
  fs.writeFileSync(CACHE, `{\n${lines.join(',\n')}\n}\n`);
};
const used = {};

// ---- Asking Claude -----------------------------------------------------------------------------

const system = (lang) => `You translate the website and documentation of ${PRODUCT}, a software product by Orimovo, from British English into ${LANGUAGE[lang]}.

You get a JSON array of pieces of one site. Return {"t": [...]} with exactly one translation per piece, in the same order.

- Pieces marked "html" are HTML. Keep every tag and every attribute exactly as it is, with the same values, except the words in title, alt and aria-label attributes, which you translate; otherwise translate only the words between tags. Move a tag only where the grammar of the target language needs the words in another order.
- Never translate or change what is inside <code>, <kbd>, <samp> or <var>, nor file names, paths, URLs, command line flags, settings names, keyboard keys or anything that looks like code.
- Keep these names in English: ${KEEP.join(', ')}.
- Pieces marked "text" are plain text: return plain text.
- Write as a native technical writer would: short, plain sentences, the same tone as the English, the words a developer in that language actually uses. Don't add or leave out information.
- If a piece has nothing to translate (a name, a number, code), return it unchanged.`;

// The cache is written as it grows, at most every 30 seconds, so a run that is stopped part way
// (a job time limit, say) keeps what it paid for and the next run starts from there.
let lastSave = Date.now();
const saveSoon = () => {
  if (!CACHE || DRY || Date.now() - lastSave < 30000) return;
  lastSave = Date.now();
  saveCache(cache);
};

// At most PARALLEL requests at a time, across every language.
const PARALLEL = Number(args.parallel ?? 12);
let running = 0;
const waiting = [];
const slot = async () => { if (running >= PARALLEL) await new Promise((r) => waiting.push(r)); running++; };
const free = () => { running--; waiting.shift()?.(); };

let client;
async function ask(lang, pieces) {
  await slot();
  try { return await request(lang, pieces); } finally { free(); }
}
async function request(lang, pieces) {
  // TRANSLATE_FAKE=1: no requests; each piece comes back marked with the language, to test a site.
  if (process.env.TRANSLATE_FAKE) return pieces.map((p) => `[${lang}] ` + (p.kind === 'html' ? mask(p.source).masked : p.source));
  if (!client) {
    const { default: Anthropic } = await import('@anthropic-ai/sdk');
    client = new Anthropic();
  }
  // On a policy decline the API runs the same request on a fallback model, chosen by the decline.
  const response = await client.beta.messages.create({
    model: MODEL,
    betas: ['server-side-fallback-2026-07-01'],
    fallbacks: 'default',
    max_tokens: 16000,
    // No thinking: translation doesn't need it, and it was most of the output tokens.
    thinking: { type: 'disabled' },
    output_config: {
      effort: 'low',
      format: {
        type: 'json_schema',
        schema: { type: 'object', properties: { t: { type: 'array', items: { type: 'string' } } }, required: ['t'], additionalProperties: false },
      },
    },
    system: [{ type: 'text', text: system(lang), cache_control: { type: 'ephemeral' } }],
    messages: [{ role: 'user', content: JSON.stringify(pieces.map((p) => ({ [p.kind]: p.kind === 'html' ? mask(p.source).masked : p.source }))) }],
  });
  spent(response.usage);
  if (response.stop_reason !== 'end_turn') throw new Error(`stopped: ${response.stop_reason}`);
  const text = response.content.filter((b) => b.type === 'text').map((b) => b.text).join('');
  const out = JSON.parse(text).t;
  if (!Array.isArray(out) || out.length !== pieces.length) throw new Error(`asked for ${pieces.length}, got ${out?.length}`);
  return out;
}

async function translateAll(lang, pieces) {
  const missing = pieces.filter((p) => !(key(lang, p.kind, p.source) in cache));
  const sent = (p) => (p.kind === 'html' ? mask(p.source).masked : p.source).length;
  const batches = [];
  let batch = [];
  let size = 0;
  for (const p of missing) {
    if (batch.length && (size + sent(p) > 8000 || batch.length >= 60)) { batches.push(batch); batch = []; size = 0; }
    batch.push(p); size += sent(p);
  }
  if (batch.length) batches.push(batch);
  const chars = missing.reduce((n, p) => n + sent(p), 0);
  console.log(`${lang}: ${pieces.length} pieces, ${pieces.length - missing.length} from the cache, ${missing.length} to translate (${chars} characters, ${batches.length} requests)`);
  if (DRY || CACHE_ONLY) return;

  let failed = 0;
  const keep = (p, t) => { cache[key(lang, p.kind, p.source)] = t; saveSoon(); };
  // A batch's failures are asked again one at a time, and a single piece up to 3 times.
  const one = async (b, tries = 1) => {
    let out;
    try { out = await ask(lang, b); } catch (e) { out = null; if (b.length === 1 && tries === 3) console.log(`::warning::${lang}: ${e.message}`); }
    const retry = [];
    b.forEach((p, i) => { const t = out ? accept(p, out[i]) : null; if (t === null) retry.push(p); else keep(p, t); });
    if (b.length === 1) { if (retry.length && tries < 3) return one(b, tries + 1); if (retry.length) failed++; return; }
    for (const p of retry) await one([p]);
  };
  const queue = batches;
  await Promise.all(queue.map(one));
  if (failed) console.log(`::warning::${lang}: ${failed} pieces stay in English (their markup didn't survive translation)`);
}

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
const pieces = new Map();
for (const f of pages) for (const u of units(read(f))) pieces.set(`${u.kind}\0${u.source}`, { kind: u.kind, source: u.source });
if (jsonFile) {
  for (const entry of readJsonScript().data) for (const k of jsonKeys.split(',')) {
    const v = entry[k];
    if (typeof v === 'string' && hasWords(v)) pieces.set(`text\0${v}`, { kind: 'text', source: v });
  }
}
await Promise.all(LANGS.map((lang) => translateAll(lang, [...pieces.values()])));
if (CACHE && !DRY && !CACHE_ONLY) saveCache(cache);

if (!DRY) for (const lang of LANGS) {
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
      if (k in cache) { used[k] = cache[k]; u.set(cache[k]); }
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
      if (c !== undefined) { used[key(lang, 'text', v)] = c; entry[k] = c; }
    }
    fs.writeFileSync(path.join(base, jsonFile), json.head + JSON.stringify(json.data) + json.tail);
  }
}

// The English pages get the menu too.
if (!DRY && args['lang-menu']) for (const f of pages) {
  const root = read(f);
  addMenu(root, f, 'en');
  fs.writeFileSync(path.join(IN, f), root.toString());
}

// Only what this site still uses is kept, so the cache doesn't grow forever.
if (!DRY && !CACHE_ONLY && CACHE) saveCache(used);
