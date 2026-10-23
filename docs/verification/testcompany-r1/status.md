# Test company Release 1 implementation status

Updated: 2026-10-13. P01–P08 implementation and local integrated verification are complete. The user selected local checks with live gates recorded as blocked. Full Release 1 acceptance remains blocked on live supplier ingestion and controlled customer recipient receipt. P08's operations guide, acceptance matrix and Release 2 handoff are delivered; local evidence does not close the live gates.

## P01 implementation

The API creates a new ordinary company through `CompanyOnboardingService`, including active owner membership, workspace settings, completed onboarding, core agents, responsibility setup, and persisted company selection. Creation is disabled by default (`TestCompanies:CreationEnabled=false`). Enable it only in the intended local/test environment; enabling this flag does not enable external actions.

`Company.IsTestCompany` is distinct from `IsDemoTenant` and sales scenario metadata. Existing companies are not converted or backfilled as test companies. A database constraint prevents a company carrying both identities. `TestCompanyProfile` retains the creator, version, operation ID, request key/fingerprint, creation time, and original onboarding result.

All onboarding saves, the protection marker, profile, audit, and selection changes commit in one serializable transaction. SQL Server provisioning uses a transaction-owned application lock per creator to serialize concurrent creation and preference updates. A retry reads the committed profile and returns the original result; conflicting parameters produce `test_company_idempotency_conflict`. Request keys are trimmed and case-insensitive. Active owner membership is rechecked on replay. Failure before commit rolls back the entire operation; an uncertain commit is recoverable by repeating the original request.

### API and configuration

- `POST /api/test-companies`: authenticated creation. Required inputs are `idempotencyKey`, `name`, and `confirmSyntheticDataOnly=true`. `explicitNewCompany=true` is required when the actor already has an active company membership, using ordinary onboarding eligibility. Optional settings: industry, business type, timezone, currency, language, compliance region.
- `GET /api/test-companies/{companyId}/profile`: company-scoped, active-owner-only profile and initial readiness. Send the ordinary `X-Company-Id` header. Non-owner and foreign-company access is denied. An ordinary company has no test profile and returns 404 to its owner.
- Ordinary `/api/auth/memberships`, `/api/auth/select-company`, `/api/auth/me`, and `/api/companies/{companyId}/access` projections now carry `isTestCompany` for P04's badge.
- Creation returns the stable operation/company IDs, ordinary dashboard and responsibility paths, guidance, and `externalActionsBlocked=true`.
- There is no profile mutation or external-action enablement endpoint in P01.

Example request:

```json
{
  "idempotencyKey": "example-company-2026-10-13",
  "name": "Example Test Company",
  "confirmSyntheticDataOnly": true,
  "explicitNewCompany": true
}
```

### Initial worker and provider protection

| Boundary | P01 behavior |
|---|---|
| `CompanyOutboxProcessor.DispatchAsync` | Mandatory database identity check before dispatch, even without the optional sales policy; blocked work becomes a permanent failed record with denied audit evidence. All topics start disabled, including internal topics, pending P02's explicit distinction. |
| Existing `DemoTenantExternalSideEffectPolicy` | Recognizes the separate test marker and returns `test_company_external_actions_disabled`; legacy sales demo decisions remain unchanged. |
| Gmail and Microsoft 365 mailbox provider clients | Check persisted identity before sending a reply or creating a provider draft, using the Platform-owned guard. |
| MailKit SMTP send and IMAP draft creation | Check persisted identity before validating/opening transport connections. The guard also rejects unknown company IDs. |
| Teams tenant registration | Rejects both legacy demo and new test identities. |

The test marker is effective before the first onboarding save and before any worker can observe a committed company. No credentials, provider bindings, or existing business records are copied. P02 owns action-category, recipient, connection, fallback, and retry-time configuration/enforcement; P01 grants no such permissions.

### Schema

Migration: `20261013072755_AddPersistentTestCompanyP01`, generated through `VirtualCompany.Persistence.Migrations` with API startup and an updated model snapshot.

The migration adds `companies.is_test_company` with a false default, the identity constraint, and `test_company_profiles` with company/creator foreign keys, unique operation IDs, and unique creator/request keys. Existing migration history is preserved. LocalDB and Docker SQL Server use the same migration and provisioning lock; no production schema DDL or `EnsureCreated` was added.

### Verification

Evidence is local to `docs/verification/testcompany-r1/evidence/`; diagnostic command logs are in the repository's ignored `artifacts-testcompany-p01-*.log` files.

| Check | Result |
|---|---|
| Focused P01 API, onboarding, sales demo, migration-model, and registration tests | Passed: 47/47, no skipped tests (`evidence/testcompany-p01.trx`). |
| SQL Server full-history upgrade with retained ordinary and sales demo company rows | Passed on SQL Server 2019 LocalDB (`evidence/testcompany-p01-sqlserver.trx`). |
| SQL Server simultaneous creation, replay, and new-host persistence | Passed; two SQL Server tests total, no skipped tests. Disposable databases are deleted by the fixtures. |
| API build | Passed, including the final composed test build. |
| Web build | Passed, zero errors; existing compiler/package vulnerability-feed warnings remain. |
| EF pending-model check | Passed: no changes since the last migration. |
| Anonymous authentication and existing Gmail/standard mailbox regressions | Passed: 39/39, no skipped tests (`evidence/testcompany-p01-mailbox-auth.trx`). |

Commands:

```powershell
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyProvisioningTests|FullyQualifiedName~CompanyOnboardingIntegrationTests|FullyQualifiedName~DemoScenarioServiceTests|FullyQualifiedName~DemoScenarioMigrationTests|FullyQualifiedName~DependencyInjectionArchitectureTests'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~TestCompanySqlServerTests'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyProvisioningTests.Anonymous|FullyQualifiedName~GmailMailboxProviderClientTests|FullyQualifiedName~StandardMailboxInfrastructureTests'
dotnet build src/VirtualCompany.Web/VirtualCompany.Web.csproj --no-restore -m:1
dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --no-build
```

For SQL tests, configure `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` to an authorized test SQL Server connection. The tests choose their own new database names; do not configure a production server. For EF commands in a restricted sandbox, set `DataProtection__KeyRingPath` to a writable, ignored repository artifact directory. The initial EF attempt could not access the normal user-profile key-ring location; generation succeeded with that scoped override. A parallel compiler invocation crashed in an existing generated migration-history project; serial MSBuild (`-m:1`) completed successfully.

No live email delivery is requested or accepted in P01. New controls and badge UI are P04 work. Actual browser UI acceptance is not claimed by these backend checks.

P01 result: implemented and verified at the API/persistence/worker boundary, with 88 passing checks across the three recorded test runs. No required P01 external-service gate remains open. Docker-hosted SQL Server was not separately executed; SQL Server provider/migration behavior was verified on LocalDB. No application database or deployment was modified, and creation remains disabled in checked-in configuration.

### Changed files and handoff

- Shared: `Contracts/Companies/TestCompanyContracts.cs` is the new wire authority.
- Application: `Companies/TestCompanyContracts.cs`, `ITestCompanyExternalActionGuard.cs`, and existing company/auth read contracts.
- Domain: `TestCompanyProfile.cs` and `TenantEntities.cs`.
- Persistence: profile/company configurations, DbContext set/filter, migration/designer/snapshot.
- Operations: `TestCompanyService`, `TestCompanyProvisioningLock`, protected onboarding boundary/registration, ordinary company projections, outbox protection, and two context projections updated for the appended test marker.
- Platform: `TestCompanyExternalActionGuard`, registration, membership context projection.
- Mailbox: provider and transport protection with `TestCompanyMailboxProtection`.
- Sales: existing demo policy and Teams registration protection.
- API: `TestCompaniesController` and disabled-by-default configuration.
- Tests: `TestCompanyProvisioningTests`, `TestCompanySqlServerTests`.

The P02 implementation below supersedes P01's blanket blocking for explicitly supported test email and internal processing. The P01 section preserves the initial implementation and verification record.

## P02 implementation

Owner controls are available through authenticated `GET` and `PUT /api/test-companies/{companyId}/policy`, using the ordinary company header. Read and write both require current active owner membership. Initial policy revision is zero and email remains disabled. Writes require the current `expectedRevision`; stale requests return 409 without overwriting the winning policy. SQL Server updates serialize per company with a transaction-owned application lock, recheck owner authority inside the serializable transaction, and use an EF concurrency token.

Supported actions are `email.send` and `email.draft`. The owner explicitly lists up to 100 recipient addresses and 25 company-owned, active, send-capable mailbox connections. Recipient display names, wildcards, and multi-address values are rejected. Financial, accounting, electronic, calendar, Teams, and other external actions cannot be enabled. Policy reads expose current binding readiness and stable unsupported-action reasons; the profile read now reflects that readiness. Creation replay retains its original creation-time result.

Example policy update (use a real company-owned test connection ID):

```json
{
  "expectedRevision": 0,
  "permittedActions": ["email.send"],
  "approvedRecipients": ["recipient@example.invalid"],
  "approvedConnectionIds": ["11111111-1111-1111-1111-111111111111"]
}
```

To revoke email, update the current revision with empty action, recipient, and connection lists. The policy records owner identity, revision, action flags, recipient rows, approved connection references, and non-secret binding fingerprints. It uses existing encrypted connection credentials and stores no credentials in the policy, profile, request history, or audit metadata. Changed mailbox ownership, sender identity, OAuth account identity, connection linking, or standard endpoints invalidate the approved binding; ordinary token refresh and scan timestamps do not invalidate it. Removing the configuring owner's membership disables their policy until an active owner reconfirms it.

The Platform-owned `ITestCompanyExternalActionGuard` is authoritative at execution. Outbox dispatch classifies exact internal and email topics, while unknown/unsupported provider topics fail closed. Email dispatch preflight does not grant delivery permission: provider execution checks the actual connection, all To/Cc/Bcc addresses, sender, endpoints, active account, and in-memory execution credential against the current stored connection. Missing company/profile/context, changed bindings, and revoked actions return stable denial codes. Legacy sales demo dispatch remains deny-by-default and ordinary-company decisions retain their existing policies.

P02 also rejects CR/LF in Gmail raw-message headers so an approved envelope cannot acquire an injected recipient header. This applies to ordinary outbound Gmail headers as well as test email.

### Boundaries and verification

The detailed [P02 boundary inventory](p02-execution-boundaries.md) names exact internal topics, provider paths, execution checks, retries, fallback behavior, approval boundaries, and evidence. P02 adds no new UI surface; configured-provider HTTP tests and real dispatchers are the verification substitute. Live mailbox credentials and delivery acceptance are P05/P06 gates.

Migration: `20261013080546_AddTestCompanyExecutionPolicyP02`. It adds relational policy, recipient, and approved-connection tables, company/profile relationships, bounded fields, and the revision concurrency token; P01 company/profile data is preserved. SQL Server LocalDB and Docker SQL Server use the same migration and lock implementation. Docker was not separately executed.

| Check | Result / evidence |
|---|---|
| P02/P01 API and dispatcher checks; demo, mailbox, Fortnox, calendar, and registration regressions | 104 passed, no skips (`evidence/testcompany-p02.trx`). |
| Finance payment domain, Peppol provider, and email fallback regressions | 35 passed, no skips (`evidence/testcompany-p02-finance.trx`). |
| P01-to-P02 SQL Server upgrade and competing updates, plus P01 SQL Server upgrade/concurrency/restart regressions | 3 passed, no skips (`evidence/testcompany-p02-sqlserver.trx`). |
| Final Gmail envelope/header check and affected provider regressions | 16 passed, no skips; focused rerun after the header correction (`evidence/testcompany-p02-final-email.trx`). |
| API / Web builds | Passed, zero errors. Existing compiler/package-feed warnings remain. |
| EF pending-model check | Passed: no changes since the generated migration. |
| Diff whitespace check | Passed. |

P02 commands:

```powershell
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~TestCompanyProvisioningTests|FullyQualifiedName~DemoScenarioServiceTests|FullyQualifiedName~DemoScenarioMigrationTests|FullyQualifiedName~GmailMailboxProviderClientTests|FullyQualifiedName~StandardMailboxInfrastructureTests|FullyQualifiedName~FortnoxApiClientTests|FullyQualifiedName~SalesCalendarProviderClientTests|FullyQualifiedName~DependencyInjectionArchitectureTests'
dotnet test tests/VirtualCompany.Finance.Tests/VirtualCompany.Finance.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~B2BRouterPeppolDeliveryTests|FullyQualifiedName~CustomerInvoiceDeliveryFallbackPolicyTests|FullyQualifiedName~PaymentExecutionDomainTests'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyPolicySqlServerTests|FullyQualifiedName~TestCompanySqlServerTests'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~GmailMailboxProviderClientTests'
```

### P03 handoff

P03 can use ordinary persisted company/profile data and enqueue internal population work. Add its new typed population topic explicitly to `TestCompanyOutboxBoundary`; do not allow arbitrary topics or infer internal work from a prefix. Policy queries never populate or execute work. Reuse the policy read model for P04 readiness and controls, and the execution guard for P05/P06. Preserve ordinary approvals, ambiguous-send reconciliation, and deterministic business idempotency. The built-in template and durable scenario runs remain P03 work.

P02 changed files are the Shared/Application policy contracts and binding rules; Domain policy aggregate; Persistence configurations/DbContext/migration/snapshot; Operations policy service, mutation lock, outbox classification/audit, and profile readiness; Platform execution guard, problem mapping, and failure classification; Mailbox provider/transport checks; Finance invoice/reminder/payment/Peppol/Fortnox boundaries; Sales calendar/campaign sender checks; Support sender checks; API policy controller; and P02 API/SQL tests. P01 working-tree changes were preserved.

P02 result: implemented and verified, with 142 passing checks across the primary API, Finance, and SQL Server runs and a further 16-check affected-email rerun. No required P02 external-service gate remains open. Live sender/receiver acceptance remains P05/P06 work. No application database, production provider, or deployment was modified.

## P03 implementation

P03 provides owner-only population, run list/detail, and step/provenance APIs backed by the immutable `fictional-services/1` template and the existing real outbox worker. It persists ordinary Finance accounts, policies, accounting configuration/roles, fiscal periods, TEST numbering, unverified company identity, fictional customer/supplier master data, billing profiles/versions, a stored product catalog, draft historical invoices/bills, cash transactions and opening/closing balances. See [population contract and acceptance ledger](p03-population.md) for exact counts, dates, setup prerequisites, API examples, recovery rules and P04–P07 integration guidance.

Run acceptance, step completion/provenance, audit and successor enqueue use serializable transactions and SQL Server company-scoped application locks. Stable business IDs, company/key uniqueness and a filtered baseline index protect replay, concurrent execution and crash recovery. Additional population requires explicit consent in the request, a new key, unchanged baseline parameters and later non-overlapping dates. It does not repeat opening balances. Existing manual records remain intact; future cash is excluded from an earlier closing balance. Run reads are pure and report real IDs, persisted attempts, failures, waiting conditions and the owning outbox terminal outcome.

The ordinary Finance initialization policy/metadata are included, so populated records are visible through default business reads. Legacy automatic/manual/bootstrap seed paths are blocked for test companies; old queued seed work fails before changing their baseline or initialization metadata. Accounting/statutory readiness remains separate from fixture completion, with actual missing setup exposed rather than invented registration facts. No provider messages are sent during fixture preparation.

The affected simulation regression exposed an existing invoice review binding defect: its approval captured preliminary task output and then became stale when the final review evidence and navigation link were saved. The workflow now saves final evidence before binding; the material hash excludes only the link to that exact approval. Foreign links and changed business evidence still invalidate review, and ordinary task material hashes remain covered by their retained golden regression.

### P03 schema and changed files

Migration: `20261013090922_AddTestCompanyPopulationP03`. It adds `test_company_runs`, `test_company_run_steps`, and `test_company_run_records` with tenant-scoped keys, foreign keys, provenance indexes, idempotency/baseline indexes and attempt concurrency tokens. The authoritative snapshot is updated; the final EF pending-model check reports no changes. SQL upgrades from P02 preserve existing profile, policy and finance data, and earlier P01/P02 upgrade tests pass against the final model.

P03 changed files: Shared/Application population contracts and immutable template; Domain run/step/record entities; Persistence configurations/DbContext/migration/snapshot; Operations population service/dispatcher, registration and exact outbox boundary/dispatch case; Finance fixture service/registration, billing snapshot mapping, read/entry/bootstrap/seed-worker protection and invoice review evidence ordering; the Operations task approval material handler; API population controller; population API/SQL tests and strengthened simulation/approval regressions; this status, the population contract and prompt-pack tracking. P01/P02 changes are preserved.

### P03 verification

| Check | Result | Evidence |
|---|---|---|
| Final composed API matrix: population, seed/simulation, Finance initialization, P01/P02 policy/provisioning, DI and approval regressions | 100 passed; one SQL-only test skipped in this sandbox run and executed successfully in the next row | `evidence/p03-final-api.trx` |
| Final SQL Server matrix: P03 upgrade/concurrent claims/crash recovery, P01/P02 migrations and SQL approval roundtrip | 6 passed, no skips | `evidence/p03-final-sql-server.trx` |
| Population suite after the cash as-of-date repair | 10 passed | `evidence/p03-final-population.trx` |
| Strengthened manual-future-record case with a real customer reference | 1 passed | `evidence/p03-final-balance.trx` |
| Final SQL population rerun, including future manual cash preservation | 2 passed, no skips | `evidence/p03-final-balance-and-sql.trx` |
| Final API build / Web build | 0 errors in each; existing compiler and NuGet vulnerability-feed warnings | Ignored local `artifacts-testcompany-p03-final-build.log` and `artifacts-testcompany-p03-web-build.log` |
| EF pending model changes / whitespace check | No pending changes / clean | Ignored local `artifacts-testcompany-p03-model.log`; `git diff --check` |

Primary final API/SQL runs cover 106 distinct passing cases. Later focused reruns strengthen the final cash-date behavior. Intermediate failures were diagnosed and repaired; the final evidence above is authoritative. A transient test-assembly copy lock was resolved by waiting for the SQL host to exit. Compilation used the normal workspace sandbox; SQL tests ran already-built assemblies outside it because Windows integrated LocalDB authentication is unavailable in the sandbox.

Representative commands (the API filter also includes the policy/provisioning, DI and approval suites listed above):

```powershell
dotnet test tests/VirtualCompany.Api.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyPopulationTests|FullyQualifiedName~CompanySimulationFinanceGenerationTests|FullyQualifiedName~CompanySimulationFinanceDeterminismTests|FullyQualifiedName~CompanySimulationFinanceWorkflowEndToEndTests|FullyQualifiedName~FinanceSeedDatasetGeneratorTests|FullyQualifiedName~FinanceSeedingStateResolverTests|FullyQualifiedName~FinanceEntryInitializationIntegrationTests|FullyQualifiedName~FinanceSeedJobRunnerTests|FullyQualifiedName~DependencyInjectionArchitectureTests|FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~TestCompanyProvisioningTests|FullyQualifiedName~ApprovalDecisionApiIntegrationTests|FullyQualifiedName~ApprovalTargetHandlerTests'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyPopulationSqlServerTests|FullyQualifiedName~TestCompanyPolicySqlServerTests|FullyQualifiedName~TestCompanySqlServerTests|FullyQualifiedName~ApprovalDecisionApiIntegrationTests.SqlServer_serializable_claim_and_changes_requested_storage_roundtrip'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter FullyQualifiedName~TestCompanyPopulationSqlServerTests
dotnet build src/VirtualCompany.Api --no-restore -m:1
dotnet build src/VirtualCompany.Web --no-restore -m:1
dotnet ef migrations has-pending-model-changes --no-build --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
git diff --check
```

SQL tests used their explicit `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` gate and disposable GUID-named LocalDB databases only. Their databases were removed and `MSSQLLocalDB` restored to its original stopped state. EF tooling used the ignored repository-local `DataProtection__KeyRingPath` override. No application database or production provider was modified.

P03 result: implemented and verified. The safe UAT substitute is authenticated HTTP + real persistence/outbox + ordinary business reads; controlled document storage does not assert remote storage/provider acceptance. No P03 external-service gate remains open. The checkout is `C:\Users\Johan\source\repos\Virtual Company`, branch `main`, with P01–P03 changes uncommitted. Next requested step is P04's owner controls UI, subject to the mandatory design-reference workflow. P05/P06 remain responsible for live mailbox/invoice evidence and execution-time policy enforcement.

## P04 implementation and local acceptance

See [owner controls acceptance](p04-controls.md) for routes, reference comparison,
role/context handling, resolved UAT findings and current captures. Settings,
ordinary company selection, persistent badges, revisioned policy, bounded
population and real run/record inspection are implemented. P04 adds no schema.
The final controls use operational Finance links so seeded/native records remain
visible even when the Web client's default read source is Fortnox.

## P05 implementation and local acceptance

See [supplier-bill setup, boundaries and recovery](p05-supplier-bills.md).
The owner form generates retained real PDFs, queues durable supplier sends,
rechecks the selected identities/current policy, verifies actual inbound
Message-ID/PDF bytes, uses ordinary extraction and waits for ordinary authorised
bill review/promotion. Submission ambiguity, preparation exhaustion, rejected
review, lost owner authority and observation timeouts remain visible. Queries do
not execute work. Existing submission checkpoints are never blindly resent.

Migration: `20261013102609_AddTestCompanySupplierSubmissionP05`; the authoritative
snapshot is current. SQL Server upgrades retain P03 company/profile/run state.
An independently composed recovery host sees the persisted submission and does
not send it again. The native test database is disposable; LocalDB is restored
to its original stopped state. No application database or provider was changed.

Changed areas: Shared/Application supplier contracts and inbox correlation/read
lease contracts; Domain run statuses/submission references; Persistence step
configuration/migration/snapshot; Operations supplier coordinator, registration,
outbox topic/dispatcher and population-kind filtering; Finance PDF renderer;
Mailbox sender gateway/read leasing/ordinary scan correlation; API supplier
controller; Web controls/client/localisation/ordinary record links; owning API,
Web, wire, SQL and mailbox tests; shared test transport and disposable UAT adapter.
P01–P04 and unrelated working-tree changes are preserved; branch remains `main`.

| Verification | Result | Authoritative evidence |
|---|---|---|
| API population/policy/DI/extraction matrix | 52 passed | `evidence/p05-api-final.trx` |
| Affected ordinary Finance/Standard Email regressions | 65 passed | `evidence/p05-affected-regressions.trx` |
| Final supplier vertical slice, including dates, rejection, revoked authority and exhausted preparation recovery | 11 passed | `evidence/p05-supplier-final.trx` |
| Controls/client/localisation and mailbox-setup UI | 13 passed | `evidence/p05-web-final.trx` |
| Actual API-to-Web wire contract | 1 passed | `evidence/p05-wire.trx` |
| Owning Mailbox inbound-purpose tests | 5 passed | `evidence/p05-mailbox.trx` |
| Final SQL Server upgrade/concurrent claim/recovery | 1 passed, no skip | `evidence/p05-sql-server.trx` |
| Composed API/UAT build and Web build | 0 errors | Ignored build logs; final Web build has 0 warnings |
| EF pending model / whitespace | No pending model changes / clean | Ignored model log; `git diff --check` |
| Browser create/select, policy, population retry, supplier receipt/extraction, normal approval, completion and record navigation | Passed with controlled transport | `evidence/p05-browser-state.json` and captures named in P04/P05 ledgers |
| Desktop/mobile and PDF rendering | No page overflow at 1440×1000 / 390×844; A4 PDF inspected | `p05-final-desktop.png`, `p05-final-mobile.png`, `p05-representative-supplier.pdf` / `.png` |

The final listed automated runs contain **130 distinct passing cases**; overlap
between focused reruns is counted once. Intermediate failed TRX files are not
acceptance evidence. They led to fixes for explicit nested tenant scope, UI
hydration in browser automation, mobile grid sizing, operational record routing,
and preparation failure visibility. The Mailbox test project's stale restore
assets caused a Hosting assembly mismatch; restoring its current cached dependency
graph resolved it without a package/source dependency change. Existing package
feed/compiler/provider-model warnings remain where noted in logs.

Representative commands:

```powershell
dotnet test tests/VirtualCompany.Api.Tests --no-restore -m:1 --filter FullyQualifiedName~TestCompanySupplierBillTests
dotnet test tests/VirtualCompany.Web.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyControlsTests|FullyQualifiedName~LocalizationQualityGateTests|FullyQualifiedName~MailboxProviderSetupSurfaceTests'
dotnet test tests/VirtualCompany.Web.Contract.Tests --no-restore -m:1 --filter FullyQualifiedName~TestCompanyControlsWireContractTests
dotnet test tests/VirtualCompany.Infrastructure.Mailbox.Tests --no-restore -m:1 --filter FullyQualifiedName~StandardMailboxInboundSyncBackgroundServiceTests
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter FullyQualifiedName~TestCompanySupplierBillSqlServerTests
dotnet build tests/VirtualCompany.Workspace.Uat --no-restore -m:1
dotnet build src/VirtualCompany.Web --no-restore -m:1
dotnet ef migrations has-pending-model-changes --no-build --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
node scripts/testcompany-controls-uat.cjs
node scripts/testcompany-bill-approval-uat.cjs
node scripts/testcompany-final-controls-uat.cjs
```

SQL uses the explicit `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` gate and already
built assemblies outside the sandbox because Windows integrated LocalDB access
is unavailable inside it. Compilation remains in the normal workspace sandbox.
Runtime Web UAT used tracked foreground hosts under the Windows user context
because sandbox DPAPI/EventLog access was unavailable. Only owned hosts are
stopped during cleanup. Browser captures use the actual Web/API/services; SMTP
and mailbox inputs are provided by `tests/VirtualCompany.TestSupport` only.
The final preparation-failure projection is additionally verified by the composed
API exhaustion/recovery test; it does not change the successful browser flow.

**P05 live gate:** controlled live supplier/receiver connections, extraction where
required and durable storage must be validated in the intended environment.
Actual external SMTP acceptance and provider inbox receipt have not been claimed.
Native companion/mobile, deployment and statutory acceptance are separate gates.
P05's next implementation prompt was P06, completed below.

## P06 customer invoices

Implemented owner-controlled draft-only and delivery lifecycle runs through ordinary Finance creation/calculation, exact-version approval, atomic issue/posting, immutable PDF rendering and guarded durable email. Shared wire contracts, a Finance-owned orchestration service, Operations outbox dispatch, owner API routes and typed Web controls reuse P03's relational runs. Actual draft, approval, invoice, issued-document, journal, artifact and delivery identities are retained. Session recovery preserves uncertain requests; ordinary setup/rejection/stale approval blockers remain visible.

Migration: `20261013122016_BindCustomerInvoiceSenderP06`; nullable sender connection binding plus EF attempts concurrency token. SQL Server upgrade, concurrent requests/SMTP claims, independent-host recovery and production SQL retry strategy are verified. The snapshot has no pending model changes. Earlier company/invoice data is preserved.

Lifecycle/UAT repairs include native calculated tax-role resolution, accounting tax-facts shape and legacy evidence-array reads, immutable issued-draft enforcement, native approval review material and issuance wording, correct operational invoice links, retry-strategy transaction boundaries and SMTP submission checkpoints. No provider acceptance is labelled as recipient receipt.

Details, setup, recovery, changed areas, UAT ledger and evidence are in [P06 acceptance](p06-customer-invoices.md). Authoritative final TRX files are `p06-api.trx`, `p06-finance.trx`, `p06-web.trx`, `p06-wire.trx`, `p06-sql-server.trx` under `evidence/`. Browser verification covers two drafts, ordinary draft/approval/issued record screens, PDF download and desktop/mobile controls using the real local services with controlled transport. Live provider/recipient receipt and statutory/deployment acceptance remain separate open gates. Changes remain uncommitted; P07 is completed below.

## P07 fresh demonstration company

Implemented owner-authorised creation through P01 onboarding and P03 durable population, with a persisted source operation, immutable template inputs and stable result mappings. Lost responses and interrupted provisioning recover the same company; terminal population failures can receive bounded explicit recovery without duplicating completed steps. Source and resulting-company owner access are checked separately. Old business records, connections and external history are preserved; new credentials, provider bindings and permissions are not copied. Ordinary receiving scans reject shared physical mailboxes involving a test company, including IMAP aliases.

Migration: `20261013133042_AddPopulationRecoveryP07`; adds a default-zero recovery counter while retaining cumulative attempts and existing data. SQL Server upgrade, concurrent creation and independent recovery passed with production retry configuration. Snapshot has no pending model changes.

The working controls expose new-name/template/seed/size/dates, explicit confirmation, real population progress, same-operation recovery, ordinary company selection and target mailbox setup. Browser UAT verified creation/population, target inspection with disabled external actions, return to the original company, and desktop/mobile rendering. Details, setup, changed areas and UAT ledger are in [P07 acceptance](p07-fresh-company.md).

Final automated evidence: `p07-api.trx` (62), `p07-web.trx` (14), `p07-wire.trx` (1), `p07-mailbox.trx` (5), and `p07-sql-server.trx` (1), plus the overlapping final `p07-fresh.trx` rerun. **83 distinct tests passed, none skipped.** API/Web/UAT builds passed; model/whitespace checks are clean. Browser state, compiled hashes and five captures are under `evidence/`. Disposable databases and owned hosts are cleaned up; production data/providers were untouched. P05/P06 live gates remain open; P08 is delivered below.

## P08 integrated acceptance and handoff

Delivered [operations guide](../../testcompany-r1-operations.md), [integrated acceptance matrix and defect ledger](p08-integrated-acceptance.md), and [Release 2 handoff](release2-handoff.md). The real local browser sequence uses one company for supplier receipt/extraction/ordinary bill approval, customer drafts/current approval/issue/PDF/provider acceptance, then fresh-company population, isolated readiness and ordinary selection. Original bill/invoice history remains readable; the ordinary company has no test badge. Desktop/mobile checks and both downloaded PDF renderings passed with explicitly controlled test transport.

P08 fixed missing en/sv ledger labels, raw invoice step keys and customer run headers bypassing the shared company timezone formatter. Real component regressions cover both languages and a non-server timezone; the final browser capture verifies the repaired screen. SQL upgrade coverage now retains a pre-feature ordinary cash account/balance and legacy demo identity through the entire six-migration R1 history and restart. No P08 migration was required.

Final authoritative suites: API regression 100, Finance 42, Web 28, wire 1, Mailbox 5, API SQL 8 and Finance SQL 1: **185 distinct passing tests**. The one initially skipped Finance SQL case was subsequently executed and passed. API/Web composed builds and UAT build succeeded; EF model/whitespace checks are clean. Final evidence includes `p08-*.trx`, `p08-browser-builds.json`, the uncommitted-file inventory and `evidence/p08-browser/`. LocalDB was restored stopped and owned browser hosts were stopped. Changes remain uncommitted on `main`.

**Release decision: implementation and local integrated acceptance complete; full Release 1 acceptance externally blocked.** G01 needs the intended live supplier SMTP/isolated receiver/storage/extraction environment and actual received PDF correlation. G02 needs valid ordinary accounting setup, Finance sender/approved controlled customer and actual provider/recipient PDF receipt. No configured authorised live environment/credentials or receipt evidence was supplied; no live send was attempted. Exact completion steps and evidence distinctions are in the matrix. Deployment, native companion and statutory sign-off are not claimed. All unaffected P08 work is complete; Release 2's planned scenarios/adapters/schedules/templates/reset scope remains unimplemented and explicitly documented.
