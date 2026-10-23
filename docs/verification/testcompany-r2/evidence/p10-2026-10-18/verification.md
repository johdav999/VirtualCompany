# R2-P10 current-checkout verification — 2026-10-18

The requested Finance/customer surface was already delivered in this shared checkout. This pass verifies its actual P04/P05/P07 contracts, preserves that implementation, and repairs a remaining definite-refusal recovery defect. The P09 parent and P11 activity/reset surface are unchanged.

## P10-09 — correct a rejected request without replaying it forever

Severity P2; flows F01 setup and F05 recovery. The shared Finance scope cleared session storage after HTTP 400/409 but retained the rejected command in the component. Its fieldset remained disabled, and Retry kept submitting that same rejected request. Users could not select a repaired binding or correct invalid input.

Six rendered-component cases reproduced this failure before the repair: customer scenarios, synthetic feed inputs and bank configuration, each with validation and conflict responses. `p10-rejection-before.trx` retains those failures. The shared submission helper now discards the owning in-memory command after successfully clearing its saved copy. It checks cancellation before changing local state, preserves editable values and the visible server explanation, and permits a corrected command. All six submission paths use this behavior: bank configuration, accounting binding/export, customer scenarios, feed input and supplier execution. Uncertain network/server outcomes continue to retain the exact original request/body/key and actor/company scope.

## Automated checks

| Check | Result | Evidence |
|---|---|---|
| Existing focused UI/localisation baseline | 23 passed | `p10-baseline.trx` |
| Definite-refusal regression before repair | 6 failed as expected, locked form reproduced | `p10-rejection-before.trx` |
| Final focused Finance/customer/recovery/localisation | 29 passed | `p10-web-focused.trx` |
| Complete Web suite | 1,235 passed, 0 failed/skipped | `p10-web-full.trx` |
| Current Finance Web/API contract | 1 passed | `p10-wire.trx` |
| Simulated bank/customer scenario backend regression | 21 passed | `p10-backend.trx` |
| API and disposable UAT host build | Passed, 0 warnings/errors | `r2-p10-2026-10-18-uat-build.log` |
| Web build | Passed as part of the focused UI/wire commands | `r2-p10-2026-10-18-web-focused.log` |

Focused Web cases are included in the complete suite. This pass adds no wire definition, schema or migration. Existing unrelated compiler/analyzer warnings remain in the Web/test logs; no SQL Server revalidation is claimed for this UI recovery change. Historical P10 SQL evidence remains in the original packet.

## Product profile and browser boundary

Virtual Company Blazor Web and authenticated API. Owner `p04-owner` uses localhost:5259; independent approver `p04-member` uses localhost:5261. The current disposable API/UAT build uses localhost:5260, real business services, SQLite, controlled local mailbox transport and the actual simulated bank adapter. Normal native customer/supplier decisions and batch approval remain required. Only the disposable clock may advance to the ordinarily approved payment date, and the harness explicitly seeds fictional cash and accounting prerequisites. No live money, external mail/provider write or statutory acceptance is involved. Accounting test organisations remain explicitly unavailable without an operator-authorised environment.

Launch uses `scripts/start-testcompany-r2-p10-uat.ps1`, `-WebOnly` and `-ApproverOnly`, with `TESTCOMPANY_UAT_EVIDENCE` pointing to this packet. The first sandboxed Web host reproduced the Windows DPAPI/Event Log access failure (`web-sandbox-failure.log`); only that recorded host was stopped and the two Web role hosts relaunched with the required Windows access. The API remains in the sandbox. `host-pids.json` identifies the owned processes.

The existing written/generated Finance reference under `docs/design/references/test-company-r2-finance-reference*` was read and visually inspected before editing. The repair changes transient request state without redesigning the delivered UI. Current desktop/mobile captures are compared to that reference's shell, white rounded panels, setup columns, labelled fields, explicit simulated/unavailable modes and stacked mobile treatment.

Browser flow results and final cleanup are recorded in `uat.md`. `checkpoint.json` hashes the tested source/reference and current Web/API/UAT assemblies; `browser-state.json` records the fresh disposable identities and flow flags. Earlier packets are historical and are not substituted for current API/browser evidence.

## Commands

Run from repository root with `DOTNET_PROCESSOR_COUNT=2`, `--no-restore -m:1 -p:NuGetAudit=false`; compiling commands also use `-p:UseSharedCompilation=false`:

```powershell
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --filter 'FullyQualifiedName~TestCompanyFinance|FullyQualifiedName~TestCompanyCustomerInvoice|FullyQualifiedName~TestCompanyContextRecovery|FullyQualifiedName~LocalizationQualityGateTests'
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-build
dotnet test tests/VirtualCompany.Web.Contract.Tests/VirtualCompany.Web.Contract.Tests.csproj --filter 'FullyQualifiedName~TestCompanyFinanceWireContractTests'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-build --filter 'FullyQualifiedName~TestCompanySimulatedBankTests|FullyQualifiedName~TestCompanyCustomerScenarioTests'
dotnet build tests/VirtualCompany.Workspace.Uat/VirtualCompany.Workspace.Uat.csproj
node scripts/testcompany-r2-p10-uat.cjs
```

P12 can consume the existing `/settings/test-company/finance?companyId=…` route mounted through the existing customer-invoice card. No parent/navigation patch is needed. Live accounting-provider verification, R1 live receipt gates and P12 integrated release acceptance remain separate.
