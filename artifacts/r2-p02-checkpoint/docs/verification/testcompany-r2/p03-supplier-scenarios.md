# R2-P03 — supplier scenarios through ordinary ingestion

Date: 2026-10-14. Scope: P03 backend only. Verification results are recorded below; P09 owns browser controls. Live mailbox receipt is a separate, blocked acceptance gate under the selected local-only mode.

## Contracts and behavior

Owner-authorised routes under `/api/test-companies/{companyId}/supplier-scenarios`:

- `GET /capabilities`: six version-one definitions, hashes, limits, expectations and prerequisites.
- `POST /`: `RunTestCompanySupplierScenarioRequest(Scenario, Version, Generation, Input, NetAmount, PurchaseReference?, OriginalBillId?)`.
- `GET /` and `GET /{runId}`: pinned inputs/definition, generation, expected outcome, observed outcome and the ordinary supplier run/step/record evidence.

`Input` is the existing `SendTestCompanySupplierBillsRequest`. Its positional constructor and the legacy `/supplier-bills` API are preserved. PDF download and explicit observation remain on `/supplier-bills/{runId}/pdf/{stepKey}` and `/supplier-bills/{runId}/observe`. Reads do not scan or mutate. Observation recovers the retained run generation, never silently upgrades stale work.

| Scenario key | Inputs and expected ordinary result |
|---|---|
| `normal` | Signed positive invoice, purchase reference, ordinary human approval; `approved_bill` |
| `duplicate` | Count one means one business invoice and two deliberate send steps. The second PDF is labelled as a duplicate copy but retains supplier, invoice number, amount, currency and dates. Ordinary duplicate detection blocks it; `duplicate_review` |
| `missing-reference` | Omit the request reference. The PDF explicitly declares the missing purchase reference and ordinary extraction persists its validation blocker; `missing_purchase_reference` |
| `high-value` | Total must exceed current Finance bill approval threshold in its approval currency. The owning intake policy persists `high_value_review`; ordinary approval cannot bypass the unresolved finding |
| `credit-note` | Count one; an approved original native supplier invoice in the same company, with matching supplier/currency and sufficient amount, is required. Negative net/VAT/total, original invoice reference and native supplier-credit kind survive extraction and human review; `approved_credit_note` |
| `overdue` | Explicit past due date remains unchanged through ingestion and the ordinary native overdue state after review; `approved_overdue_bill` |

All scenarios use the existing guarded, durable sender/receiver route, renderer, scanner, extractor, review and native bill promotion. No generator inserts bills or approves a business decision. A worker retry cannot create a new intentional message. Each message has a retained immutable PDF and its own submission checkpoint; identical command replay returns the original run and changed parameters conflict.

The exception cases report `ObservedOutcome = expected_exception_observed` only when the linked ordinary bill actually contains the matching validation finding and no operational bill was promoted. Their run remains `waiting`, with the precise review condition; this is not financial completion. A human rejection is retained as a failed/rejected scenario. Normal/credit/overdue completion requires ordinary approval records. Payment/posting completion is not claimed.

## Bounds and persistence

Version is exactly 1; generation is explicit and nonnegative. Count is 1–5, except duplicate/credit require one business invoice. Net is 1.00–1,000,000.00, at most two decimals, with deterministic 25% scenario VAT. Purchase reference is 1–48 ASCII letters/digits/hyphens and required except for missing-reference. Only credit accepts an original bill ID. Supplier names retain the R1 1–60 printable Latin-character bound and currency must match the company. Invoice/due dates retain the ordered 0–90-day term, with scenario dates within the past 365 and next 90 days; overdue due date must precede today's UTC business date. Replay does not reinterpret the original business dates. No host/provider clock is advanced.

The existing relational run/step/provenance tables hold lifecycle, generation, identities, attempts, outcomes and record links. Immutable parameters, scenario definition/hash and original invoice-number snapshot are retained in run JSON. Extracted purchase reference, document kind and original reference use existing relational `DetectedBillField` records. **P03 introduces no entity/model change or migration.** Other R2 lanes own their schema checkpoints.

## Native capability repairs

Finance intake now retains purchase-reference and credit/original-reference evidence. Signed credit VAT is checked by magnitude, while unidentified negative invoices, positive credit totals and missing original references remain blocked. Ordinary human review checks the original supplier, company, currency and credit amount before promoting a native credit note. Native accounting carries the original bill into its accounting profile and requires the original posting before posting an ingested credit.

Duplicate detection also checks pending detected bills, scoped by company, supplier, invoice identity, amount and currency, excluding the same source attachment. This closes the gap where two copies arrived before either had been approved. Mailbox byte-hash deduplication is preserved. Payment-reference extraction excludes the separate purchase-reference label.

## Generation, reset and integration ownership

P01 execution envelopes, admission, owner rechecks, mailbox binding/policy rechecks and submission reconciliation remain authoritative. The typed executor is `ITestCompanyScenarioExecutor<RunTestCompanySupplierScenarioRequest, TestCompanySupplierScenarioRunDto>` with envelope key equal to `Input.IdempotencyKey` and matching generation. Its family identity is `supplier-scenarios/1`; six descriptors expose `supplier-{scenario}/1` and each run retains its exact definition. P06 must supply the current owner execution context and the immutable occurrence/request identity.

Operations registers the supplier scenario service, typed executor/descriptors and `supplier-scenario-history` reset participant. Finance registers `IBillIntakeReviewPolicy`. No new outbox topic or DbContext hub registration is required. The API controller is transport-only; wire shapes live only in Shared.

The reset participant preserves supplier runs, PDFs, message/extraction links and audit. It blocks pending dispatch, unresolved submissions and received/native Finance dependencies until an owning reset implementation can account for them. Its only supported restore/recovery stage is `preserve-supplier-history`, with a current fenced generation and owner. It never deletes provider mail or financial records. P08 must combine this with the central execution boundary and owning Mailbox/Finance participants; P03 does not claim that an ingested/posted supplier company can already be reset.

## Verification

Verification is in progress. The final evidence table and exact source checkpoint will be added after the focused and regression checks finish. Test transport evidence does not establish live supplier receipt, external-provider extraction or release acceptance.
