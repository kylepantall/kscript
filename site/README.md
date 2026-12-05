# kscript.orimovo.co.uk

The KScript website, written in KScript and served by `kscript serve`.

```sh
kscript serve site          # then open the address it prints
kscript check site
```

- `index.html`, `download.html`, `releases.html` and `_404.html` are the pages,
  in `_layout.html`.
- `_components/` holds the logo, the code windows, the copy-a-command line and
  the install switcher, a live component that changes on the server.
- The code windows colour the examples, which are real files in `_examples/`,
  with `->highlight`, the same colours as the editor. `lib/releases.kscript`
  reads the published releases.
- The words are in `locales/<language>.json`: English (`en.json`) and nine
  translations (Spanish, Simplified Chinese, French, German, Brazilian
  Portuguese, Italian, Japanese, Russian and Korean). `/fr/download` is the download
  page in French, and an address without a prefix is always English.
  `lib/i18n.kscript` lists the languages for the header's switcher and the
  `hreflang` links. Each page starts by fixing its language from the address
  (`@page_language`), and sends a visitor whose `orimovo_lang` cookie names
  another language to that language's address (`@language_redirect`); `?lang=`
  in the address, which other Orimovo sites add to their links, moves any page
  to that language. The switcher and `?lang=` set that cookie on
  `orimovo.co.uk`, holding just the language (`pt`, `zh`), so the other Orimovo
  sites share the choice. A new string goes in `en.json` and every other file; a missing one
  shows in English. Code examples, release notes and the docs stay in English.
- `assets/site.ks.css` is the glass stylesheet, and `assets/docs-theme.ks.css`
  dresses the docs in it. Both read their colours from `_data/palette.json`.
  The fonts are Nunito Sans and JetBrains Mono (SIL Open Font License).

On the server (`deploy/server`), nginx sits in front: it serves every
release's files at `/v/<version>/` and every release's docs, written by
`kscript docs --export-to`, at `/docs/<version>/` (`/docs/` is the newest), and
passes everything else to this site. The download page reads
`_releases/index.json`, which is the server's `v/index.json` mounted in; without
it the site still works, it just names no version. `site.yml` builds and
deploys both images, and publishes each release's files and docs.

The releases page lists every release with its notes and downloads, from
`assets/releases.json`, which `.github/scripts/site-releases.sh` writes from
GitHub's releases when the site is deployed (it isn't in git). Run that script
first to see the page with releases on your computer. Downloads link to the
server's own copy under `/v/` when it has one.

## Made with KScript

Every site KScript serves shows a "Made with KScript" badge in its footer.
Its look is one file, `assets/badge/made-with-kscript.css`, and its art is the
logo's own strokes in `assets/art/`, so a change here reaches every site:
orimovo.co.uk, account.orimovo.co.uk and Outcoded load the stylesheet from
`https://kscript.orimovo.co.uk/assets/badge/made-with-kscript.css`. Each of
those sites keeps the same markup and only its own words:

```html
<link rel="stylesheet" href="https://kscript.orimovo.co.uk/assets/badge/made-with-kscript.css">

<a class="ks-made" href="https://kscript.orimovo.co.uk/"><span class="ks-mark" aria-hidden="true"><i
  class="ks-bs"></i><i class="ks-gt"></i><i class="ks-chev"></i><i class="ks-p"><i
  class="ks-sel"></i><i class="ks-sq"></i><i class="ks-cur"></i></i></span>Made with KScript</a>
```

Their content security policy allows `https://kscript.orimovo.co.uk` in
`style-src` and `img-src`. Keep the class names and the markup stable: a site
only picks up a change that fits the markup it already has. A site with a light mode adds the class `ks-made-adapts` to the link, and
the badge turns to light glass when the device asks for light; this site does.
Here, the badge is `_components/made-with-kscript.kscript`.
