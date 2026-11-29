# UK domestic VAT candidate: validation record

Date: 5 November 2026. Revision: uncommitted UK bookkeeping and domestic VAT implementation in the Virtual Company workspace.

## Product and scope

Virtual Company is a company-scoped finance web application. This candidate supports GBP, accrual accounting, GB private limited companies, domestic standard-rated sales and fully recoverable domestic purchases. It retains immutable invoice evidence and produces draft nine-box VAT returns. It does not enable HMRC submission or statutory sign-off.

Roles exercised in automated fixtures: company owner/accounting manager and an unauthorized other-company caller. Tests use synthetic identities and documents. Finance service tests use the existing isolated database fixtures; Web checks use bUnit and mocked HTTP. No production data was used.

The UI reference is `../design/references/uk-draft-vat-return-reference.png`, with its adjacent prompt. It is a design target, not a screenshot of the running application. Live browser comparison, SQL Server migration application, and accountant review remain outstanding release checks.

## Acceptance flows and observed evidence

| Flow | Expected outcome | Automated evidence | Result |
|---|---|---|---|
| Configure UK bookkeeping | GBP starter chart; four setup steps; no Swedish legal-profile requirement | `UnitedKingdomBookkeepingTests`, `UnitedKingdomAccountingSetupTests` | Pass |
| Configure UK VAT | Separate candidate pack; six setup steps; GB company number and attested legal profile required; VAT control accounts created | `UnitedKingdomBookkeepingTests`, `UnitedKingdomAccountingSetupTests` | Pass |
| Calculate domestic VAT | £1,000 net sale gives £200 VAT; £120 gross purchase gives £100 net and £20 input VAT | `UnitedKingdomVatPolicyTests` | Pass |
| Issue and retain an invoice | Valid GB evidence creates immutable statutory identity; retry is idempotent; unsupported evidence does not allocate an invoice | `UnitedKingdomStatutoryDocumentTests` | Pass |
| Post invoices and purchases | Matching company-scoped immutable source and tax evidence produce balanced journals; absent or foreign-company source is rejected | `UnitedKingdomVatPostingTests` | Pass |
| Calculate and correct a draft return | Nine boxes, source drill-down, pence in tax boxes, whole-pound basis boxes, reversing credit contributions, repeatable calculation and retained versions | `UnitedKingdomVatReturnTests` | Pass |
| Keep unsupported operations unavailable | Other-company access, unsupported currency, periods before VAT activation, and UK approval/finalization are rejected | UK policy, posting and return tests | Pass |
| Review a draft in the UI | Explicit draft notice, nine boxes and pence; no Swedish export or filing controls | `UnitedKingdomVatWorkspaceTests` | Pass |
| Preserve existing consumers | Existing constructors and integer fields remain; optional UK decimal fields round-trip; approved additive schema changes only | `UnitedKingdomVatWireContractTests`, full Web contract suite | Pass |

Supplier invoice registration and full supplier credit creation use the documented API workflow. A dedicated registration wizard and guided migration of existing bookkeeping companies are not included. Partial credits, previously filed-period corrections and unsupported VAT treatments are not covered by this candidate.

## Issue ledger

| ID | Severity | Finding | Resolution and evidence | Status |
|---|---|---|---|---|
| UK-01 | P1 | Changing integer API filing amounts would break existing consumers | Preserved existing fields/constructors and added nullable decimal fields; full contract suite | Closed |
| UK-02 | P1 | A UK period could include dates before VAT activation | Reject before creating the period; `Uk_period_cannot_silently_include_bookkeeping_before_vat_activation` | Closed |
| UK-03 | P1 | An empty UK ledger could select SEK and Swedish VAT presentation | Reports read configured currency/pack; service rejects SEK for UK VAT; `Uk_period_rejects_swedish_currency_even_before_any_postings` | Closed |
| UK-04 | P2 | Pence assertion assumed a dot decimal separator | Assert parsed rendered values using current culture | Closed |
| UK-05 | P1 | Candidate has no qualified accounting approval or live filing evidence | Keep approval/finalization/submission disabled; controlled pilot and review required before expanding capability | Release gate |
| UK-06 | P2 | Live browser comparison and deployed SQL Server upgrade have not been exercised | Perform with an isolated GB company and the normal migration/startup procedure before deployment | Pending |

## Validation artifacts

- Finance build and final focused regression run: `artifacts/uk-vat-finance-build.log`, `artifacts/uk-vat-finance-tests-final.log` and `artifacts/test-results/uk-vat-finance-final.trx` (52 passed). An earlier broader finance run passed 94 tests before the last period/currency guards; the final selection reruns the affected policy, document, setup and return tests.
- Web build and final setup/reporting UI checks: `artifacts/uk-vat-web-tests-build.log`, `artifacts/uk-vat-web-tests-final.log` and `artifacts/test-results/uk-vat-web-final.trx` (9 passed). Earlier UI checks passed 23 tests, with the remaining locale assertion corrected and rerun successfully.
- Full API wire-contract suite: `artifacts/uk-vat-contract-final.log` and `artifacts/test-results/uk-vat-contract-final.trx` (1,181 passed).
- API build: `artifacts/uk-vat-api-build.log`. EF pending-model check: `artifacts/uk-vat-model-check.log` (no pending model changes).
- Migration: `20261105162251_AddUnitedKingdomVatDraftSupport`. Generated and checked against the model; not applied to a running SQL Server database.

These checks establish the stated technical behavior. They do not establish live HMRC compatibility or professional approval of the accounting policy.
