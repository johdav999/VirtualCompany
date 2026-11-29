// The only input is the bounded, data-only chart contract. No network or user code is evaluated.
import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
import { buildChartOption } from './chart-options.mjs';
import { Resvg, initWasm } from './vendor/resvg.mjs';
const require = createRequire(import.meta.url);
const echarts = require('./vendor/echarts.cjs');

try {
  let input = '';
  for await (const chunk of process.stdin) {
    input += chunk;
    if (input.length > 2 * 1024 * 1024) throw new Error('Input limit');
  }
  const { chart, width, height, fontPath } = JSON.parse(input);
  if (!Number.isInteger(width) || width < 320 || width > 2400 || !Number.isInteger(height) || height < 200 || height > 1600)
    throw new Error('Dimensions');
  const instance = echarts.init(null, null, { renderer: 'svg', ssr: true, width, height });
  let svg;
  try {
    const option = buildChartOption(chart);
    option.animation = false;
    option.backgroundColor = '#ffffff';
    instance.setOption(option);
    svg = instance.renderToSVGString();
  } finally { instance.dispose(); }
  await initWasm(await readFile(new URL('./vendor/resvg.wasm', import.meta.url)));
  const fontBuffers = fontPath ? [await readFile(fontPath)] : [];
  const renderer = new Resvg(svg, { background: '#ffffff', font: { fontBuffers, loadSystemFonts: false, defaultFontFamily: 'Arial' } });
  try {
    const rendered = renderer.render();
    try {
      process.stdout.write(JSON.stringify({ pngBase64: Buffer.from(rendered.asPng()).toString('base64'), width, height, rendererVersion: `echarts-${echarts.version}/resvg-2.6.2` }));
    } finally { rendered.free(); }
  } finally { renderer.free(); }
} catch {
  process.stderr.write('Report chart rendering failed.');
  process.exitCode = 1;
}
