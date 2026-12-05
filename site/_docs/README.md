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
`site/locales/`), by `kscript docs --translate`: `/docs/0.57.0/fr/` is the
French copy, and each page gets a language menu. The English pages send a reader who picked another
language on an Orimovo site (the `orimovo_lang` cookie, or `?lang=`) to their language.

The version picker keeps the reader's language: from `/docs/0.60.0/fr/guide/web` it goes to
`/docs/0.59.0/fr/guide/web`, or to that version's French home, or its English page, when the
version has no such page. `kscript docs --translate` adds the script for that to every page, since
a release's own `docs.js` only knows the English layout. A missing page is sent to its version's
not-found page by address (`/docs/0.60.0/fr/404.html`, in `deploy/server/nginx.conf`), because that
page's links are relative; the not-found page itself never redirects, so it can't loop.

Text is sent a paragraph, heading or table cell at a time, with its markup and code swapped for
numbered placeholders, so links, ids and code can't change; a paragraph whose placeholders don't
come back intact stays in English.

The translations live in `locales/` here, laid out as a KScript site's own translations are: a
folder per language, and in it a file per group of pages (`locales/de/guide-errors.json` holds the
text of `guide/errors.html` and the pages under `guide/errors/`). Text on pages of more than one
group, such as the nav, is in `shared.json`, and the search index's own text in `search.json`. Each
entry is keyed by the piece's language and English text, one a line, sorted, so a change is a small
diff. The tool puts each translation in its file; nobody arranges them by hand. Text the docs no
longer show stays in its file, for republishing an older release's docs. Publishing (`site.yml`)
only reads them; nothing calls a model's API.

## Translating the docs

CI's `Docs translations` job writes the docs with the pull request's build and fails while any
piece has no translation, listing a few of them. Whoever changes the English (usually the coding
agent writing the pull request) translates the new pieces in the same pull request:

1. `site/_tools/docs-translations.sh missing` builds kscript, writes the docs, and puts every
   piece with no translation yet in `docs-translations.todo.json` at the repository's root, by
   language, with notes on how to translate for that language.
2. Fill in each piece's `"t"`. In `"html"` pieces keep every placeholder (`<1>…</1>`, `<2/>`,
   `<c3/>`) exactly once: they stand for the markup and code, which never change. Code, names,
   paths and flags stay as they are. A piece with nothing to translate is copied as it is.
3. `site/_tools/docs-translations.sh import` checks each translation's placeholders, adds the good
   ones to their files in `locales/`, and lists any it refused. Fix those and import again, then
   commit `locales/`.

`site/_tools/docs-translations.sh check` runs the same check as CI. `KSCRIPT=...` runs a kscript you
already built instead of building this checkout.
