# Shared report chart UI acceptance — 12 November 2026

Product: Virtual Company Blazor Web, Development, disposable composed Finance API (`REPORT_ENGINE_UAT=1`). Role: seeded owner `p01-owner`; company `77777777-7777-7777-7777-777777777777`; September 2026 posted-ledger fixture. The fixture has revenue 1,500 SEK, expenses 500 SEK and period profit 1,000 SEK. The UAT host also contains three open receivables in different aging buckets; no production company data was changed.

The visual reference was generated before implementation using built-in ImageGen: [reference](design/references/shared-report-charts-reference.png), [written prompt](design/references/shared-report-charts-reference.prompt.txt). Its white cards, blue financial charts, red downward waterfall movement, fine borders, disclosure table and typography informed the generic component. The existing Finance report catalog and evidence rail remain the surrounding product layout. The reference is not a shipped UI bitmap.

## Verified user flow

Native Chrome was used through computer-use after the browser connector inventory was empty. Web ran on port 5097 and the composed API on 5397. Windows DPAPI/EventLog restrictions prevented the sandbox Web host from serving requests; the owned Web host was restarted outside that boundary. API credentials remained the existing local development fixture identity.

1. Open Finance → Reports and choose Profit and loss.
2. Select September 2026 and Preview.
3. Observe the real retained report's bar chart and waterfall, including the posted-journal basis and source-coverage warning.
4. Expand View chart data: total operating income 1,500.00 SEK, operating profit 1,000.00 SEK and period profit 1,000.00 SEK remain readable as table values.
5. Choose Generate report, dispatch the real reporting worker through the disposable host, and observe History → Completed.
6. Confirm the retained report still shows both charts and CSV, JSON, PDF and XLSX download actions. PDF/Excel payload validation was performed separately against this same composed API.

Clean application-only evidence: [completed report and charts](../artifacts/charting-uat/finance-history-clean.png). Raw preview/data-disclosure captures in `artifacts/charting-uat` contain local browser chrome and are for local evidence only. The gallery screenshot filename was used during navigation attempts but is not gallery evidence; the supplementary browser gallery was not accepted as tested. All chart families and stacking modes were verified through actual vendored ECharts SVG tests and native export tests instead.

The interactive report resized from a 1720-pixel window to a 3440-pixel fullscreen desktop: charts moved from a single column to two columns and resized without clipping. A physical mobile device and browser-specific mobile interaction were not exercised.

## Issue ledger

| ID | Severity | Flow | Observed / expected | Fix and regression check | Status |
|---|---|---|---|---|---|
| CHART-001 | P1 | Preview | Linked shared chart files returned HTTP 404 in Development; expected local JS to load. | Deterministic MSBuild copy into ignored development webroot, linked publish assets, removal of duplicate default content glob; HTTP 200 and actual preview/history rendering. | Verified |
| CHART-002 | P1 | Percentage display | Partial series could imply 100% from incomplete evidence. | Entire incomplete percentage category plots as unavailable while exact raw values remain in the table; Node regression. | Verified in real renderer test |
| CHART-003 | P1 | Pie display | ECharts defaults can show equal wedges for an all-zero dataset. | Disable zero-sum proportions; component shows explicit empty state; Node regression. | Verified in renderer and component logic |
| CHART-004 | P2 | Report change | Prior chart instance must not survive a report/company data replacement. | Keyed canvas recreation, monotonic weak generation guards, observers and disposal; component replacement regression. | Verified by component test; concurrent browser-switch stress not exercised |

Validation: eight Node chart-option/SVG tests; ten focused Web chart/report tests; Web and disposable UAT host builds. Existing unrelated nullable/analyzer warnings remain, along with NuGet vulnerability-feed warning NU1900 in the offline environment. Assets use Apache ECharts 6.1.0 and resvg-wasm 2.6.2 with checked-in licenses, hashes and package lock. No runtime CDN is required.

Owned API/Web processes were stopped after verification. To reproduce, build `tests/VirtualCompany.Workspace.Uat`, launch its DLL with `REPORT_ENGINE_UAT=1` on 5397, and launch Web Development on 5097 with `ApiBaseUrl=http://127.0.0.1:5397/` and the documented seeded development identity. The optional fixture gallery is `http://127.0.0.1:5397/_uat/charts`.
