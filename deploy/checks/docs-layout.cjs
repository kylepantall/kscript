// Opens every page of a published copy of the docs in Chromium and checks the
// layout holds: the sidebar beside the page, nothing running past the page's
// column or the window, and no table too wide to read without scrolling. A stray closing tag in a page breaks exactly this, and
// no status code shows it.
//
//   node deploy/checks/docs-layout.cjs https://kscript.orimovo.co.uk/docs/0.56.0/
//
// site.yml runs it in Playwright's own image after publishing a release's
// docs. Anywhere else it needs the playwright package and its Chromium.
const { chromium } = require('playwright');

(async () => {
const root = new URL(process.argv[2] ?? 'https://kscript.orimovo.co.uk/docs/');
const searchScript = await (await fetch(new URL('assets/search.js', root))).text();
const entries = JSON.parse(searchScript.slice(searchScript.indexOf('['), searchScript.lastIndexOf(']') + 1));
const pages = [...new Set(entries.map(entry => entry.u.split('#')[0].split('?')[0]))].sort();

const browser = await chromium.launch();
const problems = [];
// A wide window and a laptop's: the page's column is narrowest at the second.
// Several tabs at once: one tab a page at a time took minutes for every page twice.
const jobs = [1600, 1100].flatMap(width => pages.map(path => ({ width, path })));
// The site allows a visitor 20 requests a second (deploy/server/nginx.conf) and answers 429 past that, to a page or
// to its stylesheet, which would look like a broken layout. So the tabs share one cache, page loads start 200ms
// apart, and a page that met a 429 anywhere is loaded again after a wait.
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
let nextStart = 0;
const turn = async () => {
  const wait = Math.max(0, nextStart - Date.now());
  nextStart = Date.now() + wait + 200;
  await sleep(wait);
};
const check = async (context, width) => {
  const page = await context.newPage();
  let limited = false;
  page.on('response', response => { if (response.status() === 429) limited = true; });
  for (let job; (job = jobs.find(j => j.width === width && !j.taken));) {
    job.taken = true;
    const path = job.path;
    const url = new URL(path, root).href;
    let response;
    for (let attempt = 1; ; attempt++) {
      await turn();
      limited = false;
      response = await page.goto(url, { waitUntil: 'load' });
      if (!limited || attempt === 8) break;
      nextStart = Date.now() + 3000 * attempt;
    }
    if (!response || response.status() !== 200 || limited) {
      problems.push(`${path}: answered ${limited ? 429 : response?.status()}`);
      continue;
    }
    const found = await page.evaluate(() => {
      const out = [];
      const box = element => element.getBoundingClientRect();
      const nav = document.querySelector('.layout > nav');
      const main = document.querySelector('.layout > main');
      const article = main?.querySelector('article');
      if (!nav || !main || !article) return ['the page has no sidebar, main column or article'];
      if (box(main).left < box(nav).right - 1) out.push('the main column overlaps the sidebar');
      // Everything after the article belongs inside it: a stray </div> moves it out to the edge.
      const layout = document.querySelector('.layout');
      for (const element of document.body.querySelectorAll('p, pre, table, h2, h3')) {
        if (!layout.contains(element) && !element.closest('header, footer')) {
          out.push(`"${element.textContent.trim().slice(0, 60)}" is outside the page's layout`);
          break;
        }
      }
      const column = box(article);
      for (const child of article.children) {
        const b = box(child);
        if (b.width === 0) continue;
        if (b.left < column.left - 1 || b.right > column.right + 1) {
          out.push(`"${child.textContent.trim().slice(0, 60)}" runs past the page's column`);
          break;
        }
      }
      // A table wider than the page scrolls sideways and clips its first column out of view.
      for (const table of article.querySelectorAll('.table')) {
        if (table.scrollWidth > table.clientWidth + 1) {
          out.push(`the table under "${table.previousElementSibling?.textContent.trim().slice(0, 50) ?? ''}" is ${table.scrollWidth - table.clientWidth}px too wide for the page`);
        }
      }
      if (document.documentElement.scrollWidth > window.innerWidth + 1) out.push('the page scrolls sideways');
      return out;
    });
    for (const problem of found) problems.push(`${path} at ${width}px: ${problem}`);
  }
  await page.close();
};
await Promise.all([1600, 1100].map(async width => {
  const context = await browser.newContext({ viewport: { width, height: 1000 } });
  await Promise.all(Array.from({ length: 4 }, () => check(context, width)));
}));
problems.sort();
await browser.close();

if (problems.length) {
  for (const problem of problems) console.log(`::error::${problem}`);
  console.log(`${problems.length} layout problems in ${pages.length} pages of ${root.href}`);
  process.exit(1);
}
console.log(`ok: ${pages.length} pages of ${root.href} keep their layout`);
})().catch(error => { console.log(`::error::${error.message}`); process.exit(1); });
