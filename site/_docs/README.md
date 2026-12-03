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
