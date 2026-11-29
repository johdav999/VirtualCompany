# Reporting Engine implementation

Status: implemented in the repository working tree, 12 November 2026. This document describes the delivered Finance scope. The [architecture and original inventory](report-engine-architecture.md) retain the wider design, including future Sales, Marketing, and Support adoption. Production deployment is not implied.

## Delivered architecture

Shared chart definitions, Apache ECharts rendering, financial chart coverage and chart-aware PDF/Excel exports are documented in [Shared report charts](../shared-report-charts.md).

One shared engine handles catalog discovery, preview, queued generation, retained history, schedules, packs, exports, and completion handlers. Finance owns its calculations and source policies. The Finance workspace and Finance Agent read through the same engine.

```mermaid
flowchart TD
    UI[Finance Reports workspace] --> Engine[Reporting service]
    Agent[Finance Agent read tools] --> Engine
    Worker[Durable reporting worker] --> Engine
    Engine --> Provider[IReportProvider]
    Provider --> Finance[Finance report provider]
    Finance --> Existing[Statement, ledger, suite, planning, operational and VAT services]
    Engine --> Runs[Company-scoped retained runs and checksums]
    Runs --> Exports[CSV, JSON, PDF and XLSX]
    Runs --> Monitor[Reviewed liquidity threshold]
    Monitor --> Insight[Finance insight and targeted autonomy event]
    Future[Future Sales, Marketing and Support providers] -.-> Provider
```

| Component | Implementation |
| --- | --- |
| Wire contracts | `VirtualCompany.Shared/Contracts/Reporting`: catalog and parameter schemas, sections, typed cells, sources, issues, runs, schedules, monitor selection, artifacts. |
| Application contracts | `VirtualCompany.Application/Reporting`: `IReportProvider`, `IReportingService`, `IReportRenderer`, completion handlers and monitor-grant reader. No module implementation dependency is introduced. |
| State and persistence | Domain `ReportRun`, `ReportSchedule`, `ReportArtifact`; EF configurations and migration `20261112163750_AddSharedReportingEngine`. |
| Shared lifecycle | `VirtualCompany.Infrastructure.Operations/Reporting`: coordination, claims, scheduling, history, renderers, Finance Agent reads and liquidity completion handler. |
| Financial calculations | `VirtualCompany.Infrastructure.Finance/Reporting`: adapter over existing Finance services plus explicit derived cost, profitability and KPI calculations. |
| API | Company-scoped `ReportingController` at `/internal/companies/{companyId}/reports`. |
| UI | `/finance/reports`, typed `ReportingApiClient`, Catalog, History and Schedules views. Existing specialist Finance pages remain available. |

The new tables have company-qualified references and unique keys for request deduplication and artifact formats. Retained results include parameters, calculation version, source evidence, warnings, blockers, native detail and a SHA-256 checksum. Exports render that retained result instead of rerunning current calculations.

## Financial report inventory

All keys below have catalog entries, manual preview and retained generation, shared history, and CSV, JSON, PDF and XLSX export. Scheduling is subject to the report's parameters, source readiness and current permissions. A blocked result stays visible in history and cannot be exported as a completed report.

| Requested report | Catalog key | What was delivered |
| --- | --- | --- |
| Profit and loss | `finance.profit_loss` | Existing statement calculation, fiscal-period comparison and explicit retained-statement selection. |
| Balance sheet | `finance.balance_sheet` | Existing period-end statement calculation, comparison and retained-statement selection. |
| Cash flow statement | `finance.cash_flow` | Existing suite calculation with direct or indirect method, comparison, source and mapping evidence. |
| Budget versus actual | `finance.budget_variance` | Existing planning calculation with explicit recorded budget version, month range and currency. |
| Accounts receivable | `finance.receivables_aging` | Existing operational aging with as-of date, source obligations and currency scope. |
| Accounts payable | `finance.payables_aging` | Existing operational aging with as-of date, source obligations and currency scope. |
| Liquidity forecast | `finance.liquidity_forecast` | Existing 1–30 day projection from recorded cash and obligations; retained assumptions and source freshness; optional reviewed horizon-end cash monitor. |
| Cost analysis | `finance.cost_analysis` | New company expense view by statement group and account, with comparison. |
| Profitability | `finance.profitability` | New company gross, operating and net profit and margin analysis from the statement calculation. |
| VAT | `finance.vat` | Review of an already calculated VAT return, including its exact version and source evidence. Statutory filing remains in the existing VAT workflow. |
| Account reconciliation | `finance.reconciliation` | Existing control-account reconciliation and exceptions for a fiscal period. |
| Financial KPIs | `finance.kpis` | New statement-derived profitability and balance-sheet metrics, including working capital, current ratio and equity ratio; formulas and unavailable denominators are explicit. |

Ten additional reports reuse existing accounting calculations:

| Catalog key | Report |
| --- | --- |
| `finance.trial_balance` | Trial balance and control totals |
| `finance.general_ledger` | General ledger, collecting all pages within the bounded report limit |
| `finance.equity_changes` | Changes in equity |
| `finance.ledger_receivables_aging` | Posted-ledger receivables aging, distinct from operational aging |
| `finance.ledger_payables_aging` | Posted-ledger payables aging, distinct from operational aging |
| `finance.journal_register` | Journal register |
| `finance.fixed_asset_register` | Fixed-asset register |
| `finance.tax_detail` | Tax detail |
| `finance.currency` | Currency report |
| `finance.dimension` | Dimension report |

This is **22 report types**. The existing services supply most calculations; the implementation adds their common lifecycle and presentation, plus the three derived analyses. It does not replace the governed report designer, close snapshots, statutory workflow or accounting authority rules.

## Generation, schedules and history

Manual generation queues a run with a caller idempotency key. The worker restores the company and requesting actor, rechecks current access, claims work using optimistic concurrency, and writes one retained result. States are `queued`, `running`, `completed`, `blocked` and `failed`. Transient execution and completion dispatch retries are bounded; expired worker leases allow recovery. Failed work records a safe reason without logging financial payloads.

Schedules support daily or monthly frequency, named timezones, calendar days or Monday–Friday business days, explicit holiday exclusions, local execution time, edit version checks, pause and resume. The fifth-business-day monthly example is supported. Daylight-saving gaps advance to the first valid minute and overlaps use the first occurrence. Missed occurrences coalesce into the latest due occurrence rather than replaying every missed report.

Period policies are:

- `previous_month`: resolve a unique fiscal period matching the preceding calendar month; use month-end for operational aging and the preceding month for budget variance. An explicit comparison or snapshot selection must instead use fixed filters.
- `current_day`: resolve the occurrence date for operational aging or liquidity forecasting.
- `fixed`: preserve the chosen period, budget version, comparison or calculated VAT return. VAT schedules require this policy.

A schedule can contain up to 20 selected reports. A pack is **one atomic retained run** with merged sections and full child results in its native payload. It has a single checksum; each included report is authorized again when reading or exporting. A required child blocker blocks the pack. Separate child run IDs, optional sections, and independent section refresh are future extensions.

Schedules belong to the creating user and execute with that user's current authority. Company history is accessible only when current report policies allow the reader. Configuration changes never grant additional financial permissions. Pausing a schedule does not require its previous monitoring grant to remain active. Pause stops future schedule intake; an occurrence already queued retains its saved definition and finishes subject to current authority checks.

## Workspace and exports

The report hub has a catalog with server-provided parameters and availability, a result preview, retained history with statuses and source links, and schedule management. Saved-run links accept `companyId` and `runId`. Generation polling opens the retained result once work finishes.

The shared renderers include report identity, company and run scope, filters, calculation version, warnings and evidence. CSV protects spreadsheet formula-like text. XLSX uses typed numeric cells and literal string cells, with separate currency columns. JSON preserves the complete retained result and native source detail. PDF uses an embedded TrueType font, Unicode text, measured wrapping and page breaks. The first PDF layout presents each row as labelled values.

Results are limited to 8 MiB, artifacts to 32 MiB, and Finance report output to 25,000 rows. Larger workloads fail explicitly rather than silently truncating a completed financial report. Artifacts are stored in the database in this delivery. External object storage, configurable retention and large asynchronous export jobs remain extensions.

## Finance Agent and proactive reporting

Three registered read tools use the shared service:

- `finance.reports.catalog`: discover allowed reports and parameter options.
- `finance.reports.preview`: obtain current calculations and evidence.
- `finance.reports.read_run`: read a retained Finance result or Finance-only pack by run ID and checksum.

Tools participate in Finance coverage and effective authority resolution. Agent responses bound displayed rows and evidence links and explicitly indicate truncation; they do not alter the retained report or calculate substitute financial values. The underlying service checks current company membership and report permissions.

The first proactive rule monitors **projected cash at the forecast horizon**, in one selected currency. It requires a current-day liquidity schedule and a reviewed, active Finance reporting autonomy grant allowing the retained-report read tool and the background-work-completed business event. The UI selects from eligible grants. The rule rechecks the grant, policy, source coverage and starting-cash freshness at completion.

A breach creates or refreshes a Finance insight with the retained run ID and checksum, then dispatches a targeted event through the existing Finance autonomy service. Repeated conditions share an insight identity; a newer in-threshold observation resolves that insight. Stale or incomplete cash evidence suppresses evaluation. This delivery produces deterministic threshold evidence and routes it to existing autonomy orchestration; it does not introduce a second AI calculation or messaging system.

## Operation

Apply the reporting migration through the existing API startup migration path. It adds `report_schedules`, `report_runs` and `report_artifacts`. Do not run a request-time schema initializer.

The Operations module registers the report worker. `Reporting:Worker` configures `Enabled` (default `true`), `PollIntervalSeconds` (default `10`) and `BatchSize` (default `20`). PDF rendering accepts `Reporting:PdfFontPath`; installed Arial on Windows or DejaVu/Liberation on Linux are fallback choices. Supply a font in environments without one of those files.

The controller provides catalog, preview, queue, history, retained-run, export, schedule management and eligible-monitor-grant endpoints. HTTP responses are not cached; downloads expose their content checksum. Membership, underlying financial policies, schedule ownership and current automation grants are enforced at their applicable boundaries.

## Remaining scope

- Sales, Marketing and Support can implement `IReportProvider` and use the lifecycle, result and export contracts. Their existing reports have not yet been registered in this engine.
- Cost and profitability analysis currently cover the company and statement accounts. Customer/product profitability, dedicated cost-center attribution and allocation reconciliation need additional report-specific calculations and evidence.
- Only the liquidity threshold is available as a proactive rule. Budget variance, overdue balance, reconciliation and other monitor types need explicit policies and handlers.
- The current liquidity projection is horizon-end cash. A daily minimum cash path, longer forecast horizons and editable scenarios require additional financial modeling.
- The engine uses existing Finance source authority and adapters. It does not add Visma, Xero or QuickBooks connectors or turn incomplete external facts into native ledger statements.
- There is no new statutory submission operation, email delivery, arbitrary report scripting, cancellation endpoint, automated restatement lineage, or self-service report-definition designer in the shared engine.

## Verification

The integrated API dependency build completed with no errors; existing repository warnings remain. The generated migration was inspected and EF reported no pending model changes.

- **Finance provider:** 13/13 focused tests passed, including a real SQLite posted-journal report-suite/provider parity check, comparison behavior, missing evidence and exclusion of another company's transactions.
- **API and Operations:** 169/169 regression tests passed, including run deduplication, retained-value reproduction, permissions, tenant isolation, schedules, invalid-calendar isolation, all four renderers, agent reads, liquidity insight lifecycle, grant eligibility and exact report identity in the real autonomy-trigger plan. Evidence: [API test result](../../artifacts/report-engine-tests/report-engine-api-final.trx).
- **Domain lifecycle:** 4/4 focused tests passed for lease ownership, immutable completion, bounded transient retries, process-death recovery and interrupted completion dispatch.
- **SQL Server:** 1/1 integration test passed on an isolated SQLEXPRESS database. It applied the full migration chain from empty, verified competing claim concurrency, request uniqueness, tenant-qualified artifact relationships and transaction rollback, then removed the temporary database. Evidence: [SQL test result](../../artifacts/report-engine-tests/report-engine-sql.trx).
- **Web regression:** 44/44 tests passed, including the typed reporting client, result/coverage rendering, dynamic filters and per-child pack scope. Evidence: [Web test log](../../artifacts/report-engine-uat/web-tests-final.log).
- **Composed browser workflow:** verified September profit-and-loss preview (1,500 SEK revenue, 1,000 SEK net profit), queued generation through the real worker, completed history and reopening, monthly two-report schedule creation/edit/pause/resume, missing-grant monitoring prevention and readable required-field validation. [Browser acceptance record](../report-engine-uat.md) includes screenshots and the precise test scope.
- **Actual export endpoints:** all four formats returned HTTP 200 from the isolated composed API. File SHA-256 values matched download headers. JSON, CSV and XLSX retained the same 1,500 SEK revenue and 1,000 SEK net profit. PDF signature checks passed; renderer tests separately covered Unicode, pagination and glyph bounds. Evidence: [download verification](../../artifacts/report-engine-uat/exports/download-verification.json), [content verification](../../artifacts/report-engine-uat/exports/content-verification.json).

These are focused implementation and acceptance checks, not a run of every repository test or a production rollout. Test fixtures were isolated; application databases and live external-provider accounts were not used for report generation validation.
