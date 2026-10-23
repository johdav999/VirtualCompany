# R2-P04 simulated bank and approved payments

Date: 2026-10-14. Implementation and verification in progress; this is not a release acceptance declaration.

## Product contract for P07 and P10

The provider key is `test-company-simulated`, mode `simulated`, display name `Simulated bank — no live funds`. It has no HTTP transport or external payment-provider dependency. No external bank sandbox is claimed. Its immutable binding ID is also the native bank connection ID. Binding identity derives from company, execution generation and account; changing outcome/currency or reviving a revoked binding within that generation is refused.

Owner-only, authenticated, company-scoped APIs under `/api/test-companies/{companyId}/simulated-bank`:

- `GET /`: setup/read model, retained bindings and explicit `ExternalSandboxStatus=unavailable`.
- `POST /bindings`: `ConfigureSimulatedBankRequest(AccountId, Generation, Currency, PaymentOutcome)`. Requires an active, unmapped company account. Outcomes are `completed`, `rejected`, `temporary_failure`, `ambiguous`. The service creates the ordinary connection, consent/capability evidence, discovered-account mapping and protected simulation credential.
- `POST /bindings/{bindingId}/revoke`: disables future adapter activity while preserving evidence.
- `POST /transactions`: `InsertSimulatedBankInputsRequest(BindingId, Generation, Inputs)`, where each `SimulatedBankInput` contains `BusinessKey, Amount, Currency, BookedUtc, Reference, Counterparty`.
- `GET /bindings/{bindingId}/transactions`: retained synthetic rows, including payment execution IDs, always labelled simulated. This query remains readable after revocation.

P07 should supply stable receipt keys and exact invoice references through the input contract, then use the ordinary bank feed/import/reconciliation services. Input insertion does not mark an invoice paid. Keys must be unique within the binding, nonempty and at most 100 characters; the `payment:` prefix is adapter-reserved. Identical replay returns the original row, including across process restarts; changed content is a conflict. A command takes 1–100 rows; a binding holds at most 10,000. Nonzero values have at most two decimals and absolute value at most 1,000,000 in the bound account currency. UTC booking dates are within one year of insertion. Reference/counterparty are each 1–200 characters. Negative inputs are supported for explicit synthetic debits.

P10 should use normal payment batch creation, beneficiary validation, segregation of duties, approval and execution APIs. The adapter never approves a batch. Every new submission validates the exact persisted execution, approved instruction set, beneficiary data, account/consent/credential and binding. Missing/stale approval, another company/account, a removed configuring owner, revoked binding or obsolete/fenced generation refuses execution. Ordinary companies cannot use this adapter; test companies cannot switch to a live provider.

Completed simulated payments generate one aggregate negative booked row per execution, with provider reference `simulated-payment:{executionId:N}` and stable synthetic transaction identity. The ordinary feed runner imports it. Native settlement requires that exact emitted row and ready native accounting, then calls ordinary bank reconciliation and journal posting. A provider-completed status is distinct from settlement. The aggregate row matches the existing native batch settlement contract; individual approved instructions retain normal payments and allocations.

The rejected outcome has no feed row/payment allocation. Temporary failure is persisted before returning a retryable failure; a subsequent safe submission completes once. An ambiguous response persists its result and reference, then enters ordinary reconciliation; polling recovers it without a new submission. Accepted simulation is final; queued work can be cancelled normally, while provider cancellation after completion is refused. No external webhooks are accepted.

Remittance remains an actual email side effect: simulation text is explicit, and current binding plus the separate complete email policy, recipient and sender/credential checks are required. A simulated bank binding never authorizes mail. No live sends are part of this lane's verification.

## Ownership and reset scope

Finance owns the three relational tables, service, binding verifier/route guard, provider, input contract and reset participant. Shared contains the single wire contract. Platform adds only narrowly classified financial dispatch admission through an Application policy; Finance rechecks the actual route. Operations classifies payment submission/poll/cancel topics; remittance uses existing email classification. Existing R1 routes and generation-zero behavior remain intact.

Reset participant key: `finance.simulated-bank`; supported stage: `retire_simulated_bindings`. Preview preserves synthetic input history, native connections and audit, and lists binding retirement as its managed action. Any native payment execution, imported bank source row or running feed lease blocks this adapter-only reset scope. Posted, settled and imported dependencies must be handled by a future explicitly supported owning Finance reset scope; they are never erased here.

Retirement requires an authorized owner, exact fenced generation, drained/reconciled leases and a stable nonempty reset ID. It atomically revokes bindings under the generation lock, preserves evidence and supports replay of the same reset ID. A different reset cannot claim already-retired rows. No reset HTTP endpoint is added by P04.

## Verification

Pending final focused API/payment/feed/posting tests, SQL Server upgrade/concurrency/restart/reset tests, generated migration inspection, build and wire checks. Current test results must not be read as final acceptance until this section is updated. The shared checkout contains concurrent P02/P03/P05/P06 work; evidence must state the actual combined migration state.
