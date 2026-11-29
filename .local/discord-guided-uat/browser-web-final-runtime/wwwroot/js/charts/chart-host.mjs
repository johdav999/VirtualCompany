import { buildChartOption } from './chart-options.mjs';
let engine;
const charts = new Map();
const generations = new WeakMap();
function loadEngine() {
  if (!engine) engine = new Promise((resolve, reject) => {
    if (globalThis.echarts) return resolve(globalThis.echarts);
    const script = document.createElement('script');
    script.src = new URL('./vendor/echarts.min.js', import.meta.url).href;
    script.onload = () => resolve(globalThis.echarts);
    script.onerror = () => { script.remove(); engine = null; reject(new Error('Chart library could not load.')); };
    document.head.appendChild(script);
  });
  return engine;
}
export async function render(element, chart) {
  const generation = (generations.get(element) ?? 0) + 1;
  disposeInstance(element);
  generations.set(element, generation);
  const option = buildChartOption(chart);
  // The semantic HTML heading labels the interactive chart; exports retain the SVG title.
  option.title.show = false;
  option.grid.top = 40;
  const echarts = await loadEngine();
  if (!element.isConnected || generations.get(element) !== generation) return;
  const instance = echarts.init(element, null, { renderer: 'svg' });
  try {
    instance.setOption(option, { notMerge: true });
    const resize = new ResizeObserver(() => { if (!instance.isDisposed()) instance.resize(); });
    resize.observe(element);
    const removal = new MutationObserver(() => { if (!element.isConnected) dispose(element); });
    removal.observe(document.body, { childList: true, subtree: true });
    charts.set(element, { instance, resize, removal });
    element.dataset.chartRendered = chart.kind;
  } catch (error) { instance.dispose(); throw error; }
}
function disposeInstance(element) {
  const state = charts.get(element);
  if (state) { state.resize.disconnect(); state.removal.disconnect(); state.instance.dispose(); charts.delete(element); }
  if (element) { element.replaceChildren(); delete element.dataset.chartRendered; }
}
export function dispose(element) {
  generations.set(element, (generations.get(element) ?? 0) + 1);
  disposeInstance(element);
  // WeakMap generations do not retain detached elements. Keep the monotonic value
  // so a pending load cannot match a later render on the same DOM element.
}
