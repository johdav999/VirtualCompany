# UK VAT pilot validation record

Date: 5 November 2026. Product: Virtual Company web finance workspace. Revision: uncommitted pilot implementation following the domestic VAT candidate.

## Environment and roles

- Finance services: isolated SQLite fixtures with synthetic GBP journals and an owner membership. Provider responses are deterministic test doubles; no HMRC credentials or live tax records are used.
- HTTP authorization: the repository's composed API test host, with owner, employee and unowned-company cases.
- UI: bUnit with fixed transport fixtures, including the existing GB legal-profile flow, upgrade preview and supplier-registration interaction.
- Visual inspection: actual bUnit-rendered component HTML in headless Chrome with application/component styles. Desktop and narrow captures are in `artifacts/uk-pilot-uat/`. This is an offline rendering substitute, not an authenticated browser session connected to the API/HMRC.
- Design reference: `../design/references/uk-vat-pilot-reference.png`, generated from the adjacent written prompt using the built-in image tool.

## Acceptance flows

| Flow | Acceptance and observed evidence | Result |
|---|---|---|
| Prepare UK legal profile | An existing UK bookkeeping company opens the GB six-step profile editor through the upgrade link; its existing chart is retained. `Existing_uk_bookkeeping_company_can_prepare_its_vat_legal_profile` | Pass |
| Upgrade bookkeeping | Missing profile blocks preview; completed profile plus suitable VAT accounts allows an effective-date upgrade. Old policy selection remains and the new roles point at the reviewed accounts. `Uk_guided_upgrade_preserves_old_selection_and_adds_reviewed_vat_roles` | Pass |
| Review upgrade | Apply is unavailable until preview and confirmation; changing the date clears the review. `Upgrade_requires_review_and_confirmation_and_invalidates_when_date_changes` | Pass |
| Register supplier invoice | The selected source bill, imported authority, explicit attestation and exact £100 net/£20 VAT/£120 gross values are sent only after review, then an evidence receipt is shown. `Supplier_evidence_requires_review_then_registers_the_selected_source_and_exact_amounts` | Pass |
| Prepare a quarter and submit | A July–September fixture retains £200.11 output, £20.03 input and £180.08 net VAT. Duplicate queuing creates one request; repeated dispatch calls produce one provider POST. Receipt is retained while the source return stays calculated. `Hmrc_quarter_review_queue_receipt_is_idempotent_and_does_not_finalize_live_return` | Pass |
| Handle uncertain outcome | A lost POST response enters reconciliation; dispatch never resends it. Retrieval must match the period and all nine amounts. `Hmrc_unknown_outcome_is_never_resent_and_reconciliation_compares_all_boxes` | Pass |
| Recheck reviewed evidence | Missing declaration and foreign-company requests are rejected. A journal added after review prevents dispatch. `Hmrc_declaration_stale_review_and_foreign_company_are_blocked_before_dispatch` | Pass |
| Authorize and isolate | PKCE/state binds company and user; wrong/replayed state is rejected; token is encrypted; disconnect clears access. API role and company authorization also pass. | Pass |
| Preserve clients | Full Web/API contract suite passes; no prior wire baseline was changed for the pilot. | Pass |

## Issue ledger

| ID | Severity | Finding | Resolution / evidence | Status |
|---|---|---|---|---|
| UKP-01 | P1 | Retrying an uncertain POST could duplicate a sandbox filing | Durable sending state; unique company/VRN/period boundary; no automatic resend; exact retrieval reconciliation test | Verified |
| UKP-02 | P1 | Evidence or reviewer authority could change after review | Worker rechecks current return hash, supersession, membership, connection and open obligation before POST | Verified by focused stale-evidence test and code inspection of membership guard |
| UKP-03 | P2 | A narrow offline capture clipped form content | Explicit minimum sizing, wrapping and button width constraints; final Chrome captures use explicit 1600px desktop and 390px mobile viewport emulation. Both report no overflowing elements; mobile document and viewport widths both equal 390px. | Verified in offline rendering |
| UKP-04 | P1 | Simulation/demo policy would block a queued external request late | Reject those companies before connecting/queuing; retain the existing outbox boundary | Implemented; regular-company integration fixtures pass |
| UKP-05 | P1 | Live provider and deployment-specific fraud-header evidence unavailable | Feature disabled until configured; no production endpoint; documented required HMRC/test-user and hosting review | External validation pending |

## Build and test artifacts

- Finance: `artifacts/uk-pilot-finance-build.log`, `uk-pilot-finance-tests-final.log`, `artifacts/test-results/uk-pilot-finance-final.trx` — 25 passed.
- API: `artifacts/uk-pilot-api-tests-build.log`, `uk-pilot-api-tests.log`, `artifacts/test-results/uk-pilot-api.trx` — 2 authorization/integration tests passed.
- Web: `artifacts/uk-pilot-web-test-build.log`, `uk-pilot-web-tests-final.log`, `artifacts/test-results/uk-pilot-web-final.trx` — 15 focused tests passed. After the final sizing-only refinement, all three affected render/interaction tests passed again (`artifacts/uk-pilot-ui-polish.log`, `artifacts/test-results/uk-pilot-ui-polish.trx`).
- Visuals: `artifacts/uk-pilot-uat/pilot-desktop-final.png` and `pilot-mobile-final.png`, with adjacent `*-metrics.json` viewport/overflow evidence. These captures were visually inspected after the final refinement.
- Compatibility: `artifacts/uk-pilot-contract-build.log`, `uk-pilot-contract-tests.log`, `artifacts/test-results/uk-pilot-contract.trx` — 1,181 passed.
- Migration: `artifacts/uk-pilot-migration.log`, `uk-pilot-model-check.log` — generated two sandbox tables; no pending model changes. Existing EF/model and nullable/analyzer warnings remain unrelated to this feature.

VSTest could not connect to its local testhost inside the workspace sandbox. The same focused tests passed outside that verified process boundary. Headless Chrome likewise required execution outside the sandbox to write captures.

## Remaining release evidence

No running SQL Server database was upgraded, and SQL Server concurrent claims were not exercised. No actual HMRC authorization, fraud-header validation, obligation retrieval or submission was performed. Application credentials, a sandbox test user, deployment-specific fraud evidence and the normal outbox worker are needed for that run. Accountant review remains required before production tax use. Physical mobile-device validation and a complete authenticated browser journey remain outstanding; offline captures and component tests do not claim those results.

For configuration, supported assumptions and recovery limits, use [the pilot guide](uk-vat-pilot.md).
