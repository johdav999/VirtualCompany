# Report engine acceptance evidence

Date: 12 November 2026. Base revision: `eefd4d4d`, with the report-engine working-tree changes. Product: Virtual Company Web and composed API, local non-production fixture. Role: seeded company owner `p01-owner`; company `77777777-7777-7777-7777-777777777777`.

The ImageGen reference was created before UI implementation: [reference](design/references/finance-report-engine-reference.png), [prompt](design/references/finance-report-engine-prompt.txt). The implementation preserves the existing company shell, with the catalog, report setup, evidence rail, history and schedule views. Desktop Chrome was used for acceptance; mobile interaction and other browsers were not exercised.

## Runtime and reproduction

Build `tests/VirtualCompany.Workspace.Uat/VirtualCompany.Workspace.Uat.csproj` and `src/VirtualCompany.Web/VirtualCompany.Web.csproj`. Run the UAT executable from the repository root with `REPORT_ENGINE_UAT=1` and `ASPNETCORE_URLS=http://127.0.0.1:5397`. Run Web from its project directory in Development, with `ApiBaseUrl=http://127.0.0.1:5397/`, `ASPNETCORE_URLS=http://127.0.0.1:5097`, and DevelopmentAuth Subject `p01-owner`, Email `p01-owner@example.com`, Provider `dev-header`.

The test host composes the real API with the existing SQLite accounting fixture. It does not call external accounting providers. Its `POST /_uat/reports/dispatch` invokes the real reporting worker explicitly because the test factory removes hosted services. The test-only endpoint is confined to the UAT executable. Open `/finance/reports?companyId=77777777-7777-7777-7777-777777777777` in Web. Owned test hosts were stopped after acceptance.

## Verified flows

| Flow | Steps and observed result | Evidence |
|---|---|---|
| Catalog and preview | Select Profit and loss, September 2026, Preview. The real posted journals produce sales 1,500 SEK, rent expense -500 SEK and profit 1,000 SEK. Source coverage warnings and contributing accounts are visible. | [Preview](../artifacts/report-engine-uat/preview.png) |
| Generate and retain | Generate the same report; dispatch the worker. History changes to Completed. Reopen from a fresh browser session; values and original generation time remain unchanged. | [Retained history](../artifacts/report-engine-uat/history-completed.png) |
| Export | CSV browser action returned without an application error. The browser automation download-event wait stalled, so all four exports were independently verified against the actual authenticated API: HTTP 200, download checksums match bytes; CSV/JSON/XLSX values match the retained report; PDF signature is valid. Browser download completion is not claimed for all formats. | [Export artifacts](../artifacts/report-engine-uat/exports/) |
| Monthly pack | Create a monthly schedule with Profit and loss and Balance sheet, fifth business day, Europe/Stockholm, previous month. Reopen confirms both reports and settings. Rename, pause and save: status Paused and no next run. Resume: Active, next run 7 December 2026 08:00 UTC. | [Resumed schedule](../artifacts/report-engine-uat/schedule-resumed.png) |
| Monitor prerequisite | Enable monitoring on a new schedule. It selects daily/current-day liquidity forecast. No eligible approved grants exist in this fixture, so the picker explains the prerequisite and Save rejects the missing grant. No grant is created. | [Monitor prerequisite](../artifacts/report-engine-uat/monitor-blocked.png) |
| Required filter | Preview Profit and loss with no period. The corrected message says “Choose fiscal period before continuing.” | [Required period](../artifacts/report-engine-uat/required-period.png) |

Scheduled due-time execution, monitor positive dispatch, concurrency and tenant isolation are covered by the backend suites documented in [the implementation report](finance/report-engine-implementation.md), rather than by advancing this browser fixture's clock. Pack child filters, basis and calculation versions are verified by the focused component regression; a due pack was not opened in this browser session.

## Issue ledger and regression checks

| ID | Severity | Finding | Acceptance and status |
|---|---|---|---|
| REPORT-UAT-001 | P3 | Missing-period feedback exposed the parameter key. | Required catalog fields now use their display label; verified in the browser. |
| REPORT-UAT-002 | P3 | Result basis displayed `posted_journals`. | Identifier bases are humanized; reopened report displays Posted Journals. Verified in the browser. |
| REPORT-UAT-003 | P2 | A pack must expose each child scope instead of implying the first child's filters cover the pack. | Details list includes each retained child's filters, basis and calculation version. Verified by the dedicated component test. |
| REPORT-UAT-004 | P2 | An autonomy grant GUID without a selectable source would make monitoring difficult to configure. | Actor-authorized eligible-grant endpoint and picker added. Missing-grant state verified in browser; eligibility and revocation behavior covered by backend tests. |

Focused Web tests: **44 passed, 0 failed**, covering report transport company isolation, binary downloads, schedule monitor/version preservation, dynamic parameters, safe evidence links, per-child pack metadata and Finance route registration. Command: `dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~ReportingWorkspaceTests|FullyQualifiedName~FinanceRouteRegistrationTests"`. [Final output](../artifacts/report-engine-uat/web-tests-final.log).

Sandbox testhost IPC and loopback process visibility failed in this environment. The same compiled checks and isolated local hosts were run outside that boundary, without changing application authentication or authorization. No production deployment or external financial operation was performed.
