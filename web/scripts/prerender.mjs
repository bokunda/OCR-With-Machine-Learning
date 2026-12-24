// Runs after `vite build`. index.html and sr/index.html get the landing page as ready HTML; app.html is the empty shell
// that nginx serves for every other page of the app, without the description and preview meant for the landing page.
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { landingHead, renderLanding } from '../dist-ssr/prerender.js';

const ROOT = '<div id="root"></div>';
const LANDING_HEAD = /\s*<!-- landing -->[\s\S]*<!-- \/landing -->/;

function replaceAll(text, from, to) {
  if (!text.includes(from)) throw new Error(`index.html no longer contains: ${from}`);
  return text.replaceAll(from, () => to);
}

const html = await readFile('dist/index.html', 'utf8');
if (!html.includes(ROOT) || !LANDING_HEAD.test(html)) {
  throw new Error('index.html no longer has the root element or the landing markers.');
}

await writeFile(
  'dist/app.html',
  html.replace(LANDING_HEAD, '\n    <title>GlyphLedger</title>\n    <meta name="robots" content="noindex" />'),
);
await writeFile('dist/index.html', replaceAll(html, ROOT, `<div id="root">${renderLanding('en')}</div>`));

const english = landingHead('en');
let serbian = replaceAll(html, ROOT, `<div id="root">${renderLanding('sr')}</div>`);
serbian = replaceAll(serbian, '<html lang="en">', '<html lang="sr-Latn">');
for (const [key, text] of Object.entries(landingHead('sr'))) {
  // With the quotes, so that no text is replaced inside a longer one.
  serbian =
    key === 'title'
      ? replaceAll(serbian, `>${english[key]}<`, `>${text}<`)
      : replaceAll(serbian, `"${english[key]}"`, `"${text}"`);
}
serbian = replaceAll(serbian, 'rel="canonical" href="__ORIGIN__/"', 'rel="canonical" href="__ORIGIN__/sr/"');
serbian = replaceAll(serbian, 'property="og:url" content="__ORIGIN__/"', 'property="og:url" content="__ORIGIN__/sr/"');
serbian = replaceAll(serbian, 'property="og:locale" content="en_US"', 'property="og:locale" content="sr_RS"');
await mkdir('dist/sr', { recursive: true });
await writeFile('dist/sr/index.html', serbian);

await rm('dist-ssr', { recursive: true });
