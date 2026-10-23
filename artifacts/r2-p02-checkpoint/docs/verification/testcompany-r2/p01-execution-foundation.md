# R2-P01 — execution generation foundation

Date: 2026-10-14. Status: implemented and locally accepted. Scope: prompt 1 only. R2-P02 through R2-P12 remain separate work.

## Implementation

The existing R1 command, outbox, provider and inbox paths now use a persisted execution generation and durable admission reservations. R1 history, routes, positional request constructors and generation-zero template outputs are retained. The new owner-only read route is `GET /api/test-companies/{companyId}/execution`; there is no fence, reset or generation-advance HTTP endpoint.

Platform owns `ITestCompanyExecutionBoundary` and its scoped implementation. `ExecuteAsync<T>(TestCompanyExecutionEnvelope, string kind, Func<CancellationToken, Task<T>>, CancellationToken)` and the non-result overload admit generation, workflow, inbox or send work. `CheckAsync(Guid companyId, long generation, CancellationToken)` rechecks the current profile and active lease. `FenceAsync(Guid companyId, long generation, Guid actorUserId, CancellationToken)` is an internal owner-authorised boundary for P08. `GetAsync(Guid companyId, CancellationToken)` is an authenticated owner query. Ordinary companies keep their existing execution path.

Reservations commit separately before business execution. SQL Server admission, fencing and protected business saves share the transaction application-lock resource `test-company-generation:{companyId:D}`. Business saves recheck generation, lifecycle, reservation ownership/expiry and the initiating owner where present before committing. Nested service scopes retain the execution envelope through async context. Direct fixture builders retain their generation in their DbContext until the caller's later commit.

A reservation has a unique worker token and a ten-minute expiry. Duplicate live reservations wait for up to fifteen seconds, then report a busy reason. Expired internal reservations can be revoked on recovery; their original token cannot commit or pass a provider check afterward. Expired send reservations are never reclaimed on elapsed time. Interrupted or ambiguous submissions remain `reconciliation_required`. Cancellation before execution and policy refusal do not imply an external submission. Outcome recording uses an independent, uncancelled scope.

Repeating the internal fence retires expired internal reservations atomically and audits the count, while leaving expired sends unresolved. A successfully accepted or positively reconciled send cannot be submitted again with the same company/generation/business key; direct retries return `test_company_submission_already_confirmed` and must recover the owning workflow's retained evidence.

`ConfirmSubmissionAsync(companyId, generation, businessKey, providerReference, ct)` is an internal owning-adapter contract, not a user assertion or endpoint. MailKit calls it only after positively finding the original message in Sent. A missing message leaves the reservation unresolved. Confirmation retains a hashed provider evidence reference in audit. Legacy R1 ambiguous supplier steps and sending/reconciliation-required invoice deliveries also appear as restoration blockers, even when they predate the reservation table. A fence by itself is not permission to restore: P08 must additionally establish complete participant/dependency eligibility.

## Stable extension contracts

Shared contracts are in `Shared/Contracts/Companies/TestCompanyExecutionContracts.cs`; application interfaces are in `Application/Companies/TestCompanyGenerationContracts.cs`.

- `TestCompanyDefinitionIdentity(Key, Version, DefinitionHash)` identifies an immutable definition. Parameters remain typed capability contracts.
- `TestCompanyExecutionEnvelope(CompanyId, Generation, ActorUserId, BusinessKey, OccurrenceId?, RunId?)` carries the durable operation identity. Occurrence IDs are supplied by the future owning scheduler, not invented on retry.
- `TestCompanyExecutionLimits(MaximumOccurrences, MaximumRecordsPerOccurrence, StartsUtc, EndsUtc)` is the bounded scheduling wire shape; P06 owns validation and execution of schedules.
- `ITestCompanyScenarioExecutor<TParameters,TResult>` exposes `Identity` and `ExecuteAsync(envelope, parameters, ct)`. R1 population, normal supplier invoice and customer invoice adapters are registered under their existing typed requests/results. `ITestCompanyScenarioDescriptor` provides the implemented capability catalogue; missing future handlers are absent.
- `ITestCompanyProviderBindingPolicy.EvaluateAsync(TestCompanyProviderBindingRequest, ct)` fails closed without exactly one registered owning `ITestCompanyProviderBindingVerifier`. Only `simulated` or `sandbox` modes can qualify, and connection, organisation and fingerprint must match the actual verifier decision. No payment/accounting verifier is supplied by P01. A binding decision does not grant business approval.
- `ITestCompanyResetParticipant` exposes `Key`, typed `PreviewAsync`, `QuiesceAsync`, `RestoreAsync` and `RecoverAsync`, with a stable reset ID and owning stage. P02/P06/P08 supply real participants; P01 does not advertise an implemented reset.
- `TestCompanyApiClient` is partial; its existing methods and constructors are unchanged.

`TestCompanyExecutionContext.Key(0, legacyKey)` returns the original key. Positive generations use `generation:{generation}:{legacyKey}`. Existing R1 requested-message positional constructors are unchanged; the additive `ExecutionGeneration` init property defaults to zero when absent from old JSON. Runs and outbox rows persist their generation independently of the payload. Never reinterpret an old payload using the company's current generation. Worker paths compare persisted run generation to the incoming envelope. P02 owns generation-qualified fixture IDs and template expansion.

## Schema and registration ownership

Generated migration: `20261014051313_AddTestCompanyExecutionGenerationR2P01`, in the existing Persistence.Migrations project, with the updated snapshot. It adds generation-zero columns to profiles, runs and outbox messages; active/fenced lifecycle and fence time to profiles; and the company-scoped execution-attempt table. It does not rename/drop R1 tables or rewrite earlier migrations.

Platform registers the execution boundary and provider binding policy. Operations registers the R1 population/supplier adapters; Finance registers the customer adapter. Existing module ownership, provider guards, ordinary approvals and outbox topic classification remain authoritative. Mailbox owns actual send/Sent/inbox integrations. Persistence owns only atomic save enforcement and schema, not provider orchestration.

## Verification and acceptance

Local transport results are not live mailbox receipts or provider sandbox acceptance. R1 G01/G02 remain open under the user's local-checks-only instruction. No live send, payment or accounting-provider write was attempted.

| Check | Result | Evidence |
|---|---|---|
| Final test-company API regressions, including eight generation tests | 66 passed | [TRX](evidence/p01/r2-p01-r1-final.trx) |
| Broader onboarding, demo, architecture, contract and mailbox regressions | 104 passed | [TRX](evidence/p01/r2-p01-regression.trx) |
| Final affected provider rerun after retry protection changes | 38 passed (subset of the broader regressions) | [TRX](evidence/p01/r2-p01-provider-final.trx) |
| Finance invoice/document/posting regressions | 42 passed | [TRX](evidence/p01/r2-p01-finance.trx) |
| Mailbox owning suite | 5 passed | [TRX](evidence/p01/r2-p01-mailbox.trx) |
| Web wire contract | 1 passed | [TRX](evidence/p01/r2-p01-wire.trx) |
| SQL Server upgrades, concurrency and recovery | 9 passed | [TRX](evidence/p01/r2-p01-sql-final.trx) |
| Clean API/test dependency rebuild | Passed, zero errors | [Build log](evidence/p01/artifacts-r2-p01-test-build.log) |
| Web build | Passed, zero errors | [Build log](evidence/p01/artifacts-r2-p01-web.log) |
| EF pending model changes | None | [Model check](evidence/p01/model-check.log) |

[Commands and environment](evidence/p01/commands.md) record reproducible checks. Existing compiler/model warnings remain; they are not represented as newly resolved by P01. The SQL suite uses disposable databases on local SQL Server Express with integrated authentication. Its old-schema seeds explicitly insert legacy profile/run columns before applying the new migration.

P01 is locally complete: 227 distinct selected tests passed, plus the 38-test provider subset rerun. `git diff --check` passed. P02-P06 can consume the documented foundation checkpoint; their own implementation, migrations and acceptance remain required.

The checkout contains uncommitted R1 and unrelated changes. Transfer the complete tested source checkpoint to another lane; the base Git commit alone is insufficient. The final evidence manifest identifies the exact combined source files and hashes.

Checkpoint: base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`, with 4,570 source/test/build-input files recorded in [source-manifest.txt](evidence/p01/source-manifest.txt). Manifest SHA-256: `2a0f5ff115d21bab7ce415b747f1d685020160ec715912997a59639c9ce4296f`. [Checkpoint metadata](evidence/p01/checkpoint.json) identifies this uncommitted combined checkout. This manifest identifies file content; it is not a substitute for transferring the files into an isolated worktree.

## P01 changed-path ownership

- Shared/Application: `TestCompanyExecutionContracts`, `TestCompanyGenerationContracts`, `TestCompanyExecutionProtection`, the external-action guard contract, additive generation fields on population/supplier/customer messages and inbox job contracts.
- Domain/Persistence: profile/run/outbox generation fields, `TestCompanyExecutionAttempt`, EF configurations, `VirtualCompanyDbContext.TestCompanyExecution`, the DbContext registration/filter seam and the generated migration/designer/snapshot.
- Platform: `TestCompanyExecutionBoundary`, `TestCompanyProviderBindingPolicy`, `TestCompanyExternalActionGuard` and module registration.
- Operations: population/supplier/fresh execution wrappers, outbox admission and generation stamping, `TestCompanyR1ScenarioAdapters` and registration.
- Finance: customer/fixture execution wrappers, direct invoice delivery protection, `TestCompanyR1CustomerScenario` and registration.
- Mailbox: both inbox orchestrators, Gmail/Microsoft provider entry points and MailKit send/reconciliation integration.
- API/Web: read-only `TestCompanyExecutionController`; `TestCompanyApiClient` partial declaration.
- Tests: generation API/SQL suites, legacy SQL seed helper, migration fixture adaptations in policy/population/supplier SQL suites. Other preexisting R1 and unrelated checkout changes are retained.
