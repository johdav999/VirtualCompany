# P03 population contract and verification

Implemented in the existing checkout on 2026-10-13. P01/P02 changes are preserved. This is backend fixture preparation; P04 owns the controls UI and P05/P06 own live invoice acceptance.

## Template

`fictional-services/1` is an immutable built-in service-company fixture. Its public definition is `TestCompanyPopulationTemplateV1` in Application. The request accepts an integer seed, `small`, `medium`, or `large`, and explicit ordered dates within 2000–2100 covering at most 366 calendar days. The company must have a three-letter currency; the run snapshots it and execution rejects a later currency change. Business dates use midnight UTC, cash activity uses noon UTC, and due dates are 30 days after issue. Runtime timestamps and random run IDs are operational evidence rather than deterministic business inputs.

| Size | Customers | Suppliers | Catalog products | Historical draft invoices | Historical draft bills | Cash transactions |
|---|---:|---:|---:|---:|---:|---:|
| small | 2 | 2 | 3 | 5 | 5 | 5 |
| medium | 5 | 3 | 5 | 20 | 20 | 20 |
| large | 10 | 5 | 8 | 50 | 50 | 50 |

Contacts are named Fictional customer/supplier NN and use `example.invalid` email addresses. Each customer has an ordinary billing profile and version, with fictional address, 30-day terms, company currency and no tax identifier or attestation. Products use the repository's ordinary product/service catalog representation: a real Markdown knowledge document stored through `ICompanyDocumentStorage`, with deterministic prices also used by historical invoice inputs. No separate product entity exists in the current company foundation.

Setup creates six ordinary finance accounts, role mappings, country-neutral accounting configuration, finance approval policy, fiscal periods for the requested years and due-date coverage, and a separate TEST customer-invoice number series. Opening cash is 42,000 and signed equity is −42,000; other openings are zero. Six opening snapshots occur immediately before the start date. Historical unpaid invoices/bills remain drafts; independent cash activity has no invoice/bill allocation and the closing cash snapshot equals opening cash plus persisted cash movements through its as-of date. Manual future transactions remain intact and do not affect an earlier closing snapshot. Historical FIX invoice/bill references are separate from the ordinary statutory number allocator.

Fixtures use ordinary local-source finance rows, so default business reads include them. Run provenance labels them `historical_fixture`, `fixture_setup`, `opening_baseline`, `fixture_master_data`, `fixture_product_catalog`, or `unverified_test_identity`. They do not start simulation time, send provider messages, assert booked journals, or assert live ingestion/delivery acceptance.

Accounting setup stays incomplete until reviewed through ordinary Finance configuration. The test statutory profile is unverified, not attested, and has no organisation/VAT registration number. Run reads calculate current setup requirements using the owning Finance statutory status and P02 policy services. They never fabricate registration facts, skip statutory readiness, or equate populated finance records with statutory invoice readiness.

## Owner APIs

All routes require authentication, matching company context and active owner membership in a persistent test company. Actors are resolved server-side.

| Method | Route | Behavior |
|---|---|---|
| POST | `/api/test-companies/{companyId}/populate` | 202 with the persisted run, including an idempotent replay |
| GET | `/api/test-companies/{companyId}/runs` | Latest 50 persisted runs, newest first |
| GET | `/api/test-companies/{companyId}/runs/{runId}` | Parameters, currency snapshot, initiating actor, correlation, status and current setup requirements |
| GET | `/api/test-companies/{companyId}/runs/{runId}/steps` | Persisted ordered steps, attempts, start/completion timestamps, failures, waiting conditions and actual business record IDs/purposes |

Example body:

```json
{
  "idempotencyKey": "initial-population-2026",
  "templateVersion": "fictional-services/1",
  "seed": 73,
  "size": "small",
  "startDate": "2026-01-01",
  "endDate": "2026-01-31",
  "additionalPopulation": false
}
```

Keys are trimmed and case-normalized. Same key/same normalized parameters returns the existing run; changed parameters return 409. Invalid size/version/date/key/currency returns 400. The first population rejects an existing financial baseline before enqueuing work, while preserving unrelated manual counterparties/documents. It also rechecks the baseline at execution. Subsequent population requires `additionalPopulation: true`, a new key, every prior population completed, the same version/seed/size/currency, and a start date after all previous end dates. Additional history reuses the chart, master data and opening snapshots. Changed fixture openings/chart/authority or closed/locked periods reject additional history. Population never resets a company.

Legacy Finance seed requests and read fallback cannot enqueue seed work for test companies. Explicit replacement returns an actionable policy rejection. The legacy bootstrap execution boundary also rejects test companies; a previously queued legacy seed instruction becomes a permanent failed execution before changing business rows or Finance initialization metadata. Ordinary companies retain the existing seed behavior. Population completion writes ordinary Finance initialization metadata in the same transaction as its final history/provenance.

## Durable execution and recovery

The existing `CompanyOutboxDispatcher` hosted service claims and retries the exact typed topic `company.test_population.requested`, explicitly classified as internal by P02. Production registration resolves Operations' dispatcher and runner, and the Finance fixture service through Application contracts. No sibling Infrastructure dependency or second scheduler is introduced.

Baseline steps are `finance_setup`, `master_data`, `product_catalog`, and `history`. Additional runs have one history step. Request acceptance atomically commits the run, its steps, audit and first instruction. Each business step transaction atomically commits ordinary records, their provenance, completion/audit and the next idempotent instruction. Stable IDs include company/template and deterministic business keys; history IDs include seed/size/dates. Different companies reproduce defined values with isolated identities.

The worker uses a separate DI scope from the outer outbox claim recorder. SQL Server transaction-owned per-company application locks serialize admission, attempt reservation and business application. Attempt reservation survives process interruption; incomplete work rolls back, and the next worker can apply the same step. A completed step is an idempotent no-op, including the window after business commit and before outbox acknowledgement. The outbox's existing claim timeout/retry mechanism handles that window.

Each step permits at most five reserved attempts; the existing outbox may stop sooner according to its configured maximum/classifier. Retry failures retain a bounded, non-secret diagnostic and `outbox_retry` waiting condition. Permanent/exhausted steps require `operator_review`; dependent steps remain waiting for their predecessor. Run reads also inspect the owning outbox terminal outcome, so a dispatcher rejection or lower outbox limit is reported as failed. No manual retry/reset endpoint is exposed. Preserve failed companies for inspection; creating a fresh company is the recovery path where replacement would be required.

Document storage writes use a stable company/document key. An interrupted SQL commit may leave an unreferenced object; retry writes the same object/key and commits its document/provenance. It does not duplicate the catalog. No provider acceptance is inferred from a local storage result.

## Acceptance ledger

The strongest safe surface for this backend prompt is the composed authenticated HTTP host, real EF persistence, real outbox processor and ordinary Finance/document read services. Document storage is controlled in tests; no remote storage/provider acceptance is claimed.

| ID | Flow / finding | Acceptance and regression |
|---|---|---|
| P03-UAT-01 | Queue → worker → ordinary business reads | Actual customers, suppliers, invoices, bills, chart, billing and catalog reads; bounded size/date tests |
| P03-UAT-02 | Finance initially rejected populated records | Required finance policy and initialization metadata now committed with fixture steps; ordinary default reads pass |
| P03-UAT-03 | Legacy seed fallback could overwrite fixtures | Uninitialized test-company reads cannot enqueue seed work; direct legacy replacement rejects before mutation |
| P03-UAT-04 | Partial execution and storage failure | Previous steps retained; failed step shows diagnostics/waiting; bounded automatic retry produces one result |
| P03-UAT-05 | Process interruption after database save | SQL transaction rolls back history/provenance before commit; fresh context/worker recovers without extra opening balances |
| P03-UAT-06 | Concurrent admission/claims and upgrade | SQL Server P02 upgrade preserves records/policy; competing requests and workers share one baseline |
| P03-UAT-07 | Owner/tenant boundaries | Anonymous and active non-owner callers denied; foreign run/steps do not reveal provenance |
| P03-UAT-08 | Existing simulation approval became stale immediately | The invoice review workflow now saves its final evidence before approval binding. Only its own post-creation approval navigation link is excluded from review material; foreign links and changed amounts remain detectable. The real review/decision API flow and approval safety regressions verify this repair. |
| P03-UAT-09 | Additional history alongside future manual cash | Closing balances include only cash activity through their as-of date. The future manual transaction remains untouched; composed API and SQL population tests verify the same result. |

Final command results and evidence filenames are recorded in `status.md`.

## P04–P07 handoff

P04 can consume the routes and DTOs above, including queued/running/retry/failed/completed and predecessor/worker/operator waiting states. Refresh is a read; population requires a deliberate POST with the original key retained through uncertain responses. Display setup requirements separately from run completion. Map record types to ordinary Finance and document routes. P05/P06 can reuse the scoped run/step/provenance entities and exact typed outbox pattern, with their own scenario version and ordinary invoice/approval/provider services. They must enforce P02 policy at execution and retry and retain real provider/mailbox evidence. No R2 scheduling or in-place reset is implemented.
