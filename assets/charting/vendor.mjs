import { copyFile, mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
const root = new URL('./', import.meta.url);
await mkdir(new URL('vendor/', root), { recursive: true });
const files = {
  'echarts.min.js': 'echarts/dist/echarts.min.js',
  'echarts.cjs': 'echarts/dist/echarts.min.js',
  'echarts-LICENSE.txt': 'echarts/LICENSE',
  'echarts-NOTICE.txt': 'echarts/NOTICE',
  'resvg.mjs': '@resvg/resvg-wasm/index.mjs',
  'resvg.wasm': '@resvg/resvg-wasm/index_bg.wasm'
};
const hashes = {};
for (const [destination, source] of Object.entries(files)) {
  await copyFile(new URL(`node_modules/${source}`, root), new URL(`vendor/${destination}`, root));
  hashes[destination] = createHash('sha256').update(await readFile(new URL(`vendor/${destination}`, root))).digest('hex');
}
// The npm tarball omits its license. The pinned upstream license is checked in here.
await copyFile(new URL('licenses/resvg-LICENSE.txt', root), new URL('vendor/resvg-LICENSE.txt', root));
hashes['resvg-LICENSE.txt'] = createHash('sha256').update(await readFile(new URL('vendor/resvg-LICENSE.txt', root))).digest('hex');
await writeFile(new URL('vendor/provenance.json', root), JSON.stringify({
  packages: { echarts: '6.1.0', '@resvg/resvg-wasm': '2.6.2' },
  registry: 'https://registry.npmjs.org', resvgLicenseSource: 'https://raw.githubusercontent.com/thx/resvg-js/v2.6.2/LICENSE', sha256: hashes
}, null, 2) + '\n');
