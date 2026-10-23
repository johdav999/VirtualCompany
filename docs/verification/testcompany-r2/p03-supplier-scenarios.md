# R2-P03 — supplier scenarios through ordinary ingestion

Date: 2026-10-14. Status: implemented and locally accepted; 125 distinct selected tests passed, including SQL upgrade/concurrency/recovery. Live-provider acceptance remains separate. Scope: P03 backend only; P09 owns browser controls. Live mailbox receipt is a separate, blocked acceptance gate under the selected local-only mode.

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

| Check | Result | Evidence |
|---|---|---|
| New composed scenarios and negative/recovery cases | 9 passed | [TRX](evidence/p03/r2-p03-scenarios.trx) |
| Existing supplier, generation, extraction, review, mailbox-provider and wire-authority regressions | 90 passed | [TRX](evidence/p03/r2-p03-regression.trx) |
| Owning Finance credit-sign, supplier accounting and expense-posting policies | 18 passed | [TRX](evidence/p03/r2-p03-finance.trx) |
| Existing Web/API wire composition | 1 passed | [TRX](evidence/p03/r2-p03-wire.trx) |
| Owning Mailbox suite | 5 passed | [TRX](evidence/p03/r2-p03-mailbox.trx) |
| API and composed test build | Passed | [Build/test log](evidence/p03/artifacts-r2-p03-checkpoint.log) |
| Web build | Passed, zero errors; 19 existing warnings | [Log](evidence/p03/artifacts-r2-p03-web.log) |
| Six captured PDFs, text checks and rendered inspection | Passed: readable, correct dates, references, amounts, credit signs and duplicate label | [PDFs and PNGs](evidence/p03/pdfs) |
| SQL upgrade, concurrent claims and fresh-host recovery | 2 passed with the corrected integrated migration history | [Final TRX](evidence/p03/r2-p03-sql-accepted.trx), [log](evidence/p03/sql-accepted.log) |
| EF pending-model check on integrated checkpoint | No pending model changes | [Log](evidence/p03/model-integrated.log) |
| Supplier/generation rerun after shared schema integration | 28 passed; subset of the 125 distinct tests | [TRX](evidence/p03/r2-p03-integrated-regression.trx) |

The first SQL attempt encountered sandbox SSPI authentication failure. Running outside that boundary exposed concurrent R2 migration work: first a pending-model guard, then duplicate `simulated_bank_bindings` creation in P04/P05. The owning lane corrected the P05 migration; P03 consumed and rebuilt that correction without editing shared migration history. Both final SQL tests passed, covering retained R1 data, concurrent same-key requests, exactly two deliberate duplicate sends, ambiguity and fresh-host recovery without resending. The new test fixture's premature database cleanup was also corrected. Earlier failed packets are retained as diagnosis history; `r2-p03-sql-accepted.trx` is the final result. No warning was suppressed and no shared database was reset.

The shared checkout was changing during builds. Verification therefore used a private source checkpoint, with all 21 P03-owned source/test files byte-checked against the working checkout afterward. Source manifests retain the initial, schema-integrated and final checkpoints; only the SQL fixture changed in P03 after the initial 123-test pass. The task's central Operations/Finance registrations remain present once in the shared checkout. Base commit is `198bb02d0e381fb3328f9b23abcf7fbe0697872d`; the complete uncommitted source is required, not that commit alone. [Checkpoint metadata](evidence/p03/checkpoint.json), [final source hashes](evidence/p03/source-manifest-final.txt), [owned paths](evidence/p03/p03-owned-paths.json) and [commands](evidence/p03/commands.md) identify the evidence. Existing compiler warnings and unrelated global whitespace findings were not changed; the focused P03 tracked-source whitespace check passed.

Test transport evidence does not establish live supplier receipt, external-provider acceptance or integrated R2 release acceptance. P09 can consume these implemented routes; P06 consumes the typed executor after its own scenario integration. The shared status document remains owned by the integration coordinator to avoid racing other active lanes.
