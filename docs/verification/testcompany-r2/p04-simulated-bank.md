# R2-P04 simulated bank and approved payments

Date: 2026-10-14. P04 implementation complete and locally verified. Integrated R2 release and any external bank sandbox acceptance remain separate.

## Product contract for P07 and P10

The provider key is `test-company-simulated`, mode `simulated`, display name `Simulated bank — no live funds`. It has no HTTP transport or external payment-provider dependency. No external bank sandbox is claimed. Its immutable binding ID is also the native bank connection ID. Binding identity derives from company, execution generation and account; changing outcome/currency or reviving a revoked binding within that generation is refused.

Owner-only, authenticated, company-scoped APIs under `/api/test-companies/{companyId}/simulated-bank`:

- `GET /`: setup/read model, retained bindings and explicit `ExternalSandboxStatus=unavailable`.
- `POST /bindings`: `ConfigureSimulatedBankRequest(AccountId, Generation, Currency, PaymentOutcome)`. Requires an active, unmapped company account. Outcomes are `completed`, `rejected`, `temporary_failure`, `ambiguous`. The service creates the ordinary connection, consent/capability evidence, discovered-account mapping and protected simulation credential.
- `POST /bindings/{bindingId}/revoke`: disables future adapter activity while preserving evidence.
- `POST /transactions`: `InsertSimulatedBankInputsRequest(BindingId, Generation, Inputs)`, where each `SimulatedBankInput` contains `BusinessKey, Amount, Currency, BookedUtc, Reference, Counterparty`.
- `GET /bindings/{bindingId}/transactions`: retained synthetic rows, including payment execution IDs, always labelled simulated. This query remains readable after revocation.

P07 should supply stable receipt keys and exact invoice references through the input contract, then use the ordinary bank feed/import/reconciliation services. Input insertion does not mark an invoice paid. Keys must be lowercase without surrounding whitespace, unique within the binding, nonempty and at most 100 characters; the `payment:` prefix is adapter-reserved. Identical replay returns the original row, including across process restarts; changed content is a conflict. A command takes 1–100 rows; a binding holds at most 10,000. Nonzero values have at most two decimals and absolute value at most 1,000,000 in the bound account currency. UTC booking dates are within one year of insertion. Reference/counterparty are each 1–200 characters. Negative inputs are supported for explicit synthetic debits.

P10 should use normal payment batch creation, beneficiary validation, segregation of duties, approval and execution APIs. The adapter never approves a batch. Every new submission validates the exact persisted execution, approved instruction set, beneficiary data, account/consent/credential and binding. Missing/stale approval, another company/account, a removed configuring owner, revoked binding or obsolete/fenced generation refuses execution. Ordinary companies cannot use this adapter; test companies cannot switch to a live provider.

Completed simulated payments generate one aggregate negative booked row per execution, with provider reference `simulated-payment:{executionId:N}` and stable synthetic transaction identity. The ordinary feed runner imports it. Native settlement requires that exact emitted row and ready native accounting, then calls ordinary bank reconciliation and journal posting. A provider-completed status is distinct from settlement. The aggregate row matches the existing native batch settlement contract; individual approved instructions retain normal payments and allocations.

The rejected outcome has no feed row/payment allocation. Temporary failure is persisted before returning a retryable failure; a subsequent safe submission completes once. An ambiguous response persists its result and reference, then enters ordinary reconciliation; polling recovers it without a new submission. If the worker stops between the simulated commit and native acknowledgement, the dispatcher finds the retained operation and queues status recovery. A retained temporary failure positively establishes non-acceptance and permits only the ordinary bounded retry. Accepted simulation is final; queued work can be cancelled normally, while provider cancellation after completion is refused. No external webhooks are accepted.

The existing live-bank adapter now refuses test-company consent, discovery, health, revocation, feed/balance, submission, poll and cancellation entry points before contacting the provider. Native webhook ingestion also rechecks the retained route before changing execution state. The simulated adapter never delegates to this provider.

Remittance remains an actual email side effect: simulation text is explicit, and current binding plus the separate complete email policy, recipient and sender/credential checks are required. A simulated bank binding never authorizes mail. No live sends are part of this lane's verification.

## Ownership and reset scope

Finance owns the three relational tables, service, binding verifier/route guard, provider, input contract and reset participant. Shared contains the single wire contract. Platform adds only narrowly classified financial dispatch admission through an Application policy; Finance rechecks the actual route. Operations classifies payment submission/poll/cancel topics; remittance uses existing email classification. Existing R1 routes and generation-zero behavior remain intact.

Reset participant key: `finance.simulated-bank`; supported stage: `retire_simulated_bindings`. Preview preserves synthetic input history, native connections and audit, and lists binding retirement as its managed action. Any native payment execution, imported bank source row or running feed lease blocks this adapter-only reset scope. Posted, settled and imported dependencies must be handled by a future explicitly supported owning Finance reset scope; they are never erased here.

Retirement requires an authorized owner, exact fenced generation, drained/reconciled leases and a stable nonempty reset ID. It atomically revokes bindings under the generation lock, preserves evidence and supports replay of the same reset ID. A different reset cannot claim already-retired rows. No reset HTTP endpoint is added by P04.

Migration `20261014065411_AddSimulatedBankR2P04` adds only `simulated_bank_bindings`, `simulated_bank_payments` and `simulated_bank_transactions`, their restrictive native-record foreign keys and company-scoped uniqueness/indexes. It was generated through Persistence.Migrations with API startup in the isolated checkpoint. Unfinished neighboring lane operations were excluded from this migration, then its six generated model blocks were added to the existing P02/P06 snapshot. The later P05 accounting migration retains that combined history. No existing migration ID, table or data was removed.

Native feed synchronization retains its normal date-window, overlap and backfill behavior. Inputs older than the current synchronization window require an ordinary backfill request; insertion itself does not widen a feed's window or post receipts.

## Verification

66 distinct selected checks passed. Results are retained under [evidence/p04](evidence/p04):

| Coverage | Passed | Evidence |
|---|---:|---|
| Simulated setup, finite inputs, isolation/revocation/fence, normal approval/execution/feed/posting, four outcomes and worker restart recovery | 9 | `r2-p04-final.trx` |
| SQL Server upgrade preserving ordinary/R1 records, concurrent input replay, fresh-context durability, fenced retirement/replay, concurrent payment workers and feed identity | 1 | `r2-p04-sql.trx` |
| Native payment batch/domain, bank feed and provider conformance | 31 | `r2-p04-finance.trx` |
| Existing test-company policy/generation regressions | 24 | `r2-p04-regression.trx` plus `r2-p04-policy-final.trx` |
| Existing API/Web wire compatibility | 1 | `r2-p04-wire.trx` |

The 13 provider conformance checks were rerun after adding direct live-bank entry-point guards (`r2-p04-provider-final.trx`); they are included in the 31, not counted twice. The first combined API/SQL run retained nine passing API cases and one SQL failure because sandbox Windows authentication could not generate an SSPI context. The SQL-only rerun outside that sandbox passed against local SQL Express in a uniquely named disposable database, which the test deleted. Two initial regression failures expected the previous generic denial code; current guarded payment/accounting routes return specific denial codes. The corrected assertions both passed in the final policy run. Earlier failing reports are retained for provenance, and their superseding results are identified here.

API and Web builds succeeded through the focused test projects; existing compiler/analyzer warnings remain. EF `migrations has-pending-model-changes` reported no changes. The actual tested migration order is P01, P02, P06, P04, P05. The SQL upgrade starts at P01, seeds ordinary and R1 records, and applies that combined migration sequence. This is not independent acceptance of neighboring lanes.

To avoid concurrent writers and output collisions in the shared checkout, builds/tests used the ignored source checkpoint `artifacts/r2-p04-checkpoint`. [source-manifest.csv](evidence/p04/source-manifest.csv) records equal SHA-256 values for the delivered P04 files, relevant shared dependencies, all five R2 migrations/designers and combined snapshot in the working tree and tested checkpoint. The accounting entity and policy test are neighboring-lane dependencies, not P04 ownership. [binary-manifest.csv](evidence/p04/binary-manifest.csv) identifies the resulting API/Web and test assemblies. Scoped `git diff --check` passed. The working tree contains other uncommitted work; Git HEAD alone does not reproduce this checkpoint.

Reproduction commands and build/model logs are in [verification.md](evidence/p04/verification.md). No external bank sandbox, live funds, live remittance email or accounting-provider execution was used. P07 can consume the receipt input contract above; P10 can consume the setup/read contracts and normal workflow links. P12 still owns integrated acceptance, including all delivered reset participants.
