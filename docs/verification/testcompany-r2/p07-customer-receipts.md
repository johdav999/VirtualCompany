# R2-P07 customer receipts and overdue follow-up

Date: 2026-10-14. Implementation complete and locally verified. All receipt outcomes are explicitly **simulated**. Browser controls belong to P10; integrated release acceptance belongs to P12.

## Delivered behavior

Owners can link an existing native-issued, booked customer invoice to three finite version-1 scenarios:

| Scenario ID | Outcome |
|---|---|
| `customer_partial_receipt` | 1–5 positive synthetic inputs reduce the ordinary outstanding balance and leave a balance open. |
| `customer_full_receipt` | 1–5 inputs settle through ordinary payment allocations, bank reconciliation and journal posting. Multiple inputs are supported. Insufficient inputs retain a truthful underpayment state. |
| `customer_overdue` | An invoice whose real due date has passed receives an ordinary collection case and reminder draft, including the policy's required approval. No reminder is sent by this scenario. |

Each identity includes version `1` and the immutable definition hash returned by setup and P01's capability catalogue. Native issue and current approval remain prerequisites: P07 does not manufacture an issued invoice or approve a draft. The existing R1 draft/approval/issue commands remain available for creating the intended invoice.

Receipt insertion consumes P04's `ITestCompanyBankService.InsertAsync` contract. Binding identity scopes the input to company, generation and account; retained run identity and input index scope the synthetic transaction. The worker requests ordinary feed synchronization, finds the exact imported source identity in the bound account, then executes ordinary payment creation, allocation and bank reconciliation. Allocation, settlement journals, bank links and the step checkpoint commit in one serializable transaction. Invoice paid status is never written by P07.

Remaining balance comes from `ICustomerCollectionsService.GetOpenBalanceAsync`, which exposes the existing ordinary allocation/correction/reversal calculation. `FinanceInvoice.PaidAmount` is a provider snapshot and is not native receipt authority. Successful results retain native invoice/draft/approval, synthetic input, imported bank transaction, payment, allocation and journal references, with real application links for ordinary records.

Reference/account/currency/value-date/source mismatches wait for ordinary reconciliation review. Account currency mismatches are refused by P04 before insertion. Overpayments roll back payment/allocation/posting through ordinary Finance validation while preserving the original synthetic/feed evidence. Underpayments are actually reconciled and retain the true remainder; use a new scenario to receive that remainder. An externally reconciled bank row is not allocated a second time. Identical command replay returns the retained run; changed content under its key is refused.

The command requires today's explicit UTC business date. Receipt booking/value date is that date at UTC midnight. Overdue preparation consumes ordinary current due-date, collection-stage, materiality, dispute, hold and customer-exception rules. It does not change an invoice due date or the SMTP clock. Internal preparation works with email permission disabled. Sending uses the separate ordinary reminder approval/outbox/destination policy; the scenario never queues a send.

## API and P10 handoff

Authenticated, company-scoped, owner-only routes under `/api/test-companies/{companyId}/customer-scenarios`:

- `GET /setup`: current UTC business date, immutable scenario identities, actual readiness/reason codes, up to 100 native invoices with ordinary remaining balances, P04 bank setup, and collection-policy readiness.
- `POST /`: queue `RunTestCompanyCustomerScenarioRequest`; returns `202` and the persisted run projection.
- `GET /`: latest 50 runs; pure reads with current balances and retained decisions.
- `GET /{runId}`: run evidence and current settlement projection.
- `POST /{runId}/resume`: queue another bounded observation of the same run. Obsolete/fenced generations are refused.

The single wire definition is `Shared/Contracts/Finance/TestCompanyCustomerScenarioContracts.cs`. Request fields are `IdempotencyKey`, `Generation`, `Scenario`, `InvoiceId`, `BusinessDate`, nullable `BindingId`, and `Receipts`. Each receipt has `Amount`, `Currency`, `Reference`. The reference must be the intended invoice's exact number for automatic matching. Partial/full scenarios require a binding and 1–5 receipts; overdue requires null binding and an empty receipt list. Keys are normalized to lowercase and bounded to 100 characters; amounts are positive, at most 1,000,000, with at most two decimal places. Conflicts and actionable policy/setup errors return HTTP `409` with `code`; unauthorized callers receive `403`.

The result includes actual `RemainingBalance`, ordinary `SettlementStatus`, per-step status/decision/explanation, related record IDs and application paths, and `Mode=simulated`. Full underpayment adds a `remaining_balance` decision. Exhausted durable instructions project `dispatch_recovery_required` with guidance to repair and resume. Queries do not repair state or append audit records.

Finance owns `ITestCompanyCustomerScenarioService`, the concrete coordinator, dispatcher, typed scenario adapters and reset participant. The outbox topic is `company.test_customer_scenario.requested`; the payload is `TestCompanyCustomerScenarioRequestedMessage(CompanyId, RunId, Generation)`. Operations adds only Application-contract dispatch and internal-workflow classification. P04 adapter implementation and P03 supplier generation are unchanged.

## Schedule and reset integration

All three scenarios implement P01's descriptor/typed-executor contracts and P06's `ITestCompanyScheduledScenario`. `TestCompanyCustomerReceiptScheduleInput` extends the shared typed schedule input with discriminator `kind=customer_receipt`. The actual registered identity/hash must be used. Each occurrence validates owner, native invoice, current generation/binding, balance and policy; execution uses the current UTC business date. The occurrence's exact business key is retained as the run key, allowing P06 to recover a lost dispatch acknowledgement without creating another run. P06 implementation was not edited.

Reset participant: `finance.customer-receipts`. Preview retains run/record evidence and explicitly blocks native-issued, receipt, reconciliation or overdue dependencies with `customer_receipts_issued_or_reconciliation_dependencies_require_fresh_company`. The public reset preview supplies its existing fresh-company alternative. Quiesce refuses unsupported dependencies. No issued document, allocation, bank row, posted journal, reminder or audit is erased.

Generation admission, current owner, actual binding and company scope are checked at command and worker entry. Settlement and overdue commits hold the SQL generation lock and recheck current state. Revoked bindings, foreign invoices/accounts and obsolete generations cannot post receipts.

## Native feed repair

SQL verification with retries enabled found that the ordinary bank-feed runner opened claim/page transactions outside EF's execution strategy. Both database-only transaction units now execute through the configured strategy. Provider reads remain outside the retry unit. A lost claim commit acknowledgement recovers the same owner token. A retried page checks the expected phase, page number and cursor hash before applying its retained provider response, preventing an acknowledged-lost page from being applied under the next cursor/phase.

The SQL test injects actual post-commit timeout failures for both claim and page, then verifies exactly one imported receipt. It also interrupts the receipt checkpoint before commit, proves rollback, restarts the worker and competes claims before verifying one payment/allocation/bank link and the correct remaining balance.

## Verification and provenance

**88 distinct checks passed:** 67 composed API/architecture/regression cases, 20 focused Finance cases, and one SQL Server scenario. See [evidence/p07](evidence/p07/verification.md) for reproduction commands and report precedence.

| Scope | Evidence |
|---|---|
| 10 customer scenario cases and 9 P04 bank cases after the final integration fixes | `p07-final-api.trx` — 19 passed |
| R1 native invoice, P01 generation, P06 schedule, P08 reset and dependency-injection regressions | `p07-api-regression.trx` — 66 passed; its one outbox test failure is superseded by `p07-final-api.trx` |
| Ordinary collections/balance/isolation, feed and foreign-currency settlement policies | `p07-finance-final.trx` — 20 passed |
| SQL migrations/current schema, concurrent commands/claims, lost commit acknowledgements, rollback and restart | `p07-sql-final.trx` — 1 passed |
| API/Web compilation | `r2-p07-sql-build.log`, `r2-p07-web-build.log` — succeeded |
| EF model | `r2-p07-model-final.log` — no pending model changes |

No P07 migration is needed: lifecycle, generation, definition, steps and associations reuse the existing relational run tables, and synthetic input identity reuses P04's tables. No entity configuration or model snapshot was changed. SQL applied the combined current migration history in a unique disposable local SQL Express database and deleted it afterward. This does not claim a separate upgrade acceptance for neighboring lanes.

Working branch: `main`; base HEAD `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. R1, P01/P04 and other concurrent changes remain uncommitted; HEAD alone does not reproduce this implementation. Validation used the isolated source checkpoint `artifacts/r2-p07-checkpoint`, with reduced compiler concurrency after Roslyn access-violation crashes in generated migration projects. [source-manifest.csv](evidence/p07/source-manifest.csv) records equal working-tree/checkpoint SHA-256 values for all 18 P07 changed paths plus relevant contracts, provider/settlement dependencies, project files and the combined migration/model state. [binary-manifest.csv](evidence/p07/binary-manifest.csv) identifies built/tested assemblies. Scoped diff checks and owned-file whitespace checks passed.

Initial compilation, balance-projection, sandbox SSPI, feed retry-strategy and outbox test-clock failures are retained for provenance. The final reports above supersede them. The first EF invocation encountered an unwritable default key-ring path; the successful check used a repository-local key-ring directory. No production database or live provider was contacted.

R1 G01 supplier receipt/extraction and G02 customer recipient receipt remain external acceptance gates. No external banking sandbox, real money movement, live reminder or live invoice email was used. P10 can implement browser controls against these actual APIs; P12 still owns integrated acceptance and operations/release decisions.
