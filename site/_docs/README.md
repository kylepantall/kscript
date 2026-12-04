# The website's docs

`export.json` shapes every release's docs on the website (`site.yml` passes it to
`kscript docs --export-to --config`). It makes them a published copy: no playground,
no "Edit this page on GitHub" links, the site's stylesheet and the version picker.
`kscript docs` on your computer is not affected.

To change what the website's docs show, add to `export.json`:

- `"hide": ["/guide/roadmap", "/reference/ai#cmd-chat"]` leaves pages or entries out.
- `"before": {"/guide/language": "language.md"}` adds Markdown under a page's title,
  `"after"` at its end, and `"pages"` replaces a page. The Markdown files go in this folder.
- Pictures go in `files/`, which is copied into each version's docs:
  `files/illustrations/flow.svg` is `![How a script runs](/illustrations/flow.svg)`.

The full list is in the install guide, under "Docs for your website". Releases from
before `--config` (0.55.0) are exported with the same look but without these.

## Translations

Every release's docs are published in the site's other languages too (one per file in
`site/locales/`), by `site/_tools/translate-site.mjs`: `/docs/0.57.0/fr/` is the
French copy, and each page gets a language menu. The English pages send a reader who picked another
language on an Orimovo site (the `orimovo_lang` cookie, or `?lang=`) to their language.

Text is sent a paragraph, heading or table cell at a time, with its markup and code swapped for
numbered placeholders, so links, ids and code can't change; a paragraph whose placeholders don't
come back intact stays in English.

The translations live in `translations.json` here, keyed by each piece's English text.
`translate-docs.yml` keeps it current: after each release, and when the translator or the
languages change, it sends only the pieces with no translation yet to Claude Haiku, prints what
that cost, and opens a pull request with the result that merges itself. Merging it publishes the
latest docs again. `site.yml` never calls Claude: it uses this file as it is.

It needs the `ANTHROPIC_API_KEY` secret. Without it the docs are published in English only. To try
it on a folder without sending anything, `TRANSLATE_FAKE=1` marks each translated piece with its
language instead, and `--dry-run` counts what would be sent.
