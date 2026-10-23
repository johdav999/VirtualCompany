# R2-P10 — Finance test setup and customer outcomes

Date: 2026-10-14. Implemented on the existing uncommitted `main` checkout, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. P07/P08/P09 and unrelated work are preserved. This delivery establishes local simulated-bank/native-record acceptance; live provider and P12 release acceptance remain separate gates.

## Delivered surface and mounting

### Current-checkout completion — 2026-10-18

The existing P10 implementation is reverified against the current combined checkout. A remaining definite-refusal recovery defect (P10-09) was reproduced and repaired: HTTP 400/409 cleared browser storage but left the component locked to its rejected command. The shared Finance submit helper now discards that local command after clearing storage and checking cancellation, preserving the editable inputs and visible refusal. All six owning submission paths use it; uncertain responses still retain exact original request keys/bodies and actor/company scope.

All **1,235 Web tests**, **21 focused bank/customer backend tests** and the **current Finance wire test** pass. API/UAT build passes with zero warnings/errors; Web compiles through the focused tests. Six new rendered cases fail before and pass after the repair. Fresh current-API Chrome flows verify native invoice approval, partial/full receipts, overdue, independent supplier-batch approval, simulated provider completion followed by ordinary feed/settlement, exact replay, revoked/foreign refusal and correction, plus English/Swedish desktop/mobile. The [dated evidence packet](evidence/p10-2026-10-18/verification.md) and [UAT ledger](evidence/p10-2026-10-18/uat.md) preserve outcomes, build identities, the harness hydration correction and completed host cleanup. Existing generated reference/layout and P09/P11 ownership are preserved; no migration or parent mounting patch is needed. External accounting-provider and P12 acceptance remain separate gates.

### Original delivery

The existing P10-owned customer invoice card links to `/settings/test-company/finance?companyId=…`. The new owner-only `TestCompanyFinance` page mounts `TestCompanyFinanceSetup`, `TestCompanyCustomerScenarios` and `TestCompanyFinanceExecution`. The P09 parent already mounts the customer card, so no parent or Settings-hub patch is required. P12 may use this completed route/card link directly. P11 schedule/reset controls remain separate.

The original customer draft/generation, approval, issue and delivery controls remain intact. Their context changes now clear transient busy/private inputs and restore actor/company-scoped pending commands; access loss clears the owning surface and recovery scope. The new Finance panels retain immutable original bodies/keys, company, account, generation, date and revision through uncertainty and ordinary refresh. Cancellation prevents an obsolete response from changing the next scope. A permission refusal in any Finance panel removes the entire page's private panels. The common Finance problem mapper now preserves HTTP status without changing its existing exception subtypes or safe messages.

Bank setup reads native active account choices and persists actual P04 simulated bindings, selected outcome, generation and account currency. Revocation/readiness remain server decisions. Receipt controls show native account names, actual issued invoice numbers/currency/balances and the P07 UTC business date. Partial receipts default to an editable amount leaving a balance; full receipts use the current remainder. Overdue omits receipt/binding fields and explains ordinary reminder preparation without email. Retained commands display actual remaining balance/settlement, original input amounts/references, step explanations and ordinary invoice, payment, allocation, reconciliation, journal, approval and collections links. A run's displayed balance is the **current** invoice balance; later receipts can reduce an earlier partial run's remaining balance to zero.

One bounded synthetic input can be inserted through the P04 API. Synchronisation targets only the selected binding's real checkpoints; synthetic input and native import/posting remain distinct. Supplier batches are selected from ordinary Finance data. Unapproved or changed instructions/bindings refuse execution visibly. Human decisions and settlement stay on the normal payment-batch page; simulation never grants mail authority or moves real funds. Adapter completion and native settlement/posting have separate labels and evidence.

Accounting capability, bind/revoke, journal-export queue/history and execution views consume P05. Existing connection/committed-journal IDs and exact revisions are used; no credential entry, frontend environment-authorisation flag or provider wizard is added. Fortnox test-organisation capability is explicitly unavailable in the local environment. Normal connection/journal/approval links remain available. Successful external binding/export UAT requires the supplied operator-authorised organisation and credentials.

## Actual contracts

`FinanceApiClient.TestCompanies.cs` uses the existing company/correlation transport, cancellation, safe problem handling and Shared DTOs. No wire shape, service registration or schema is added.

| Existing authenticated API | Consuming surface |
|---|---|
| `/api/test-companies/{companyId}/simulated-bank`, `/bindings`, `/bindings/{id}/revoke`, `/transactions`, `/bindings/{id}/transactions` | Setup, finite feed inputs and retained simulation evidence |
| `/api/test-companies/{companyId}/accounting`, `/binding`, `/binding/revoke`, `/operations`, `/exports`, `/exports/{id}/execute` | Truthful capabilities, verified binding/revision and ordinary approved export workflow |
| `/api/test-companies/{companyId}/customer-scenarios/setup`, root and `/{id}/resume` | Native receipt/overdue commands, history and recovery |
| Existing native bank connections/feed/reconciliation and payment batch/execution APIs | Account choices, current approval, feed import and normal settlement links |
| Existing `/api/test-companies/{companyId}/execution` | Actual generation/lifecycle |

## Browser-discovered prerequisite repairs

The native bank connection has a unique company/provider/institution identity. P04 gave every simulated account the literal institution `simulated`, so configuring a second account raised a database error. New connections now use a deterministic institution derived from the binding ID, which already includes company/account/generation. The guard still recognises the original retained legacy institution for the exact persisted binding; payment submission compares the requested institution with the actual approved connection. No index, entity, migration or previous record is rewritten. Multi-account isolation/revocation, legacy submission/restart and SQL uniqueness are covered.

The normal payment-batch page lacked an interactive render mode while the app router is static. Approve/settle buttons rendered but their handlers never ran. Adding `InteractiveServer` activates its existing native actions; the browser verifies an independent approval and ordinary bank-row settlement. No approval or settlement implementation was bypassed.

## Reference, verification and evidence

The [written reference prompt](../../design/references/test-company-r2-finance-reference-prompt.md) preceded built-in ImageGen generation of the [reference](../../design/references/test-company-r2-finance-reference.png). The real UI preserves the existing shell/test badge and follows its white rounded panels, pale background, two-column setup/forms, explicit modes, wrapping evidence and mobile stacking. Actual native values and provider availability replace illustration values.

| Scope | Accepted result | Evidence |
|---|---|---|
| Full Web suite | 1,191 passed | `evidence/p10/p10-web-polish.trx` |
| Final owning customer/Finance and native payment UI checks | 20 passed, included in the full suite count | `p10-native-ui-final.trx` |
| Web/API wire composition and wire authority | 1,111 passed | `p10-wire-final.trx` |
| P04/P07 composed backend regression, multi-account/legacy recovery | 21 passed | `p10-finance-backend-final.trx` |
| SQL upgrade, concurrent inputs/workers, retained R1 records, payment evidence and multi-account identity | 1 passed | `p10-sql-final.trx` |
| API, Web, UAT host compilation | Passed | Test/build logs in `evidence/p10` |

**2,324 distinct passing tests**, without recounting focused/preliminary reruns. Locale text was subsequently clarified to identify the server's current UTC business date and the 16 owning cases rechecked. The final native interactivity repair passed the 20-case affected-surface check; browser proof is stronger than a static render-mode assertion. No valid test was skipped or weakened.

The [UAT ledger](evidence/p10/uat.md) records final browser acceptance and prior failures. Final Chrome artifacts live under `evidence/p10/final-browser`; source/build identity is `evidence/p10/checkpoint.json`. A disposable native supplier bill was approved through ordinary review, customer invoices through ordinary version-bound approval, and a supplier batch through an independently configured approver. A declared fictional cash balance supplies the ordinary cash-readiness prerequisite. Only the disposable test clock advances to the native approved execution date so its future feed row can be imported; this is not a product clock override or real-time provider acceptance.

The first attempt exhausted disk while copying stale build caches; only the new failed P10 copy was removed. Verification then used the current repository outputs with owned hosts stopped during compilation. The SQL sandbox failed Windows SSPI and its successful rerun used the uniquely named disposable local SQL Express database, deleted by the test. Web runtime requires the previously demonstrated Windows DPAPI/Event Log access. Separate owner/approver Web hosts prevent development-header mixing. Runtime PIDs, health, logs and exact browser state are retained. No unrelated process or shared company/database was reset.

No live banking, accounting-provider write, real mail receipt or statutory approval is claimed. The local adapter/native posting result, operator-authorised accounting-provider acceptance, R1 receipt gates and P12 integrated release decision remain distinct.
