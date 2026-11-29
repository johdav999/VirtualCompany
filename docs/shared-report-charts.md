# Shared report charts

The reporting platform uses a shared chart contract containing only data. Apache ECharts renders the browser view and PDF chart images. Excel exports contain editable native chart objects and worksheet data. The existing ASP.NET Core API and Blazor application host the capability.

## Ownership and execution

```mermaid
flowchart LR
    Finance[Finance calculations] --> Cells[Normalized report cells]
    Cells --> Definition[Chart definitions with cell references]
    Definition --> Validation[Operations evidence validation]
    Validation --> Snapshot[Retained result and checksum]
    Snapshot --> Browser[Shared Blazor chart component]
    Snapshot --> PDF[PDF renderer]
    Snapshot --> Excel[Excel renderer]
    Browser --> Options[Shared ECharts option builder]
    PDF --> Options
    Options --> ECharts[Vendored Apache ECharts]
    ECharts --> PNG[Local SVG to PNG rendering for PDF]
    Excel --> Native[Editable OOXML charts and formula-backed data]
```

- `Shared/Contracts/Charts` owns portable chart, series, point and source-cell references. It contains no ECharts options or executable code.
- Finance selects meaningful chart projections from its normalized report cells. Existing financial services remain authoritative for calculations.
- Operations validates every coordinate against the referenced retained cell, including an explicit sign multiplier where necessary. It owns retention, authorization, export and the local image renderer through `IChartImageRenderer`.
- Web owns the reusable Blazor chart component. Browser and PDF rendering use the same bounded option builder under `assets/charting`.
- Future Sales, Marketing and Support providers can populate the same `ReportResult.Charts` contract. Their calculations and authorization stay in their respective capabilities.

## Chart modes

| Mode | Representation |
| --- | --- |
| Bar | Single or grouped series; vertical or horizontal |
| Stacked bar | Normal stacking or percentage stacking |
| Non-stacked bar | `Stacking = none`; grouped when multiple series exist |
| Pie | One series of nonnegative amounts; no invented value for missing data |
| Scatter | Numeric X and Y coordinates with separate retained source references |
| Waterfall | Opening total, signed changes, optional subtotals and closing total; negative and zero-crossing balances supported |

Waterfall totals are absolute balances and do not add to the running balance. Every later total must reconcile exactly with the preceding changes. Pie and waterfall charts have one series. Series align categories by stable point keys. Null values mean unavailable, never zero.

## Financial chart inventory

| Report | Charts |
| --- | --- |
| Profit and loss | Current/comparison income and profit bars; reconciled profit waterfall |
| Balance sheet | Assets, equity and liabilities bars with comparison when supplied |
| Cost analysis | Cost comparison bars; expense share pie when costs are nonnegative |
| Profitability and financial KPIs | Separate monetary, percentage and ratio bar charts |
| Budget versus actual | Grouped actual/budget bars |
| Operational receivables/payables aging | Stacked aging buckets and amount-versus-days-overdue scatter, separately per currency |
| Liquidity forecast | Starting cash, inflows, outflows and projected cash waterfall per currency |

The other thirteen financial catalog entries remain table reports. Shared rendering supports all modes, but a provider must explicitly define a meaningful chart; arbitrary tables are not guessed into charts. Charts are omitted with a warning when complete supporting data is unavailable, incompatible, or exceeds display limits. Report source tables remain available.

## Retention and safety

Chart definitions are included in the existing retained result JSON and SHA-256 checksum. No new database schema is required. Old retained reports without chart definitions remain table-only. Opening history or exporting a saved report does not recalculate charts from current business data.

Scheduled packs prefix chart keys and source-section references with the child report key. Finance Agent responses retain complete charts only when their source rows fit the bounded response. Omitted charts are counted explicitly; waterfalls and stacks are never partially returned.

Validation allows twelve charts per individual report and sixty-four per pack, eight series per chart and two hundred points per series. Numeric coordinates are bounded to an absolute value of 10^15; chart labels and titles are bounded to 256 characters. Providers keep currency groups separate. Chart contracts cannot carry JavaScript callbacks, HTML, remote image URLs or raw ECharts options.

PDF rendering uses an owned local Node process with bounded input, output, execution time and concurrency. It loads bundled assets and does not call a chart service. Cancellation terminates only its owned process. Renderer failure is reported rather than silently producing a document with missing charts.

## Exports and deployment

PDF exports include actual ECharts chart images, selectable chart data, report metadata and source tables. Excel exports use native editable charts backed by exported worksheet data. Waterfalls use formula-backed floating stacked bars to preserve signed and zero-crossing geometry. CSV remains tabular; JSON includes chart definitions and evidence references.

The API host uses Node on `PATH` or the executable configured by `Reporting:Charts:NodePath`. Node 24.13.1 was used for verification. PDF also requires a readable TrueType font, configurable through `Reporting:PdfFontPath`. The chart assets are copied into application build and publish output.

The repository bundles Apache ECharts 6.1.0 and resvg-wasm 2.6.2 with their licenses and checksums. To refresh the vendor files from the pinned lock file, run the following commands from the repository root.

```powershell
npm ci --prefix assets/charting
npm run vendor --prefix assets/charting
npm test --prefix assets/charting
```

The server process uses the documented [ECharts SVG rendering API](https://echarts.apache.org/handbook/en/how-to/cross-platform/server/) and [resvg's WebAssembly rasterizer](https://github.com/thx/resvg-js) to embed the chart image in the report.

## Verification

- Seven JavaScript tests exercised the vendored ECharts renderer, category alignment, missing values, percentage stacks and waterfall geometry.
- Twenty-nine Finance tests covered source-cell parity and provider integration, including currency separation, missing evidence and signed reconciliations.
- Thirty-three API tests covered report previews, retention, scheduled packs, agent evidence limits and exports. PDF contained seven chart images and selectable source figures. Excel contained seven editable chart objects. Open XML validation passed and the waterfall formulas were checked against negative and zero-crossing balances.
- A Profit and Loss run exercised the composed API and real reporting worker using the isolated posted-journal fixture. Preview and history both contained the income bars and profit bridge, from 1,500 SEK revenue to 1,000 SEK profit. Both download endpoints returned HTTP 200, matching checksums and two chart objects each. See `finance-profit-loss.pdf`, `finance-profit-loss.xlsx` and `finance-profit-loss-export-verification.json` in `artifacts/report-chart-uat`.
- Ten focused Web tests passed. The Chrome flow selected September 2026, previewed the bar and waterfall, opened the exact-value disclosure, generated the report and reopened the completed result from History. Development initially returned HTTP 404 for the linked scripts. A build target now mirrors them into the static asset root, and the original flow was rerun with the rendered charts. [Completed report screenshot](../artifacts/charting-uat/finance-history-clean.png)
- All-mode export fixtures are in `artifacts/report-chart-uat`: `report-charts.pdf`, `report-charts.xlsx`, `pdf-waterfall-page.png`, and `report-chart-exports.trx`.
