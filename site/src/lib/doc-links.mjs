// Links in docs/*.md are written for GitHub and `kscript docs`. On the site,
// `language.md#x` becomes /docs/language/#x, a link out of docs/ goes to the
// file on GitHub, and /reference/... (made live by `kscript docs` from the
// installed packages) is left as plain text.
import path from 'node:path';

const REPO = 'https://github.com/kylepantall/kscript/blob/master/';
// Contributors' working notes: kept in docs/ but not built into the site
// (see content.config.ts), so links to them go to GitHub.
export const notOnSite = ['builtin-api-gaps.md', 'language-test-plan.md'];

const visit = (node, fn, parent) => {
  fn(node, parent);
  for (const child of node.children ?? []) visit(child, fn, node);
};

export function docSlug(file) {
  return file.replace(/\\/g, '/').replace(/\.md$/, '');
}

export default function rehypeDocLinks() {
  return (tree, file) => {
    const source = file.path ?? file.history?.[0] ?? '';
    const docsRoot = source.replace(/\\/g, '/').split('/docs/').slice(0, -1).join('/docs/') + '/docs/';
    const here = path.posix.dirname(source.replace(/\\/g, '/'));
    visit(tree, (node, parent) => {
      if (node.type !== 'element' || node.tagName !== 'a') return;
      const href = node.properties?.href;
      if (typeof href !== 'string' || /^[a-z]+:|^#|^\/\//i.test(href)) return;
      if (href.startsWith('/reference')) {
        node.tagName = 'span';
        node.properties = { className: ['ref-link'] };
        return;
      }
      if (href.startsWith('/')) return;
      const [target, hash] = href.split('#');
      const abs = path.posix.normalize(path.posix.join(here, target));
      if (abs.startsWith(docsRoot) && abs.endsWith('.md') && !notOnSite.includes(abs.slice(docsRoot.length))) {
        node.properties.href = `/docs/${docSlug(abs.slice(docsRoot.length))}/${hash ? `#${hash}` : ''}`;
      } else {
        const repoRoot = docsRoot.replace(/docs\/$/, '');
        const rel = abs.startsWith(repoRoot) ? abs.slice(repoRoot.length) : target;
        node.properties.href = REPO + rel + (hash ? `#${hash}` : '');
      }
    });
  };
}
