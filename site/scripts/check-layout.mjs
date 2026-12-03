// Layout checks on the built website (deploy/server/public), in a real browser:
// the docs sidebar's selected page must sit wholly inside the sidebar, so its
// highlight keeps both rounded ends. The sidebar scrolls, and anything that
// sticks out of a scrolling box is cut off.
//
//   npm run build && npm run check
import { chromium } from 'playwright';
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../deploy/server/public/', import.meta.url));
const types = { '.html': 'text/html', '.css': 'text/css', '.js': 'text/javascript', '.svg': 'image/svg+xml', '.woff2': 'font/woff2', '.png': 'image/png' };

const server = createServer(async (req, res) => {
  let path = normalize(decodeURIComponent(new URL(req.url, 'http://x').pathname)).replace(/^(\.\.[/\\])+/, '');
  let file = join(root, path);
  try { if ((await stat(file)).isDirectory()) file = join(file, 'index.html'); } catch { }
  try {
    const body = await readFile(file);
    res.writeHead(200, { 'content-type': types[extname(file)] ?? 'application/octet-stream' }).end(body);
  } catch {
    res.writeHead(404).end();
  }
});
await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
const base = `http://127.0.0.1:${server.address().port}`;

const pages = ['/docs/getting-started/', '/docs/language/', '/docs/types/'];
const widths = [1440, 1100];
const problems = [];
const browser = await chromium.launch();
try {
  for (const width of widths) {
    const page = await browser.newPage({ viewport: { width, height: 900 } });
    for (const path of pages) {
      await page.goto(base + path);
      const found = await page.evaluate(() => {
        const link = document.querySelector('.docs-group a[aria-current="page"]');
        if (!link) return null;
        link.scrollIntoView({ block: 'center' });
        const side = link.closest('.docs-side');
        const a = link.getBoundingClientRect(), s = side.getBoundingClientRect();
        // The inside of the scroll box: its border box less the scrollbar.
        const inner = s.left + side.clientLeft + side.clientWidth;
        return { left: a.left, right: a.right, sideLeft: s.left + side.clientLeft, sideRight: inner };
      });
      if (!found) { problems.push(`${path} at ${width}px: no selected page in the sidebar`); continue; }
      if (found.left < found.sideLeft - 0.5 || found.right > found.sideRight + 0.5)
        problems.push(`${path} at ${width}px: the selected page (${found.left}-${found.right}) sticks out of the sidebar (${found.sideLeft}-${found.sideRight}), so its highlight is cut off`);
    }
    await page.close();
  }
} finally {
  await browser.close();
  server.close();
}

if (problems.length) {
  console.error(problems.join('\n'));
  process.exit(1);
}
console.log(`Layout checks passed (${pages.length} pages at ${widths.join(' and ')}px).`);
