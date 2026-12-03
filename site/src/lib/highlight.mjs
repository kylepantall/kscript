// Highlights code outside Markdown (the home page's examples) with the same
// grammars and theme as the docs.
import { createHighlighter } from 'shiki';
import { kscriptLangs, kscriptTheme } from './shiki.mjs';

let highlighter;
export async function highlight(code, lang) {
  highlighter ??= await createHighlighter({ themes: [kscriptTheme], langs: kscriptLangs });
  return highlighter.codeToHtml(code.replace(/\n$/, ''), { lang, theme: 'kscript-glass' });
}
