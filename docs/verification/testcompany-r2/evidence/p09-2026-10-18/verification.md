# P09 current-checkout verification — 2026-10-18

Follow-up: the [Marketing blocker recheck](marketing-blocker-recheck/verification.md) clears the API build and Web fixture failures recorded below. The API build passes, all **1,229 Web tests** pass, **50 Marketing API checks** pass, and the previously blocked current-checkout P09 wire test passes. The original failures and browser API-checkpoint boundary below remain as historical evidence of this initial pass.

The template/supplier/fresh implementation is present in the current shared checkout. Its 17 core supplier/template/fresh presentation, client, resource and recovery files matched the prior accepted packet. The parent population page had subsequent usability changes, all preserved. This pass repairs one additional population lifecycle defect; it does not recreate the delivered feature or change P10/P11, provider routing, wire contracts or schema.

## P09-09 — population request state follows its company context

Severity: P2. Flow F04, owner population controls at `/settings/test-company`.

Reproduction: start a population request, delay its response, navigate to another owned test company, then start another population there. Previously, the destination inherited `busy=true` until the first response completed. If its busy state were merely reset on navigation, the first mutation's unconditional `finally` could then unlock the second request and remove its progress indicator.

The parent loader now resets its transient busy/mutation state when it replaces the page lifetime. A mutation only clears that state while its original token remains uncancelled. Existing checks still prevent a cancelled response from clearing its retained request or projecting obsolete results. No business operation is cancelled or declared unsuccessful merely because the user navigated away.

The rendered-component regression uses two delayed HTTP responses and real query navigation. It verifies the usable destination form, protection of the second in-flight request from the first completion, no clearing of the old company's stored identity, and exact company/body/key replay on return. The corrected fixture uses the ordinary active-company selection route. The final before-repair test fails because the destination submit remains disabled; after repair the same test passes.

| ID | Expected result | Evidence / outcome |
|---|---|---|
| P09-09 | New company usable; late old response cannot unlock current request; original request replay preserved | `p09-population-before.trx` reproduces the failure; `p09-web-focused-final.trx` verifies the repair |

## Automated verification

- Initial current-checkout P09/localisation baseline: **59 passed**, before adding this regression.
- Final focused P09/localisation suite: **60 passed**, including the new recovery case.
- Complete Web suite: **1,224 passed, 1 failed**. The unrelated failure is `FeatureWorkspaceComponentTests.Content_deep_link_keeps_company_and_return_context_and_reviews_the_selected_record`: its Marketing fixture does not register the new `MarketingApiClient` needed by `MarketingVideoPanel`. This pass does not change Marketing implementation/tests or suppress that assertion. The complete Web suite is **not** reported green.
- Current API/wire build: **blocked by an unrelated existing compile error**, `MarketingVideosController.cs:58`, where `IMarketingVideoPublicationService` has no `ResumeAsync` method. No current wire-test pass is claimed. The owning log is `wire-build.log`.

## Runtime boundary

The repaired current Web build was copied into `artifacts/r2-p09-2026-10-18-web-host`, so the runtime does not lock shared Web output binaries. The disposable API runs the earlier accepted `artifacts/r2-p09-refresh-checkpoint` build, with real P01/P02/P03 application services, SQLite, outbox, scanner and controlled local mailbox transport. `checkpoint.json` records hashes for **both** builds. This isolates P09 UI verification from the unrelated Marketing compile break; it is not current-checkout API integration or P12 acceptance. Health and scoped CSS requests passed before browser work.

The Web host requires the previously established Windows DPAPI boundary; it runs outside the sandbox with a recorded PID. The disposable API remains in the sandbox. `host-pids.json` records only these two owned processes.

The sensitive timing case is verified by rendered-component tests with controlled delayed transport responses. Existing real API/browser coverage remains documented separately; a component fixture is not described as browser-injected network delay.

## Fresh browser and PDF results

The current repaired Web build passed the reusable real Chrome flows at 1440×1000 and 390×844 against the explicitly identified prior P09 API build. `browser-state.json` and `browser.log` retain the results and disposable identities:

- Both immutable templates populated. Counts, pinned provenance, source/result selection and separate result-company setup remained visible.
- Normal, overdue and credit-note supplier cases completed through ordinary UI review and approval. Duplicate, missing-reference and high-value cases retained `expected_exception_observed` with waiting/review status.
- Fresh storage-failure recovery retained the same operation/result-company mapping. Company switching retained a supplier request snapshot, and returning/replaying did not create another run.
- Keyboard focus, mobile page overflow, saved Swedish interface preference and foreign access refusal passed. Current mobile/fresh captures were inspected against the existing reference layout; no visual redesign was needed.
- All seven retained PDFs passed `scripts/testcompany-r2-p09-pdf-check.py`, including identical duplicate identity/amounts, its explicit copy warning, negative credit totals and original invoice reference. All seven rendered pages were visually inspected and remain legible without clipping or overlap. `pdf-checks.json` contains hashes; `*-pdf.png` contains renders.

This is current **Web** acceptance with a declared API checkpoint substitute. The API compile blocker above remains open. No live mail, payment, accounting provider write or shared-company reset was attempted.

## Commands and scope

Run from the repository root with `DOTNET_PROCESSOR_COUNT=2`, `--no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false`:

```powershell
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --filter 'FullyQualifiedName~TestCompanyPopulationContextRecoveryTests'
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --filter 'FullyQualifiedName~TestCompany|FullyQualifiedName~LocalizationQualityGateTests'
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-build
dotnet test tests/VirtualCompany.Web.Contract.Tests/VirtualCompany.Web.Contract.Tests.csproj --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests'
```

TRX files and logs in this packet preserve exact outcomes. `checkpoint.json` records source identity and prior-packet comparisons. Only `TestCompanyControls.razor.cs`, its new owning Web regression and lane evidence are changed by this pass. The existing design reference is reused because the repair changes transient request state, not layout or visual design.

Local controlled checks do not establish live mailbox/provider acceptance. R1 live gates and final P12 integrated release acceptance retain their existing status.
