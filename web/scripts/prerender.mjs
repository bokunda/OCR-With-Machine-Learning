// Runs after `vite build`. index.html gets the landing page as ready HTML; app.html is the empty shell that nginx
// serves for every other page of the app, without the description and preview meant for the landing page.
import { readFile, rm, writeFile } from 'node:fs/promises';
import { renderLanding } from '../dist-ssr/prerender.js';

const ROOT = '<div id="root"></div>';
const LANDING_HEAD = /\s*<!-- landing -->[\s\S]*<!-- \/landing -->/;

const html = await readFile('dist/index.html', 'utf8');
if (!html.includes(ROOT) || !LANDING_HEAD.test(html)) {
  throw new Error('index.html no longer has the root element or the landing markers.');
}

await writeFile(
  'dist/app.html',
  html.replace(LANDING_HEAD, '\n    <title>GlyphLedger</title>\n    <meta name="robots" content="noindex" />'),
);
await writeFile('dist/index.html', html.replace(ROOT, () => `<div id="root">${renderLanding()}</div>`));
await rm('dist-ssr', { recursive: true });
