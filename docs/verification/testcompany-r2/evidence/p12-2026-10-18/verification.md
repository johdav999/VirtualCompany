# P12 integrated verification — 2026-10-18

All local implementation, automated/SQL/browser verification and cleanup are complete. The release decision is maintained in [acceptance.md](../../acceptance.md); external gates remain blocked under the local-only scope.

## Checkpoint and preservation

Working tree: dirty `main`, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. The base commit alone does not contain the implementation. `source-final.json` hashes the current source/project/resource/script files, including untracked work; `source-before.json` is the earlier integration checkpoint, and `source-changes.json` records subsequent differences. Only the listed P12 edits occurred between those checkpoints. The template test/upgrade fixture changes were already present at the earlier checkpoint. No migration ID or model snapshot changed.

`release-binaries.json` records final API/Web/test assembly identities. `browser-binaries.json` records the first browser checkpoint; `browser-final-binaries.json` records the rebuilt Web resources and retained P09/P10/P11 API host binaries. That API includes the nine-owner reset repair; later production differences are the UTC diagnostic wording and first-sign-in identity recovery. The reservation and financial/reset implementations did not change. The 217-case R2/API pass includes the UTC correction; the 24-case authentication pass, SQL identity race, fresh `auth-final` browser run and complete rebuilt wire suite verify the final authentication repair. `auth-browser-binaries.json` records that current host. Browser finalization and the combined check use rebuilt Web labels. These checkpoints are explicit rather than implying all executions loaded one binary.

The supplied checkout also contains unrelated R1/R2/Marketing work. It was preserved, including the delivered Marketing video worker. No commit, deployment, shared-company reset, live message/payment or external accounting write was performed.

## Automated and SQL results

| Scope | Final result | Evidence |
|---|---|---|
| API test-company, DI/repository architecture, ordinary onboarding, legacy demos and execution outbox, excluding SQL | 217 passed; 0 failed/skipped | `api-release-final.trx`; `r2-p12-api-release-final.log` |
| Final authentication identity race, tenant access and external-identity claim suite | 24 passed; 0 failed/skipped | `auth-final.trx` |
| Complete Web suite after UTC label correction | 1,239 passed; 0 failed/skipped | `web-final.trx` |
| Complete Web/API wire contract suite rebuilt after all fixes | 1,179 passed; 0 failed/skipped | `wire-final.trx` |
| Rebuilt Finance non-SQL suite | 636 passed; 0 failed/skipped | `finance-final.trx` |
| Rebuilt Domain suite | 56 passed; 0 failed/skipped | `VirtualCompany.Domain.Tests-final.trx` |
| Rebuilt Mailbox suite | 5 passed; 0 failed/skipped | `VirtualCompany.Infrastructure.Mailbox.Tests-final.trx` |
| All API test-company SQL Server cases | 16 passed; 0 failed/skipped | `api-sql.trx`; strengthened template upgrade and affected reset additionally pass in `api-sql-final.trx` (2 cases, not additional distinct cases) |
| Finance accounting SQL migration/binding revision | 1 passed; 0 failed/skipped | `finance-sql-final.trx` |
| SQL Server concurrent first-sign-in recovery | 1 passed; 0 failed/skipped | `auth-sql-final.trx`; 18 distinct SQL cases in total |
| Missing-owner and both-template reset integration plus template assertions | 16 passed | `integration-final.trx`; subset of final API selection |
| Corrected exact Marketing/hosted-service registry | 5 passed | `architecture-final.trx`; subset of final API selection |
| EF pending-model check | No changes | `r2-p12-model.log` |

API/UAT and Web builds passed. Existing compiler/analyzer warnings remain; this packet does not claim zero warnings. The initial Finance no-build result (611 cases) was replaced with the rebuilt 636-case result and is not counted. The initial historical-sample failures, four intentionally red missing-owner regressions, old-schema SQL fixture failure, stale Marketing expectation and reproduced first-sign-in 500 (`auth-race-before.trx`) are retained as diagnostic evidence, not passing results. `test-results.json` distinguishes each final report from superseded/focused/historical reports. See [the issue ledger](uat.md).

Normal command envelope:

```powershell
$env:DOTNET_PROCESSOR_COUNT='2'
dotnet test <owning-project.csproj> --no-restore -m:1 `
  -p:UseSharedCompilation=false -p:NuGetAudit=false `
  --filter '<scope below>' --logger 'trx;LogFileName=<report>.trx' `
  --results-directory docs/verification/testcompany-r2/evidence/p12-2026-10-18
```

API final filter: `(FullyQualifiedName~TestCompany|FullyQualifiedName~DependencyInjectionArchitecture|FullyQualifiedName~RepositoryArchitecture|FullyQualifiedName~DemoScenario|FullyQualifiedName~CompanyOnboarding|FullyQualifiedName~ExecutionControlOutbox)&Category!=SqlServer`. Finance filter: `Category!=SqlServer`. Web, Domain, Mailbox and Web.Contract full runs have no test-name filter. Existing built assemblies use `--no-build` for SQL and repeated narrow checks.

Authentication filter: `(FullyQualifiedName~AuthIdentityConcurrencyTests|FullyQualifiedName~AuthAndTenantIntegrationTests|FullyQualifiedName~ClaimsPrincipalExternalUserIdentityFactoryTests)&Category!=SqlServer`; SQL uses `FullyQualifiedName~AuthIdentityConcurrencyTests&Category=SqlServer`. Recovery matches provider and subject, keeps the existing identity/memberships and requires a unique-key conflict on an isolated user save. A negative regression proves unrelated pending writes still fail visibly. SQL Server and SQLite recovery passed; the provider-specific PostgreSQL unique-code branch was not exercised in this packet.

SQL uses the disposable-database fixtures with `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` pointing to local `SQLEXPRESS`, Windows integrated security, `master` and `MultipleActiveResultSets=False`. The sandbox attempt failed SSPI; the successful runs use the permitted Windows identity. Each fixture creates and drops its own database. No production database or shared data was reset.

The 16 API SQL cases cover pre-R1 ordinary/demo/cash retention; populated-R1 template/customer/supplier/invoice/bill/account/run/profile retention after reopening the context; policy/generation leases; concurrent company names/provisioning/population/fresh creation; supplier ambiguity and exactly two intentional duplicate messages; customer issue and receipt rollback/restarted claims; bank input/execution/restart; schedule claims/restart/pause; and concurrent reset/restarted recovery. The Finance SQL case covers the old accounting checkpoint and binding-revision concurrency. `migration-files.json` hashes the unchanged authoritative chain. SQL tests assert current migration history rather than using `EnsureCreated` as an upgrade substitute.

Model check:

```powershell
dotnet ef migrations has-pending-model-changes `
  --project src/VirtualCompany.Persistence.Migrations `
  --startup-project src/VirtualCompany.Api --no-build
```

The check uses a repository-local temporary data-protection key directory. No schema repair DDL or snapshot rewrite was added.

## Real browser acceptance

Chrome/Playwright, real Blazor Web and composed API/services/workers, disposable SQLite backend, controlled local mailbox transport/extraction and real persisted simulated banking. These are not live mailbox or Fortnox acceptance. Ordinary supplier/customer/payment approvals were exercised on their business screens, including a separate payment approver. Fixture routes only prepare explicit disposable prerequisites, inject interrupted acknowledgements/storage, or advance the disposable clock; they do not replace financial approval/settlement.

| Flow | Retained accepted result |
|---|---|
| P09 both templates and six supplier scenarios | `p09/browser-state.json`; desktop/mobile/access captures; seven PDFs plus `pdf-checks.json` and rendered `*-pdf.png` files |
| P10 native Finance | `p10-final/browser-state.json`, `acceptance-state.json`; native approval, partial/full receipt, overdue, independent payment approval, provider-complete versus native-settled, foreign/revoked/recovery captures |
| P11 schedule/reset | `p11/browser-state.json`, `acceptance-state.json`; start/update/generated run/pause, pure/stale preview, blocked/fresh alternative, original confirmation/reload, interruption at stage four and recovery to six stages, preserved retired history, access and English/Swedish mobile |
| P12 combined dependencies | `p10-final/p12-combined-state.json`: nine owners plus dependency inventory; supplier, bank, customer and accounting blocked, paused schedule supported; unsupported confirmation 409, exact native-state comparison unchanged and usable scoped fresh alternative |
| Final UTC wording | P12 asserts the English label; P11 finalizer asserts and captures Swedish `UTC-dygn`; local cadence and UTC reservation budget implementation remain unchanged |
| Final first-sign-in race | `auth-final/auth-browser-state.json`: fresh current API/Web host, twelve simultaneous requests return 200 and one identity; two parallel first-time browser pages refuse foreign owner access and expose no controls |

P09 original backend was stopped before the accepted P10 run. The failed `p10` attempt correctly hit physical mailbox isolation because the fixture reused an address; it is not an accepted Finance run. P10 final and P11 use separate backend instances. The seven P09 PDFs passed extraction/amount/duplicate/credit-original checks and individual visual inspection. Finance mobile captures were replaced after waiting for hydration; no payment or receipt was replayed to obtain screenshots.

Reproduction uses `TESTCOMPANY_UAT_EVIDENCE` with the appropriate evidence directory, `scripts/start-testcompany-r2-p10-uat.ps1` or `start-testcompany-r2-p11-uat.ps1`, and their explicit `-WebOnly` / `-ApproverOnly` modes. Main P09/P10/P11 scripts are `scripts/testcompany-r2-p09-uat.cjs`, `testcompany-r2-p10-uat.cjs`, `testcompany-r2-p11-uat.cjs`. Run `testcompany-r2-p12-uat.cjs` only after the completed P10 run in the same disposable company; enable `TESTCOMPANY_ACTIVITY_UAT=1` when launching that API. Use fresh backend instances for P09 and P10 because their controlled mailbox fixture addresses are fixed. P11 uses separate ports/backend.

`TESTCOMPANY_P10_FINALIZE=1` and `TESTCOMPANY_P11_FINALIZE=1` inspect retained native results and recapture hydrated screens; they do not rerun financial/reset commands. The main P11 script is not a general retry script after partial work: use retained original confirmation/recovery state. PDF validation uses `scripts/testcompany-r2-p09-pdf-check.py` with the bundled Python containing `pypdf`, and `pdftoppm` for visual review.

The final authentication rerun uses a fresh P10 launcher/backend and `scripts/testcompany-r2-p12-auth-uat.cjs`, with evidence in `auth-final`. This reruns the original first-time concurrent access surface after the production fix without replaying earlier financial work.

## Cleanup and release boundary

All hosts were launched hidden with `Start-Process -PassThru`, immediately recorded in their PID manifest and polled separately. The failed sandbox Web tree, first P09 backend, pre-label Web trees, P10/P11 trees and final authentication API/Web trees were stopped by their exact recorded PIDs. `cleanup.json` confirms zero listeners on 5259–5264. Per-backend manifests retain PIDs and shutdown times. No process-name-wide termination was used.

Local implementation/UAT does not close R1-G01 live supplier receipt/extraction, R1-G02 actual customer recipient receipt, or R2-G03 authorised Fortnox test-organisation voucher/reconciliation evidence. No authorised external environment/credentials were supplied for those gates. The [acceptance decision](../../acceptance.md) carries their exact requirements forward separately from complete local simulation and controlled-adapter evidence.
