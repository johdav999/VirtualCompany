import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { buildChartOption, waterfallData } from './chart-options.mjs';
const echarts = createRequire(import.meta.url)('./vendor/echarts.cjs');
const point = (key, value, extra = {}) => ({ key, label: key, value, ...extra });
const chart = (kind, points, extra = {}) => ({ key: 'test', title: 'Retained report', kind, version: '1.0', stacking: 'none', orientation: 'vertical', currency: 'SEK', series: [{ key: 'a', name: 'Actual', points }], ...extra });

test('all chart types render real SVG using the vendored library', () => {
  const fixtures = [chart('bar', [point('Revenue', 150), point('Costs', -50)]), chart('pie', [point('A', 30), point('B', 70)]),
    chart('scatter', [point('Customer', 42, { x: 12 })]), chart('waterfall', [point('Opening', -30, { isTotal: true }), point('Receipts', 80), point('Payments', -100), point('Closing', -50, { isTotal: true })])];
  for (const fixture of fixtures) for (const orientation of ['vertical', 'horizontal']) {
    const instance = echarts.init(null, null, { renderer: 'svg', ssr: true, width: 900, height: 420 });
    try { instance.setOption(buildChartOption({ ...fixture, orientation })); const svg = instance.renderToSVGString(); assert.match(svg, /<svg/); assert.match(svg, /<path/); assert.doesNotMatch(svg, /NaN|undefined/); }
    finally { instance.dispose(); }
  }
});
test('grouped and stacked bars align by key and retain null gaps and negative values', () => {
  const definition = chart('bar', [point('A', -20), point('B', null)], { series: [{ key: 'a', name: 'A', points: [point('A', -20), point('B', null)] }, { key: 'b', name: 'B', points: [point('B', 40), point('A', 10)] }] });
  const option = buildChartOption(definition);
  assert.deepEqual(option.series[0].data.map(p => p.value), [-20, null]);
  assert.deepEqual(option.series[1].data.map(p => p.value), [10, 40]);
  assert.equal(option.series[0].stack, undefined);
  assert.equal(buildChartOption({ ...definition, stacking: 'normal' }).series[0].stack, 'report');
});
test('percent stacks use category totals and preserve original amounts', () => {
  const definition = chart('bar', [], { stacking: 'percent', series: [{ key: 'a', name: 'A', points: [point('One', 25), point('Zero', 0)] }, { key: 'b', name: 'B', points: [point('One', 75), point('Zero', 0)] }] });
  const option = buildChartOption(definition);
  assert.equal(option.series[0].data[0].value, 25); assert.equal(option.series[1].data[0].value, 75);
  assert.equal(option.series[0].data[1].value, 0); assert.equal(option.yAxis.max, 100);
});
test('percent category with any missing series is unavailable rather than a false 100 percent', () => {
  const definition = chart('bar', [], { stacking: 'percent', series: [{ key: 'a', name: 'A', points: [point('One', 25)] }, { key: 'b', name: 'B', points: [] }] });
  const option = buildChartOption(definition);
  assert.equal(option.series[0].data[0].value, null); assert.equal(option.series[1].data[0].value, null);
  assert.equal(option.series[0].data[0].originalValue, 25);
});
test('waterfall openings and totals do not double count and cross zero both ways', () => {
  const definition = chart('waterfall', [point('Opening', -30, { isTotal: true }), point('Up', 80), point('Subtotal', 50, { isTotal: true }), point('Down', -100), point('Closing', -50, { isTotal: true })]);
  assert.deepEqual(waterfallData(definition).map(p => p.value.slice(1, 3)), [[0, -30], [-30, 50], [0, 50], [50, -50], [0, -50]]);
  assert.throws(() => buildChartOption(chart('waterfall', [point('Up', 4), point('Wrong', 5, { isTotal: true })])), /reconcile/);
});
test('unsafe shapes and misleading numeric domains are rejected', () => {
  assert.throws(() => buildChartOption(chart('pie', [point('A', -1)])), /Negative/);
  assert.throws(() => buildChartOption(chart('bar', [point('A', -1)], { stacking: 'percent' })), /Negative/);
  assert.throws(() => buildChartOption(chart('scatter', [point('A', 1)])), /missing/);
  assert.throws(() => buildChartOption(chart('bar', [point('A', Infinity)])), /coordinate/);
  assert.throws(() => buildChartOption(chart('bar', [point('A', 1), point('A', 2)])), /duplicate/);
  assert.throws(() => buildChartOption(chart('bar', Array.from({ length: 201 }, (_, i) => point(String(i), i)))), /Too many/);
});
test('text is never treated as HTML and arbitrary options are not merged', () => {
  const option = buildChartOption(chart('bar', [point('<img src=x onerror=alert(1)>', 42)], { tooltip: { renderMode: 'html' }, graphic: [{ type: 'image', style: { image: 'https://bad' } }] }));
  assert.equal(option.tooltip.renderMode, 'richText'); assert.equal(option.graphic, undefined);
  assert.equal(option.series[0].data[0].name, '<img src=x onerror=alert(1)>');
});
test('an all-zero pie never invents equal proportions', () => {
  assert.equal(buildChartOption(chart('pie', [point('A', 0), point('B', 0)])).series[0].stillShowZeroSum, false);
});
