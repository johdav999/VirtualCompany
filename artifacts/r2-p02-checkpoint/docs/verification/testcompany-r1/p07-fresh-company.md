# P07 fresh demonstration company

Implemented and locally accepted on 2026-10-13 in the shared `main` checkout. P01–P06 changes are preserved and all changes remain uncommitted. P08 is not implemented by this run.

## Behavior and recovery

An active owner opens `/settings/test-company` in the original test company, supplies a new name, built-in template version, seed, size and explicit dates, and confirms creation of another company. This preserves existing business records, connections, approvals and sent-email history. The new company receives ordinary onboarding and P03 population with fresh company and business-record identities. Only the creator's ordinary owner membership is created; credentials, provider bindings, approval decisions, mailbox cursors and other memberships are not copied. External actions start disabled.

Shared `CreateFreshTestCompanyRequest` and `FreshTestCompanyOperationDto` are the wire authority. `ITestCompanyFreshService` is the Application boundary, implemented by Operations. Routes under `/api/test-companies/{companyId}/fresh-companies` are POST create, GET list, GET `/{operationId}`, and POST `/{operationId}/resume`. Use ordinary authentication and the source `X-Company-Id` context. Commands return 202 with actual operation state; invalid input returns 400, conflicting request-key reuse returns 409, and denied owner access returns 403. Clients cannot supply a resulting-company identity.

The source owns a P03 relational run with kind `fresh_company`, immutable request/settings snapshot, initiating actor, template version, correlation and provision/populate steps. Reservation and checkpointing use serializable transactions and SQL Server application locks inside the configured EF execution strategy. A stable `fresh-create:{operationId}` key invokes P01 in a separate scope without the source tenant. P01's atomic profile also proves the resulting company if its commit succeeds but the source checkpoint is interrupted. The source mapping is committed before population. A target execution scope then invokes ordinary P03 population with `fresh-populate:{operationId}`. Repeating or resuming retains both identities.

Active owner membership in the source and result is checked separately before target reads or commands. Only the initiating owner may recover provisioning. Result mapping must match the committed P01 profile. Source ownership alone cannot read result population; losing target ownership denies list/get/resume. Queries do not mutate state. Displayed completion comes from the linked population's current durable state; the source coordinator retains its mapping/waiting checkpoints rather than inventing completed population steps. Source audits record request/version, result mapping and required recovery; ordinary target population audits retain completion evidence.

If provisioning or population preparation is interrupted, use **Resume original operation** in the source company's controls. An uncertain browser request retains its original immutable body and key in user/company-scoped session storage. Do not submit another key to recover it. Completed population steps remain completed. A terminal failed step can receive at most three owner-authorised recovery batches after its prerequisite is repaired: five attempts per batch, at most twenty cumulative attempts. Attempts, existing records and completed steps are preserved. Pending/running work is not duplicated. Further exhaustion returns an actionable limit error.

## New mailbox setup

Use **Select and inspect new company** for ordinary selection and target controls, or **Set up its mailbox** for `/agents/mailboxes/connect?companyId={result}`. Configure the new company's own receiving mailbox, Finance sender and exact permitted test destinations, then satisfy P05/P06's ordinary readiness and approval requirements. P01 persists ordinary selection during creation; the explicit P07 button refreshes the Web company context and opens the actual target population run. Returning through the normal company dropdown preserves access to the original controls.

Receiving scans reject a shared physical mailbox whenever either company is a test company. Detection covers the same trimmed email address, the same provider mailbox external ID, and Standard Email aliases sharing the same IMAP host/authenticated username. The guard runs before provider reads in ordinary manual and connected scans and in supplier readiness validation. No other-company identity or credentials are disclosed. Ordinary-to-ordinary routing behavior is retained. An alias of an existing IMAP account is insufficient; provision an isolated physical receiving mailbox. This check was verified with controlled connection metadata before any provider read; live provider routing is a separate acceptance gate.

## Schema and changed areas

Migration `20261013133042_AddPopulationRecoveryP07` adds `RecoveryCount` to `test_company_run_steps` with default zero, preserving existing run data. EF snapshot and designer are current; the pending-model check reports no changes. No separate fresh-company table or in-place reset was introduced.

Changed areas: Shared/Application fresh contracts and population recovery contract; Operations coordinator, registration and population recovery/worker projection; Domain step recovery counter; Persistence configuration, migration and snapshot; Mailbox receiving-isolation guard and existing scan/supplier call sites; API fresh controller; Web typed client, fresh controls, parent integration and English/Swedish resources; composed API/SQL tests, Web/wire tests and browser evidence script.

## Verification

Final results are in [evidence](evidence). Focused reruns overlap the broad API matrix: **83 distinct cases passed, no failures or skips**.

| Check | Result | Evidence |
|---|---|---|
| Fresh composition, provisioning/population, onboarding and company-selection regressions | 62 passed | `p07-api.trx` |
| Final fresh composition after audit refinement | 5 passed, already included above | `p07-fresh.trx` |
| Web controls, session recovery and localisation | 14 passed | `p07-web.trx` |
| Real API/Web wire composition | 1 passed | `p07-wire.trx` |
| Owning Mailbox polling/manual/connected regressions | 5 passed | `p07-mailbox.trx` |
| SQL Server P06→P07 upgrade, concurrency and independent recovery | 1 passed | `p07-sql-server.trx` |
| API/Web/UAT builds | Zero errors | `artifacts/testcompany-p07/*-build.log` |
| EF model and whitespace | No pending changes; clean | `model.log`; `git diff --check` |

The composed fresh tests preserve an already-populated source with an encrypted approved sender; verify distinct baseline identities, no copied permissions/connections and only creator membership; interrupt after P01 commit before source mapping; exhaust catalog preparation and resume the same population without replaying completed accounting steps; revoke result ownership; and reject different email aliases sharing one IMAP login before snapshots/provider access. SQL Server uses the production retry strategy, retains an ordinary company across migration, sends concurrent identical requests, and recovers through an independently composed factory to exactly one fresh company/population. GUID test databases are disposed and LocalDB is restored to its original stopped state.

Representative commands (serial builds, cached restore assets):

```powershell
dotnet test tests/VirtualCompany.Api.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyFreshTests|FullyQualifiedName~TestCompanyProvisioningTests|FullyQualifiedName~TestCompanyPopulationTests|FullyQualifiedName~TestCompanySupplierBillTests|FullyQualifiedName~CompanySelection|FullyQualifiedName~CompanyOnboardingIntegrationTests'
dotnet test tests/VirtualCompany.Web.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompany|FullyQualifiedName~LocalizationQualityGate'
dotnet test tests/VirtualCompany.Web.Contract.Tests --no-restore -m:1 --filter FullyQualifiedName~TestCompanyControlsWireContractTests
dotnet test tests/VirtualCompany.Infrastructure.Mailbox.Tests --no-restore -m:1 --filter 'FullyQualifiedName~StandardMailboxInboundSyncBackgroundServiceTests|FullyQualifiedName~ManualInboxBillScan|FullyQualifiedName~ConnectedMailboxInboxScan'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter FullyQualifiedName~TestCompanyFreshSqlServerTests
dotnet build src/VirtualCompany.Api --no-restore -m:1
dotnet build src/VirtualCompany.Web --no-restore -m:1
dotnet build tests/VirtualCompany.Workspace.Uat --no-restore -m:1
dotnet ef migrations has-pending-model-changes --no-build --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
node scripts/testcompany-fresh-uat.cjs
git diff --check
```

SQL execution requires `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` to an authorised disposable-test SQL Server host. Normal sandbox compilation succeeded; integrated LocalDB execution required the Windows user's registry/database access. Web runtime required the user context for DPAPI/EventLog. Existing NuGet vulnerability-feed and compiler/model warnings remain; feed availability was not treated as vulnerability validation.

## Browser acceptance and UAT ledger

Product profile: local Blazor Web/API, authenticated owner `p04-owner`, disposable in-memory database, real onboarding, population, policy and ordinary selection services. The source sender/receiver fixtures use controlled UAT transport. No external email is sent. Installed Chrome/Playwright drives Web on 5153 and the disposable API proxy on 5224. The in-app adapter limitation remains as recorded in P05. Owned hosts are stopped after verification; the evidence records disposed demonstration data, not a running deployed company.

The browser created, selected and populated the original company, configured its own controlled sender policy, created the fresh company, waited for the actual linked population to complete, selected/inspected it, verified empty mailbox permissions/bindings and completed baseline, and returned through the ordinary dropdown to the original policy and completed run. Desktop 1440×1000 and mobile 390×844 had no horizontal page overflow. Fresh controls were also captured as full elements so their lower content is readable when viewport scrolling reaches the page bottom.

Evidence: [final state](evidence/p07-browser-state.json), [compiled identities](evidence/p07-browser-builds.json), [visual reference](../../design/references/test-company-fresh-reference.png), and its [generation prompt](../../design/references/test-company-fresh-reference-prompt.md). Captures: `p07-fresh-form.png`, `p07-fresh-completed.png`, `p07-new-company-controls.png`, `p07-mobile-fresh.png`, `p07-original-retained.png`. The final captures were visually inspected against the reference's two-column desktop / stacked mobile hierarchy, labels, confirmation, real progress and setup actions.

| Finding | Acceptance and regression | Disposition |
|---|---|---|
| P07-UAT-01: confirmation remained selected after successful creation | A further creation requires a new deliberate confirmation | Confirmation cleared; final browser capture shows unchecked form |
| Browser harness initially matched a completed substep before the whole population completed | Wait on the linked operation heading's actual completed status | Harness corrected; full selection flow passed |
| Viewport captures clipped controls near the end of the page | Entire control and operation remain inspectable | Full-element captures inspected on desktop/mobile |

P07 local acceptance is complete. P05/P06 live supplier routing, SMTP/provider acceptance, recipient receipt and environment-specific statutory/deployment gates remain open as previously documented. [P08's integrated matrix](p08-integrated-acceptance.md) now records the local release result; full Release 1 acceptance remains blocked on its live gates.
