// Only typed report data crosses this boundary. Never merge caller-supplied ECharts options.
const palette = ['#2563eb', '#0d9488', '#7c3aed', '#d97706', '#0284c7', '#be185d', '#475569', '#16a34a'];
const number = new Intl.NumberFormat('en', { maximumFractionDigits: 2 });
const text = (value, required = false) => (value == null && !required) || (typeof value === 'string' && value.length <= 256 && (!required || value.trim().length > 0));
const numeric = value => value == null || (typeof value === 'number' && Number.isFinite(value) && Math.abs(value) <= 1e15);
function check(condition, message) { if (!condition) throw new Error(message); }

export function validateChart(chart) {
  check(chart && text(chart.key, true) && text(chart.title, true) && chart.version === '1.0', 'Unsupported chart definition.');
  check(['bar', 'pie', 'scatter', 'waterfall'].includes(chart.kind), 'Unsupported chart type.');
  check(['none', 'normal', 'percent'].includes(chart.stacking ?? 'none'), 'Unsupported stacking.');
  check(['vertical', 'horizontal'].includes(chart.orientation ?? 'vertical'), 'Unsupported orientation.');
  for (const name of ['xAxisLabel', 'yAxisLabel', 'unit', 'currency', 'description']) check(text(chart[name]), 'Invalid chart label.');
  check(Array.isArray(chart.series) && chart.series.length > 0 && chart.series.length <= 8, 'Invalid chart series.');
  if (chart.kind !== 'bar') check((chart.stacking ?? 'none') === 'none', 'Only bars can be stacked.');
  if (chart.kind === 'pie' || chart.kind === 'waterfall') check(chart.series.length === 1, 'This chart requires one series.');
  const seriesKeys = new Set();
  const categoryLabels = new Map();
  for (const series of chart.series) {
    check(text(series.key, true) && text(series.name, true) && !seriesKeys.has(series.key), 'Invalid or duplicate series.'); seriesKeys.add(series.key);
    check(Array.isArray(series.points) && series.points.length <= 200, 'Too many chart points.');
    const keys = new Set();
    for (const point of series.points) {
      check(point && text(point.key, true) && text(point.label, true) && !keys.has(point.key), 'Invalid or duplicate point.'); keys.add(point.key);
      check(numeric(point.value) && numeric(point.x), 'Invalid chart coordinate.');
      if (chart.kind === 'scatter') check(point.x != null, 'Scatter X coordinate is missing.');
      else check(point.x == null, 'Only scatter charts accept X coordinates.');
      if (chart.kind === 'pie' || chart.stacking === 'percent') check(point.value == null || point.value >= 0, 'Negative values are not supported in this chart.');
      if (chart.kind !== 'scatter') {
        check(!categoryLabels.has(point.key) || categoryLabels.get(point.key) === point.label, 'Conflicting category labels.');
        categoryLabels.set(point.key, point.label);
      }
    }
  }
  if (chart.kind === 'waterfall') waterfallData(chart);
  return chart;
}

// Explicit start/end rectangles support negative openings, declines and crossing zero.
export function waterfallData(chart) {
  let running = 0;
  return chart.series[0].points.map((point, index) => {
    check(point.value != null, 'Waterfall values must be complete.');
    let start = running;
    if (point.isTotal) {
      if (index === 0) running = point.value;
      else check(Math.abs(point.value - running) <= Math.max(1, Math.abs(running)) * 1e-12, 'Waterfall total does not reconcile.');
      start = 0;
    } else running += point.value;
    check(Math.abs(running) <= 1e15, 'Waterfall balance is too large.');
    return { name: point.label, value: [index, start, running, point.value], itemStyle: { color: point.isTotal ? '#1e3a8a' : point.value < 0 ? '#dc2626' : '#2563eb' } };
  });
}

export function buildChartOption(chart) {
  validateChart(chart);
  const suffix = chart.currency || chart.unit || '';
  const amount = value => value == null ? 'Not available' : `${number.format(value)}${suffix ? ' ' + suffix : ''}`;
  const horizontal = chart.orientation === 'horizontal';
  const base = {
    animation: false, backgroundColor: '#ffffff', color: palette,
    textStyle: { fontFamily: 'Inter, Arial, sans-serif', color: '#334155' },
    aria: { enabled: true, label: { description: `${chart.title}. ${chart.description ?? ''} A data table is available below.` }, decal: { show: true } },
    title: { text: chart.title, left: 16, top: 12, textStyle: { fontSize: 16, fontWeight: 600, color: '#0f172a' } },
    legend: { type: 'scroll', bottom: 4, left: 'center', textStyle: { color: '#475569' } },
    tooltip: { trigger: 'item', renderMode: 'richText', confine: true, valueFormatter: amount },
    grid: { left: 24, right: 32, top: 72, bottom: 60, containLabel: true }
  };
  if (chart.kind === 'pie') return { ...base, series: [{ name: chart.series[0].name, type: 'pie', stillShowZeroSum: false, radius: ['0%', '62%'], center: ['50%', '50%'],
    label: { formatter: params => `${params.name}: ${amount(params.value)}`, overflow: 'truncate', width: 130 },
    data: chart.series[0].points.filter(p => p.value != null).map(p => ({ name: p.label, value: p.value })) }] };
  const valueAxis = (name, percent = false) => ({ type: 'value', name: name || (percent ? '%' : suffix), nameLocation: 'end', nameTextStyle: { color: '#64748b' },
    axisLabel: { formatter: value => number.format(value) + (percent ? '%' : '') }, splitLine: { lineStyle: { color: '#e2e8f0' } }, ...(percent ? { min: 0, max: 100 } : {}) });
  if (chart.kind === 'scatter') return { ...base, xAxis: valueAxis(chart.xAxisLabel), yAxis: valueAxis(chart.yAxisLabel),
    tooltip: { ...base.tooltip, formatter: params => `${params.seriesName}\n${params.name}\n${chart.xAxisLabel || 'X'}: ${number.format(params.value[0])}\n${chart.yAxisLabel || 'Value'}: ${amount(params.value[1])}` },
    series: chart.series.map(s => ({ name: s.name, type: 'scatter', symbolSize: 11, data: s.points.filter(p => p.value != null && p.x != null).map(p => ({ name: p.label, value: [p.x, p.value] })) })) };
  const categories = new Map();
  for (const series of chart.series) for (const point of series.points) if (!categories.has(point.key)) categories.set(point.key, point.label);
  const keys = [...categories.keys()];
  const categoryAxis = { type: 'category', data: [...categories.values()], axisTick: { show: false }, axisLine: { lineStyle: { color: '#cbd5e1' } }, axisLabel: { color: '#475569', width: 115, overflow: 'truncate', interval: 0 }, name: chart.xAxisLabel || '' };
  const values = valueAxis(chart.yAxisLabel, chart.stacking === 'percent');
  base.xAxis = horizontal ? values : categoryAxis; base.yAxis = horizontal ? categoryAxis : values;
  if (chart.kind === 'waterfall') {
    const data = waterfallData(chart);
    return { ...base, legend: { show: false }, tooltip: { ...base.tooltip, formatter: params => `${params.name}\n${amount(params.value[3])}\nBalance: ${amount(params.value[2])}` },
      series: [{ name: chart.series[0].name, type: 'custom', data,
        encode: horizontal ? { x: [1, 2], y: 0 } : { x: 0, y: [1, 2] },
        renderItem: (params, api) => {
          const index = api.value(0), start = api.value(1), end = api.value(2);
          const a = api.coord(horizontal ? [start, index] : [index, start]);
          const b = api.coord(horizontal ? [end, index] : [index, end]);
          const thickness = Math.max(1, Math.min(52, Math.abs(api.size(horizontal ? [0, 1] : [1, 0])[horizontal ? 1 : 0]) * .62));
          return { type: 'rect', shape: horizontal ? { x: Math.min(a[0], b[0]), y: a[1] - thickness / 2, width: Math.max(1, Math.abs(b[0] - a[0])), height: thickness }
            : { x: a[0] - thickness / 2, y: Math.min(a[1], b[1]), width: thickness, height: Math.max(1, Math.abs(b[1] - a[1])) }, style: { fill: data[params.dataIndex].itemStyle.color } };
        } }] };
  }
  const maps = chart.series.map(s => new Map(s.points.map(p => [p.key, p])));
  const totals = keys.map(key => maps.reduce((sum, points) => sum + (points.get(key)?.value ?? 0), 0));
  const complete = keys.map(key => maps.every(points => points.get(key)?.value != null));
  return { ...base, series: chart.series.map((series, index) => ({ name: series.name, type: 'bar', barMaxWidth: 52,
    ...(chart.stacking !== 'none' && chart.stacking != null ? { stack: 'report' } : {}),
    data: keys.map((key, categoryIndex) => {
      const point = maps[index].get(key);
      const value = point?.value ?? null;
      return { name: categories.get(key), value: value == null || (chart.stacking === 'percent' && !complete[categoryIndex]) ? null : chart.stacking === 'percent' ? (totals[categoryIndex] === 0 ? 0 : value / totals[categoryIndex] * 100) : value,
        originalValue: value };
    }) })), tooltip: { ...base.tooltip, formatter: params => `${params.seriesName}\n${params.name}\n${amount(params.data.originalValue)}${chart.stacking === 'percent' ? '\n' + number.format(params.value) + '%' : ''}` } };
}
