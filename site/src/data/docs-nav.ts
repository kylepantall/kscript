// The docs sidebar. A page in docs/ that isn't listed here still gets built,
// and appears under "More" until it's given a place.
export interface NavGroup {
  title: string;
  pages: { id: string; label: string }[];
}

export const docsNav: NavGroup[] = [
  {
    title: 'Start here',
    pages: [
      { id: 'getting-started', label: 'Getting started' },
      { id: 'install', label: 'Install' },
      { id: 'code-format', label: 'The .kscript format' },
      { id: 'projects', label: 'Projects and generators' },
      { id: 'upgrading', label: 'What changed' },
    ],
  },
  {
    title: 'Language',
    pages: [
      { id: 'language', label: 'The language' },
      { id: 'types', label: 'Types and validation' },
      { id: 'methods/string', label: 'Text' },
      { id: 'methods/number', label: 'Numbers' },
      { id: 'methods/list', label: 'Lists' },
      { id: 'methods/map', label: 'Maps' },
      { id: 'errors', label: 'Error codes' },
    ],
  },
  {
    title: 'Websites',
    pages: [
      { id: 'web', label: 'Web pages' },
      { id: 'components', label: 'Components' },
      { id: 'http', label: 'Routes and controllers' },
      { id: 'stylesheets', label: 'Stylesheets' },
      { id: 'auth', label: 'Sign-in' },
      { id: 'data', label: 'Databases' },
      { id: 'cache', label: 'Caching' },
      { id: 'queues', label: 'Queues and jobs' },
      { id: 'mail', label: 'Mail' },
      { id: 'scheduling', label: 'Scheduling' },
    ],
  },
  {
    title: 'Apps and documents',
    pages: [
      { id: 'desktop', label: 'Desktop apps' },
      { id: 'compile', label: 'Programs' },
      { id: 'documents', label: 'Documents' },
      { id: 'storage', label: 'App folders' },
    ],
  },
  {
    title: 'Tools',
    pages: [
      { id: 'testing', label: 'Testing' },
      { id: 'debugging', label: 'Debugging' },
      { id: 'formatting', label: 'Formatting' },
      { id: 'standards', label: 'Standards' },
      { id: 'language-server', label: 'Editors' },
      { id: 'agents', label: 'Coding agents' },
      { id: 'mcp', label: 'AI assistants (MCP)' },
    ],
  },
  {
    title: 'Project',
    pages: [
      { id: 'contributing', label: 'Working on KScript' },
      { id: 'roadmap', label: 'Roadmap' },
    ],
  },
];

export function navWith(ids: string[]): NavGroup[] {
  const listed = new Set(docsNav.flatMap((g) => g.pages.map((p) => p.id)));
  const groups = docsNav
    .map((g) => ({ ...g, pages: g.pages.filter((p) => ids.includes(p.id)) }))
    .filter((g) => g.pages.length);
  const rest = ids.filter((id) => !listed.has(id)).sort();
  if (rest.length) groups.push({ title: 'More', pages: rest.map((id) => ({ id, label: id })) });
  return groups;
}
