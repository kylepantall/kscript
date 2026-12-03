import { defineCollection } from 'astro:content';
import { glob } from 'astro/loaders';
import { notOnSite } from './lib/doc-links.mjs';

// The docs are the repo's own docs/*.md, the same files GitHub and
// `kscript docs` show. Working notes for contributors are left out.
const docs = defineCollection({
  loader: glob({
    base: '../docs',
    pattern: ['**/*.md', ...notOnSite.map((f) => `!${f}`)],
  }),
});

export const collections = { docs };
