// KScript's own TextMate grammars (the ones the VS Code extension ships), so
// code on the site is coloured exactly as it is in the editor.
import { readFileSync } from 'node:fs';
import path from 'node:path';

// Paths are from site/, where the build runs: this module is bundled, so its own URL moves.
const syntaxes = path.resolve(process.cwd(), '../editors/vscode/syntaxes');
const read = (file) => JSON.parse(readFileSync(path.join(syntaxes, file), 'utf8'));

// The languages KScript embeds (SQL in a query, HTML in a page...), loaded first
// so the KScript grammars can include them.
const embedded = (
  await Promise.all(
    ['html', 'css', 'scss', 'javascript', 'typescript', 'json', 'jsonc', 'powershell', 'sql', 'yaml', 'markdown', 'latex', 'xml', 'shellscript'].map(
      (lang) => import(`@shikijs/langs/${lang}`).then((m) => m.default),
    ),
  )
).flat();

export const kscriptLangs = [
  ...embedded,
  { ...read('kscript.tmLanguage.json'), name: 'kscript-xml', aliases: ['ks.xml', 'ksxml'] },
  { ...read('kscript-code.tmLanguage.json'), name: 'kscript-code', aliases: ['kscript', 'ks'] },
  { ...read('kscript-css.tmLanguage.json'), name: 'kscript-css' },
  { ...read('kscript-scss.tmLanguage.json'), name: 'kscript-scss' },
  { ...read('kscript-pages.injection.json'), name: 'kscript-pages-injection', injectTo: ['text.html.basic', 'text.html.derivative'] },
  { ...read('kscript-live-attributes.injection.json'), name: 'kscript-live-attributes-injection', injectTo: ['text.html.basic', 'text.html.derivative', 'source.kscript-code'] },
  { ...read('kscript-styles.injection.json'), name: 'kscript-styles-injection', injectTo: ['source.kscript-css', 'source.kscript-scss', 'source.kscript-code'] },
];

// The option B glass palette: violet and blue glass with cyan, mint and coral light.
const c = {
  ink: '#E8EEFF',
  muted: '#7F93BC',
  violet: '#C6A6FF',
  lilac: '#A98BFF',
  blue: '#8DB2FF',
  cyan: '#5FD4FF',
  mint: '#4FEBC8',
  coral: '#FF8D7A',
  amber: '#FFC27A',
};

export const kscriptTheme = {
  name: 'kscript-glass',
  type: 'dark',
  colors: { 'editor.background': '#00000000', 'editor.foreground': c.ink },
  settings: [
    { settings: { foreground: c.ink } },
    { scope: ['comment', 'punctuation.definition.comment'], settings: { foreground: c.muted, fontStyle: 'italic' } },
    { scope: ['string', 'string.quoted', 'markup.inline.raw', 'markup.raw'], settings: { foreground: c.mint } },
    { scope: ['constant.character.escape', 'string.regexp'], settings: { foreground: c.cyan } },
    { scope: ['constant.numeric', 'constant.language', 'constant.other', 'support.constant'], settings: { foreground: c.coral } },
    { scope: ['keyword', 'storage', 'storage.type', 'storage.modifier', 'keyword.control', 'keyword.other'], settings: { foreground: c.violet } },
    { scope: ['keyword.operator', 'punctuation.separator', 'punctuation.accessor'], settings: { foreground: c.lilac } },
    { scope: ['variable', 'variable.other', 'variable.parameter', 'support.variable'], settings: { foreground: c.blue } },
    { scope: ['entity.name.function', 'support.function', 'meta.function-call', 'entity.name.command'], settings: { foreground: c.cyan } },
    { scope: ['entity.name.type', 'entity.name.class', 'support.type', 'support.class', 'entity.name.namespace'], settings: { foreground: c.amber } },
    { scope: ['entity.name.tag', 'meta.tag punctuation.definition.tag'], settings: { foreground: c.blue } },
    { scope: ['entity.other.attribute-name'], settings: { foreground: c.violet } },
    { scope: ['punctuation.section.embedded', 'punctuation.definition.template-expression', 'punctuation.section.interpolation'], settings: { foreground: c.coral } },
    { scope: ['meta.object-literal.key', 'support.type.property-name', 'variable.other.property', 'variable.other.member'], settings: { foreground: c.ink } },
    { scope: ['markup.heading', 'entity.name.section'], settings: { foreground: c.violet, fontStyle: 'bold' } },
    { scope: ['invalid'], settings: { foreground: c.coral } },
  ],
};

// A fence's words after the language: `kscript wrong KS5005` marks code that
// shows a mistake, `kscript try` code that runs in `kscript docs`, and any
// other word is a file name.
export const fenceMeta = {
  name: 'kscript-fence-meta',
  pre(node) {
    const raw = (this.options.meta?.__raw ?? '').trim();
    const lang = this.options.lang;
    node.properties['data-lang'] = lang;
    if (!raw) return;
    const words = raw.split(/\s+/);
    if (words[0] === 'wrong') {
      node.properties['data-wrong'] = words[1] ?? '';
    } else if (words[0] !== 'try') {
      node.properties['data-file'] = words.join(' ');
    }
  },
};
