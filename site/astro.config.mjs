import { defineConfig } from 'astro/config';
import { kscriptLangs, kscriptTheme, fenceMeta } from './src/lib/shiki.mjs';
import rehypeDocLinks from './src/lib/doc-links.mjs';

// kscript.orimovo.co.uk. The build goes straight into deploy/server/public,
// which the release site's nginx image serves beside /v/.
export default defineConfig({
  site: 'https://kscript.orimovo.co.uk',
  outDir: '../deploy/server/public',
  trailingSlash: 'always',
  build: { format: 'directory' },
  markdown: {
    shikiConfig: {
      theme: kscriptTheme,
      langs: kscriptLangs,
      langAlias: { jsonc: 'json', 'ks.css': 'kscript-css' },
      transformers: [fenceMeta],
    },
    rehypePlugins: [rehypeDocLinks],
  },
});
