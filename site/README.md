# kscript.orimovo.co.uk

The KScript website: the home page, a download page, and every guide in [`docs/`](../docs) rendered as `/docs/<name>/`. Code is highlighted with the VS Code extension's own grammars from [`editors/vscode/syntaxes`](../editors/vscode/syntaxes), so it looks the same as in the editor.

```sh
cd site
npm ci
npm run dev      # http://localhost:4321
npm run build    # writes deploy/server/public
npm run check    # layout checks on the built site, in a browser (npx playwright install chromium first)
```

[`site.yml`](../.github/workflows/site.yml) builds it into the nginx image in [`deploy/server`](../deploy/server) and deploys on every push to `master` that touches `site/`, `docs/` or the grammars. Release files are served beside it at `/v/`. A guide added to `docs/` appears under "More" in the sidebar until it's given a place in [`src/data/docs-nav.ts`](src/data/docs-nav.ts).
