# R2-P11 current-checkout completion — 2026-10-18

The requested owner Settings activity/reset surface was already present in the shared checkout. This pass verifies the completed P01/P06/P08 APIs, preserves the existing P11 route/components/resources/reference, and repairs a remaining cancellation/recovery defect. P09's parent and P10's Finance surface are unchanged.

## P11-06 — late refusals must not clear another company's recovery request

Severity P1; owning schedule and reset-confirmation error paths. Both components handled HTTP 400/409 by clearing saved recovery state without checking whether the request's lifetime had been cancelled. If the component changed company before a buffered refusal completed, that handler could clear storage using the newly selected company. Its pending request remained visible in memory but would be lost on reload.

Four controlled rendered-component regressions reproduce the problem before repair: schedule creation and reset confirmation, each with validation and conflict responses. `p11-context-before.trx` records all four failures at the assertion preventing recovery storage from being cleared for the new company. The transport buffers the refused response before cancellation and releases its completion after switching company; it does not perform a backend reset.

Both definite-refusal catch filters now require the original token to remain current. Cancelled-scope failures cannot clear either company's saved command, alter current UI state, or unlock a different request. The tests verify that the new company's retained command stays available and replays its exact body/key/fingerprint under the correct company before its own successful acknowledgement clears storage. Current-scope stale-preview rejection and deliberate confirmation continue to work.

## Automated results

| Check | Result | Evidence |
|---|---|---|
| Existing owning Settings/activity/localisation baseline | 17 passed | `p11-baseline.trx` |
| New cancellation regression before repair | 4 failed as expected | `p11-context-before.trx` |
| Final focused UI/Settings/localisation | 21 passed | `p11-web-focused.trx` |
| Complete Web suite | 1,239 passed, 0 failed/skipped | `p11-web-full.trx` |
| Current activity/reset Web/API wire composition | 1 passed | `p11-wire.trx` |
| Schedule/reset/mailbox identity backend regression | 37 passed, 0 failed/skipped | `p11-backend.trx` |
| API and disposable UAT host build | Passed, 0 warnings/errors | `r2-p11-2026-10-18-uat-build.log` |
| Web build | Passed as part of the focused UI and wire commands | `r2-p11-2026-10-18-web-focused.log` |

Focused UI checks are included in the complete Web suite. No test was skipped or weakened. Existing unrelated Web compiler warnings remain in the build logs. This pass adds no contract, registration, schema or migration; historical P06/P08 SQL evidence retains its original scope, and no new SQL Server acceptance is claimed.

## Product profile and browser evidence

Virtual Company Blazor Web with the current authenticated API and real schedule/reset business services. Disposable owner `p04-owner` uses localhost:5262, member `p04-member` uses localhost:5264, and the disposable SQLite API uses localhost:5263. OCR is disabled; controlled local mailbox transport and the explicitly bounded disposable clock/failure/acknowledgement helpers are declared test fixtures. No external provider writes, live mail, real funds, statutory approval or shared-company reset is involved.

The existing written/generated `docs/design/references/test-company-r2-activity-reference*` was read and visually inspected before editing. No layout redesign was needed for the cancellation repair. Current desktop 1440×1000 and mobile 390×844 captures were inspected against its shell, rounded panels, labelled bounds, explicit pause boundary, destructive acknowledgement and ordered six-stage progress.

Launch uses `scripts/start-testcompany-r2-p11-uat.ps1`, `-WebOnly` and `-ApproverOnly`, with `TESTCOMPANY_UAT_EVIDENCE` pointing here. Only the two recorded Web role hosts use the Windows access required by the DPAPI/Event Log boundary reproduced during P10; API and automated tests remain sandboxed. `host-pids.json` and `cleanup.json` record owned process identities and completed cleanup.

`scripts/testcompany-r2-p11-uat.cjs` passed the fresh browser flow and reread native results in its read-only finalisation mode. The [UAT ledger](uat.md) records each flow, capture corrections and the remaining boundaries. `browser-state.json` has all required flow flags and `artifactsFinalized=true`. `acceptance-state.json` retains the actual paused schedule, generated run, one completed reset, original retired baseline history and unsupported provider preview. No browser page-error log was produced.

The late-response race itself uses the controlled rendered-component substitute, where completion order is deterministic; it is not described as browser-injected network timing. The ordinary browser reset/reload/recovery path uses the current real API.

`checkpoint.json` hashes current source/reference and Web/API/UAT assemblies. No production source or binary drift occurred during acceptance. The browser capture-only harness amendment is incorporated into the final checkpoint; no build was invalidated by it. All three owned hosts were stopped and ports 5262/5263/5264 no longer listen.

## Commands and mounting

Commands run from repository root with `DOTNET_PROCESSOR_COUNT=2`, `--no-restore -m:1 -p:NuGetAudit=false`; compiling commands also use `-p:UseSharedCompilation=false`:

```powershell
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --filter 'FullyQualifiedName~TestCompanyActivityTests|FullyQualifiedName~SettingsHubNavigationTests|FullyQualifiedName~LocalizationQualityGateTests'
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-build
dotnet test tests/VirtualCompany.Web.Contract.Tests/VirtualCompany.Web.Contract.Tests.csproj --filter 'FullyQualifiedName~TestCompanyActivityWireTests'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-build --filter 'FullyQualifiedName~TestCompanyScheduleTests|FullyQualifiedName~TestCompanyResetTests|FullyQualifiedName~TestCompanyResetMailboxIdentityTests'
dotnet build tests/VirtualCompany.Workspace.Uat/VirtualCompany.Workspace.Uat.csproj
node scripts/testcompany-r2-p11-uat.cjs
# Read-only artifact finalisation after the complete browser flow:
$env:TESTCOMPANY_P11_FINALIZE='1'
node scripts/testcompany-r2-p11-uat.cjs
```

P12 can consume `/settings/test-company/activity?companyId=…`, already mounted through the owner/test-company Settings entry. An optional main-controls link can target that same route; no parent change is required for discoverability. P12 integrated release acceptance and the existing live-provider/receipt gates remain open.
