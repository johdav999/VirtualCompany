# Shared report charts

The browser and server export renderer use `chart-options.mjs` and the same pinned Apache ECharts 6.1.0 distribution. `buildChartOption(chart)` accepts the camel-case Shared `ChartDefinition` contract; it never merges arbitrary ECharts configuration. The browser imports `chart-host.mjs`; the server imports `renderer.mjs` and loads `vendor/echarts.cjs`.

Supported forms are grouped/non-stacked bars, normal and percentage stacks, pies, scatter plots and vertical/horizontal waterfalls. Categories align by stable point key. Missing coordinates remain unavailable. An incomplete percentage category is omitted rather than normalized from partial evidence. A zero-only pie draws no proportions. Waterfall total points are balances, not additional deltas; the first total establishes the opening balance. Custom rectangles support negative balances and crossing zero.

Report amounts and their exact source references are constructed and validated by the owning backend module. JavaScript only projects supplied values for presentation. Rich-text tooltips do not interpret HTML; typed contracts contain no URLs or executable configuration. The Blazor component includes an accessible exact-value table and recreates the plot when retained data changes.

## Reproduce vendor files

Run `npm ci --ignore-scripts --no-audit --no-fund`, then `npm run vendor` in this directory. `package-lock.json` pins registry integrity. The resvg license omitted from its npm tarball is retained at `licenses/resvg-LICENSE.txt`, copied from its versioned upstream source. `vendor/provenance.json` records package versions, source and SHA-256 hashes. ECharts is Apache-2.0; resvg-wasm is MPL-2.0. Preserve the accompanying licenses and notices when redistributing.

Run `npm test` for real ECharts SVG and chart-semantics tests. Neither browser nor export runtime fetches dependencies over the network. Node 24 is used for server exports; Web clients require no Node installation.

Web MSBuild links the browser assets into published `wwwroot/js/charts` and creates an ignored development mirror at that path. `Content Remove` prevents the generated mirror being included twice on later builds. The authoritative editable files remain in this directory; do not edit the mirror.

UAT fixtures are served only by the disposable `REPORT_ENGINE_UAT=1` test host at `/_uat/charts`. They are not production reports or a production route.
